using System.Net.NetworkInformation;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Scripts;

namespace Main.Features.Services;

/// <summary>
/// Start and stop on this PC. The project's own run and stop scripts do the work; see <see cref="LauncherPanes"/> for how
/// their terminal windows become jobs.
/// </summary>
public sealed class ServiceManager(IConfigStore config, IJobService jobs, IProcessRunner runner, IToolResolver tools)
{
    /// <summary>A service's own job: runs it from source, or follows its containers.</summary>
    public const string ServiceKind = "service";
    public const string StartKind = "service-start";
    public const string StopKind = "service-stop";

    private const string ServiceMeta = "service";
    private const string ModeMeta = "mode";

    public async Task<ProjectStatus> GetStatusAsync(string projectId, CancellationToken cancellationToken = default)
    {
        ProjectConfig project = Project(projectId);
        (Dictionary<string, ContainerInfo> containers, string? dockerError) = await ListContainersAsync(cancellationToken);

        // The list of listening ports, not a connection attempt: a probe every few seconds would count as failed logins
        // for MySQL, which blocks the client's address after a while.
        HashSet<int> listening = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(end => end.Port).ToHashSet();
        List<JobInfo> active = ActiveServiceJobs(projectId);

        List<ServiceStatus> services = project.Services
            .Select(service => ServiceStates.Get(service, containers, listening, FindJob(active, service.Name)) with
            {
                SharedWith = service.Container == null
                    ? []
                    : config.Config.Projects
                        .Where(other => other != project && other.Services.Any(item => item.Container == service.Container))
                        .Select(other => other.Name).ToList(),
            })
            .ToList();
        return new ProjectStatus(dockerError, services);
    }

    public async Task<JobInfo> StartAsync(string projectId, StartRequest request)
    {
        ProjectConfig project = Project(projectId);
        string mode = request.Mode == EStartMode.Docker ? "docker" : "manual";
        ScriptConfig script = FindScript(project, request.Mode == EStartMode.Docker ? EScriptRole.RunDocker : EScriptRole.RunManual)
                              ?? throw ApiException.BadRequest($"{project.Name} has no script with the role run{(request.Mode == EStartMode.Docker ? "Docker" : "Manual")} in the config.");
        string path = ScriptPath(project, script);
        string what = $"{project.Name}{(request.Service == null ? "" : " " + request.Service)} ({mode})";

        if (request.OwnTerminal || !LauncherPanes.IsLauncher(path))
        {
            if (request.Service != null)
            {
                throw ApiException.BadRequest("A single service can only be started inside the app, and only with the shared launcher.");
            }

            // Not the launcher: whatever the script does, it is one job, and services it keeps in the foreground live in it.
            return jobs.Start(new JobRequest(request.OwnTerminal ? StartKind : ServiceKind, $"Start {what}{(request.OwnTerminal ? " in terminal windows" : "")}")
            {
                Project = project.Id,
                ConcurrencyKey = request.OwnTerminal ? QueueOf(project) : null,
                Pipeline = BuildScript(project, script, request.Args),
                Meta = request.OwnTerminal ? new Dictionary<string, string>() : Meta(project.Name, mode),
            });
        }

        ProjectStatus status = await GetStatusAsync(projectId);
        List<ServiceStatus> targets = status.Services.Where(service => request.Service == null || service.Name == request.Service).ToList();
        if (request.Service != null && targets.Count == 0)
        {
            throw ApiException.NotFound($"{project.Name} has no service {request.Service}");
        }

        // In Docker, starting again rebuilds and replaces what changed. From source it can only collide with itself.
        ServiceStatus? running = targets.FirstOrDefault(service =>
            service.Origin is EServiceOrigin.Source or EServiceOrigin.Outside
            || (request.Mode == EStartMode.Manual && request.Service != null && service.State != EServiceState.Stopped));
        if (running != null)
        {
            throw ApiException.Conflict($"{running.Name} is already running ({running.Origin?.ToString().ToLowerInvariant() ?? "starting"}). Stop it first.");
        }

        // The launcher refuses "manual" when any port of the project is taken, which is right for the whole project but not
        // for adding one service to those that run. Its dry run writes the same scripts without that check.
        bool skipChecks = request is { Service: not null, Mode: EStartMode.Manual }
                          && status.Services.Any(service => service.Ports.Any(port => port.Listening));
        ProcessSpec launcher = BuildScript(project, script, request.Args, skipChecks ? "--dry-run" : "--terminal=none");

        return jobs.Start(new JobRequest(StartKind, $"Start {what}")
        {
            Project = project.Id,
            ConcurrencyKey = QueueOf(project),
            CommandLine = launcher.Display,
            Body = async (context, stop) =>
            {
                int exitCode = await context.RunAsync(launcher, stop);
                if (exitCode != 0)
                {
                    return exitCode;
                }

                List<LauncherPane> panes = Select(LauncherPanes.Read(path, mode), request.Service);
                if (panes.Count == 0)
                {
                    context.WriteLine($"The launcher wrote no script for {request.Service ?? "any service"}. Is the name in the config the one in project.sh, and does an optional service need --with?");
                    return 1;
                }

                foreach (LauncherPane pane in panes)
                {
                    await StartPaneAsync(project, script, pane, mode, context);
                }

                return 0;
            },
        });
    }

    public async Task<JobInfo> StopAsync(string projectId, StopRequest request)
    {
        ProjectConfig project = Project(projectId);
        if (request.Service != null)
        {
            return await StopServiceAsync(project, request.Service);
        }

        ScriptConfig? script = FindScript(project, EScriptRole.Stop);
        ProcessSpec? stopScript = script == null ? null : BuildScript(project, script, request.Args);
        return jobs.Start(new JobRequest(StopKind, $"Stop {project.Name}")
        {
            Project = project.Id,
            ConcurrencyKey = QueueOf(project),
            CommandLine = stopScript?.Display ?? "stop every service of the project",
            Body = async (context, stop) =>
            {
                // First our own jobs, or one that still builds would bring its container up after the script has finished.
                // The shared infrastructure stays, and so does the view of it.
                foreach (JobInfo job in ActiveServiceJobs(project.Id).Where(job => job.Meta.GetValueOrDefault(ServiceMeta) != LauncherPanes.Infra))
                {
                    context.WriteLine($"Stopping job: {job.Title}");
                    await jobs.CancelAsync(job.Id);
                }

                if (stopScript != null)
                {
                    return await context.RunAsync(stopScript, stop);
                }

                int result = 0;
                foreach (ServiceStatus service in (await GetStatusAsync(project.Id, stop)).Services
                             .Where(service => service is { Origin: EServiceOrigin.Docker, SharedWith.Count: 0 }))
                {
                    result = Math.Max(result, await context.RunAsync(StopContainer(service.Container!), stop));
                }

                return result;
            },
        });
    }

    private async Task<JobInfo> StopServiceAsync(ProjectConfig project, string name)
    {
        ServiceStatus service = (await GetStatusAsync(project.Id)).Services.FirstOrDefault(item => item.Name == name)
                                ?? throw ApiException.NotFound($"{project.Name} has no service {name}");
        if (service.Origin == EServiceOrigin.Outside)
        {
            throw ApiException.Conflict($"{name} was started outside DCX Ops. Stop it there, or stop the whole project: its stop script frees the ports.");
        }

        JobInfo? own = ActiveServiceJobs(project.Id).FirstOrDefault(job => job.Meta.GetValueOrDefault(ServiceMeta) == name);
        if (own == null && service.Origin != EServiceOrigin.Docker)
        {
            throw ApiException.Conflict($"{name} is not running.");
        }

        return jobs.Start(new JobRequest(StopKind, $"Stop {project.Name} {name}")
        {
            Project = project.Id,
            ConcurrencyKey = QueueOf(project),
            CommandLine = service.Origin == EServiceOrigin.Docker ? StopContainer(service.Container!).Display : $"stop {name}",
            Body = async (context, stop) =>
            {
                if (own != null)
                {
                    context.WriteLine($"Stopping job: {own.Title}");
                    await jobs.CancelAsync(own.Id);
                }

                // Again: a build that was running a moment ago may have brought the container up.
                bool inDocker = (await GetStatusAsync(project.Id, stop)).Services.Any(item => item.Name == name && item.Origin == EServiceOrigin.Docker);
                return inDocker ? await context.RunAsync(StopContainer(service.Container!), stop) : 0;
            },
        });
    }

    private async Task StartPaneAsync(ProjectConfig project, ScriptConfig script, LauncherPane pane, string mode, IJobContext context)
    {
        JobInfo? previous = ActiveServiceJobs(project.Id).FirstOrDefault(job => job.Meta.GetValueOrDefault(ServiceMeta) == pane.Name);
        if (previous != null)
        {
            await jobs.CancelAsync(previous.Id); // it only follows a container, or is still building the older version
        }

        // A copy, because the launcher rewrites its own on the next run.
        string text = LauncherPanes.ToJobScript(await File.ReadAllTextAsync(pane.FilePath), Path.GetExtension(pane.FilePath) != ".sh");
        string file = Path.Combine(context.Directory, Path.GetFileName(pane.FilePath));
        LauncherPanes.Write(file, text);

        JobInfo job = jobs.Start(new JobRequest(ServiceKind, $"{project.Name} {pane.Name} ({mode})")
        {
            Project = project.Id,
            Pipeline = (ScriptCommand.IsBatchFile(file) ? new ProcessSpec(file) : new ProcessSpec("bash", file.Replace('\\', '/'))) with
            {
                Env = script.Env.ToDictionary(item => item.Key, item => (string?)item.Value),
            },
            CommandLine = LauncherPanes.MainCommand(text),
            Meta = Meta(pane.Name, mode),
        });
        context.WriteLine($"{pane.Name}: job {job.Id}");
    }

    /// <summary>
    /// One service still needs the shared infrastructure, which is quick when that is up. A service without a pane of its
    /// own (mysql, redis) is part of it.
    /// </summary>
    private static List<LauncherPane> Select(List<LauncherPane> panes, string? service) => service == null
        ? panes
        : panes.Where(pane => pane.Name == service || pane.Name == LauncherPanes.Infra).ToList();

    private async Task<(Dictionary<string, ContainerInfo> Containers, string? Error)> ListContainersAsync(CancellationToken cancellationToken)
    {
        if (tools.Find("docker") == null)
        {
            return ([], "Docker is not installed.");
        }

        CapturedResult result = await runner.CaptureAsync(
            new ProcessSpec("docker", "ps", "-a", "--format", ServiceStates.DockerPsFormat), TimeSpan.FromSeconds(10), cancellationToken);
        return result.Succeeded
            ? (ServiceStates.ParseDockerPs(result.StdOut), null)
            : ([], result.TimedOut ? "Docker does not answer." : result.StdErr.Trim());
    }

    private List<JobInfo> ActiveServiceJobs(string projectId) => jobs.List(new JobQuery(projectId, ServiceKind, true)).ToList();

    private static ServiceJob? FindJob(IEnumerable<JobInfo> active, string service)
    {
        JobInfo? job = active.FirstOrDefault(job => job.Meta.GetValueOrDefault(ServiceMeta) == service);
        return job == null ? null : new ServiceJob(job.Id, job.Meta.GetValueOrDefault(ModeMeta) == "manual" ? EStartMode.Manual : EStartMode.Docker);
    }

    private ProjectConfig Project(string id) => config.Config.FindProject(id) ?? throw ApiException.NotFound($"No project {id}");

    private ScriptConfig? FindScript(ProjectConfig project, EScriptRole role) =>
        project.Scripts.FirstOrDefault(script => script.Role == role && config.Config.IsLocalHost(script.Host));

    private string ScriptPath(ProjectConfig project, ScriptConfig script)
    {
        string path = OperatingSystem.IsWindows() && !string.IsNullOrEmpty(script.WindowsPath) ? script.WindowsPath : script.Path;
        string full = ConfigPaths.For(config.Config, project, null).Resolve(path);
        return File.Exists(full) ? full : throw ApiException.BadRequest($"Script does not exist: {full}");
    }

    /// <param name="launcherArg">Given when the launcher is to run inside the app; replaces the configured args about terminals.</param>
    private ProcessSpec BuildScript(ProjectConfig project, ScriptConfig script, Dictionary<string, string>? values, string? launcherArg = null)
    {
        ScriptPath(project, script); // says so when it is missing
        var used = new ScriptConfig { Name = script.Name, Args = script.Args.Where(arg => launcherArg == null || !IsTerminalArg(arg)).ToList() };
        List<string> args = ScriptArguments.Build(used, (values ?? []).ToDictionary(item => item.Key, item => (string?)item.Value)).ToList();
        if (launcherArg != null)
        {
            args.Add(launcherArg);
        }

        return ScriptCommand.Local(script, ConfigPaths.For(config.Config, project, null), args, OperatingSystem.IsWindows()).ToProcess();
    }

    /// <summary>The app decides where the output goes, and whether anything runs.</summary>
    private static bool IsTerminalArg(ScriptArgConfig arg) => arg.Format.StartsWith("--terminal") || arg.Format == "--dry-run";

    private static ProcessSpec StopContainer(string container) => new("docker", "stop", container);
    private static string QueueOf(ProjectConfig project) => $"services:{project.Id}";
    private static Dictionary<string, string> Meta(string service, string mode) => new() { [ServiceMeta] = service, [ModeMeta] = mode };
}
