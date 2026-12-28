using System.Net.NetworkInformation;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Projects;
using Main.Features.Scripts;

namespace Main.Features.Services;

/// <summary>
/// Start and stop on this PC, in the modes of the project: by one script for all (a launcher, whose scripts become jobs, or a script that is a
/// job itself), and by what each service says for itself.
/// </summary>
public sealed class ServiceManager(IConfigStore configStore, IJobService jobs, IProcessRunner runner, IToolResolver tools, PortCleaner portCleaner, ProjectEditor editor)
{
    /// <summary>A service's own job: runs it, or follows its containers.</summary>
    public const string ServiceKind = "service";
    public const string StartKind = "service-start";
    public const string StopKind = "service-stop";

    private const string ServiceMeta = "service";
    private const string ModeMeta = "mode";
    private const string RunsInMeta = "runsIn";

    public async Task<ProjectStatus> GetStatusAsync(string projectId, CancellationToken cancellationToken = default)
    {
        ProjectConfig project = Project(projectId);
        (Dictionary<string, ContainerInfo> containers, string? dockerError) = await ListContainersAsync(cancellationToken);
        HashSet<int> listening = ListeningPorts();
        List<JobInfo> active = ActiveServiceJobs(projectId);

        List<ServiceStatus> services = project.Services
            .Select(service => ServiceStates.Get(service, containers, listening, FindJob(active, service.Name)) with
            {
                SharedWith = string.IsNullOrEmpty(service.Local.Container)
                    ? []
                    : configStore.Config.Projects
                        .Where(other => other.Id != project.Id && other.Services.Any(item => item.Local.Container == service.Local.Container))
                        .Select(other => other.Name).ToList(),
                Modes = project.Modes.Where(mode => mode.Start?.Kind == EModeStartKind.Launcher || service.Start.Any(start => start.Mode == mode.Id)).Select(mode => mode.Id).ToList(),
                CanStopOutside = CanStopOutside(service),
            })
            .ToList();
        return new ProjectStatus(dockerError, services);
    }

    // ---- start

    /// <summary>What a start consists of, in this order. Made for the run and for the preview alike.</summary>
    /// <param name="Script">The mode's script; null when the services have what they need.</param>
    /// <param name="Panes">The launcher whose scripts the app runs; null when <paramref name="Script"/> runs as it is.</param>
    private sealed record StartPlan(StartModeConfig Mode, ScriptConfig? ScriptConfig, ProcessSpec? Script, LauncherConfig? Panes, string? LauncherPath, List<(ServiceConfig Service, ServiceStartConfig Start, ServiceCommand Command)> Own);

    private StartPlan PlanStart(ProjectConfig project, string? modeId, string? serviceName, IReadOnlyDictionary<string, string>? args, bool ownTerminal, bool othersRun)
    {
        StartModeConfig mode = project.FindMode(modeId) ?? throw ApiException.BadRequest($"{project.Name} has no mode \"{modeId}\" in the config.");
        if (serviceName != null && project.FindService(serviceName) == null)
        {
            throw ApiException.NotFound($"{project.Name} has no service {serviceName}");
        }

        var commands = new ServiceCommands(configStore.Config, project);
        List<(ServiceConfig, ServiceStartConfig, ServiceCommand)> own = ownTerminal ? []
            : project.Services.Where(service => serviceName == null || service.Name == serviceName)
                .SelectMany(service => service.Start.Where(start => start.Mode == mode.Id).Select(start => (service, start, commands.Start(service, start)))).ToList();

        // A service with a start of its own needs the script of the mode only when the whole project starts.
        if (mode.Start is not { } start || (serviceName != null && own.Count > 0))
        {
            return own.Count > 0 && !ownTerminal ? new StartPlan(mode, null, null, null, null, own)
                : throw ApiException.BadRequest(ownTerminal ? $"The mode \"{mode.Name}\" has no script that could open terminal windows."
                    : $"{serviceName ?? project.Name} has no start for the mode \"{mode.Name}\" in the config.");
        }

        ScriptConfig script = commands.FindScript(start.Script);
        string path = commands.ScriptPath(script);
        bool isLauncher = !ownTerminal && LauncherScripts.IsLauncher(start, path);
        if (serviceName != null && !isLauncher)
        {
            throw ApiException.BadRequest($"The script of the mode \"{mode.Name}\" starts the whole project. A single service can only be started inside the app, with a launcher or a start of its own.");
        }

        if (!isLauncher)
        {
            return new StartPlan(mode, script, commands.Script(script, args), null, path, own);
        }

        // A launcher may refuse to start when a port of the project is taken: right for the whole project, but not for adding one service.
        LauncherConfig launcher = start.Launcher!;
        List<string> added = othersRun && serviceName != null && mode.RunsIn == EServiceRuntime.Process && launcher.AddArgs.Count > 0 ? launcher.AddArgs : launcher.RunArgs;
        return new StartPlan(mode, script, commands.Script(script, args, start.OmitArgs, added), launcher, path, own);
    }

    public async Task<JobInfo> StartAsync(string projectId, StartRequest request)
    {
        ProjectConfig project = Project(projectId);
        bool isWhole = request.Service == null;
        ProjectStatus status = await GetStatusAsync(projectId);
        StartPlan plan = PlanStart(project, request.Mode, request.Service, request.Args, request.OwnTerminal, status.Services.Any(service => service.Ports.Any(port => port.Listening)));
        StartModeConfig mode = plan.Mode;
        string what = $"{project.Name}{(isWhole ? "" : " " + request.Service)} ({mode.Id})";

        if (plan.Script != null && plan.Panes == null && plan.Own.Count == 0)
        {
            // Whatever the script does, it is one job, and services it keeps in the foreground live in it.
            return jobs.Start(new JobRequest(request.OwnTerminal ? StartKind : ServiceKind, $"Start {what}{(request.OwnTerminal ? " in terminal windows" : "")}")
            {
                Project = project.Id,
                ConcurrencyKey = request.OwnTerminal ? QueueOf(project) : null,
                Pipeline = plan.Script,
                Meta = request.OwnTerminal ? new Dictionary<string, string>() : Meta(project.Name, mode.Id, mode.RunsIn),
            });
        }

        RefuseRunning(status, plan, request.Service);
        return jobs.Start(new JobRequest(StartKind, $"Start {what}")
        {
            Project = project.Id,
            ConcurrencyKey = QueueOf(project),
            CommandLine = string.Join(" ; ", new[] { plan.Script?.Display }.OfType<string>().Concat(plan.Own.Select(item => item.Command.Display))),
            Body = async (context, stop) =>
            {
                int result = plan.Script == null ? 0
                    : plan.Panes == null ? StartScript(project, plan, context)
                    : await StartPanesAsync(project, plan, request.Service, context, stop);
                foreach ((ServiceConfig service, ServiceStartConfig start, ServiceCommand command) in plan.Own)
                {
                    if (result != 0)
                    {
                        return result;
                    }

                    JobInfo job = await StartServiceJobAsync(project, service.Name, mode.Id, command.RunsIn, context, request => request with
                    {
                        CommandLine = command.Display,
                        Body = async (own, ownStop) =>
                        {
                            int code = await own.RunAsync(command.Run, ownStop);
                            return code != 0 || command.Follow == null ? code : await own.RunAsync(command.Follow, ownStop);
                        },
                    });
                    result = start.ReadyPort is { } port ? await WaitReadyAsync(job.Id, service.Name, port, TimeSpan.FromSeconds(start.ReadySeconds), context, stop) : 0;
                }

                return result;
            },
        });
    }

    /// <summary>In Docker, starting again rebuilds and replaces what changed. A process can only collide with itself.</summary>
    private static void RefuseRunning(ProjectStatus status, StartPlan plan, string? only)
    {
        HashSet<string> ownProcesses = plan.Own.Where(item => item.Command.RunsIn == EServiceRuntime.Process).Select(item => item.Service.Name).ToHashSet();
        HashSet<string> own = plan.Own.Select(item => item.Service.Name).ToHashSet();
        ServiceStatus? running = status.Services.Where(service => only == null ? plan.Script != null || own.Contains(service.Name) : service.Name == only).FirstOrDefault(service =>
            service.Origin is EServiceOrigin.Process or EServiceOrigin.Outside
            || (service.State != EServiceState.Stopped && (ownProcesses.Contains(service.Name) || (only != null && plan.Panes != null && plan.Mode.RunsIn == EServiceRuntime.Process))));
        if (running != null)
        {
            throw ApiException.Conflict($"{running.Name} is already running ({running.Origin?.ToString().ToLowerInvariant() ?? "starting"}). Stop it first.");
        }
    }

    private int StartScript(ProjectConfig project, StartPlan plan, IJobContext context)
    {
        JobInfo job = jobs.Start(new JobRequest(ServiceKind, $"Start {project.Name} ({plan.Mode.Id})")
        {
            Project = project.Id, Pipeline = plan.Script!, Meta = Meta(project.Name, plan.Mode.Id, plan.Mode.RunsIn),
        });
        context.WriteLine($"{plan.ScriptConfig!.Name}: job {job.Id}");
        return 0;
    }

    private async Task<int> StartPanesAsync(ProjectConfig project, StartPlan plan, string? service, IJobContext context, CancellationToken stop)
    {
        int exitCode = await context.RunAsync(plan.Script!, stop);
        if (exitCode != 0)
        {
            return exitCode;
        }

        // One service still needs what is shared, which is quick when that is up. A service without a script of its own (a database) is part of it.
        LauncherConfig launcher = plan.Panes!;
        HashSet<string> own = plan.Own.Select(item => item.Service.Name).ToHashSet();
        List<LauncherScript> panes = LauncherScripts.Read(launcher, plan.LauncherPath!)
            .Where(pane => !own.Contains(pane.Service) && (service == null || pane.Service == service || pane.Service == launcher.SharedService)).ToList();
        if (panes.Count == 0)
        {
            context.WriteLine($"The launcher wrote no script for {service ?? "any service"} to {LauncherScripts.FolderOf(launcher, plan.LauncherPath!)}. Does it call the service by the name in the config, and are its files named {launcher.Files}?");
            return 1;
        }

        foreach (LauncherScript pane in panes)
        {
            // A copy, because the launcher rewrites its own on the next run.
            string text = LauncherScripts.ToJobScript(launcher, await File.ReadAllTextAsync(pane.FilePath, stop), Path.GetExtension(pane.FilePath) != ".sh");
            string file = Path.Combine(context.Directory, Path.GetFileName(pane.FilePath));
            LauncherScripts.Write(file, text);
            await StartServiceJobAsync(project, pane.Service, plan.Mode.Id, plan.Mode.RunsIn, context, request => request with
            {
                Pipeline = (ScriptCommand.IsBatchFile(file) ? new ProcessSpec(file) : new ProcessSpec("bash", file.Replace('\\', '/'))) with
                {
                    Env = plan.Script!.Env, // with the secrets that were entered for the launcher
                },
                CommandLine = LauncherScripts.MainCommand(text),
            });
        }

        return 0;
    }

    private async Task<JobInfo> StartServiceJobAsync(ProjectConfig project, string service, string mode, EServiceRuntime runsIn, IJobContext context, Func<JobRequest, JobRequest> complete)
    {
        if (ActiveServiceJobs(project.Id).FirstOrDefault(job => job.Meta.GetValueOrDefault(ServiceMeta) == service) is { } previous)
        {
            await jobs.CancelAsync(previous.Id); // it only follows a container, or is still building the older version
        }

        JobInfo job = jobs.Start(complete(new JobRequest(ServiceKind, $"{project.Name} {service} ({mode})") { Project = project.Id, Meta = Meta(service, mode, runsIn) }));
        context.WriteLine($"{service}: job {job.Id}");
        return job;
    }

    private async Task<int> WaitReadyAsync(string jobId, string service, int port, TimeSpan limit, IJobContext context, CancellationToken stop)
    {
        context.WriteLine($"{service}: waiting for port {port}");
        for (DateTime end = DateTime.UtcNow + limit; DateTime.UtcNow < end;)
        {
            if (ListeningPorts().Contains(port))
            {
                return 0;
            }

            if (jobs.Get(jobId) is not { } job || job.State.IsFinished())
            {
                context.WriteLine($"{service} ended before port {port} was open. See its own output.");
                return 1;
            }

            await Task.Delay(300, stop);
        }

        context.WriteLine($"{service}: nothing listens on port {port} after {limit.TotalSeconds:0} seconds. It goes on running, but what comes after it is not started.");
        return 1;
    }

    // ---- stop

    /// <param name="Command">After the jobs have ended; null when there is nothing more to run.</param>
    private sealed record StopPlan(ProcessSpec? Command, EProjectStopKind Kind);

    private StopPlan PlanStop(ProjectConfig project, IReadOnlyDictionary<string, string>? args)
    {
        var commands = new ServiceCommands(configStore.Config, project);
        return project.Stop?.Kind switch
        {
            EProjectStopKind.Script => new StopPlan(commands.Script(commands.FindScript(project.Stop.Script), args), EProjectStopKind.Script),
            EProjectStopKind.Command => new StopPlan(commands.Command(project.Stop.Command, "stop"), EProjectStopKind.Command),
            _ => new StopPlan(null, EProjectStopKind.Services),
        };
    }

    public async Task<JobInfo> StopAsync(string projectId, StopRequest request)
    {
        ProjectConfig project = Project(projectId);
        if (request.Service != null)
        {
            return await StopServiceAsync(project, request.Service);
        }

        StopPlan plan = PlanStop(project, request.Args);
        HashSet<string> shared = project.Modes.Select(mode => mode.Start?.Launcher?.SharedService).OfType<string>().ToHashSet();
        return jobs.Start(new JobRequest(StopKind, $"Stop {project.Name}")
        {
            Project = project.Id,
            ConcurrencyKey = QueueOf(project),
            CommandLine = plan.Command?.Display ?? "stop every service of the project",
            Body = async (context, stop) =>
            {
                // First our own jobs, or one that still builds would bring its container up after the script has finished.
                // What is shared with other projects stays, and so does the view of it.
                foreach (JobInfo job in ActiveServiceJobs(project.Id).Where(job => !shared.Contains(job.Meta.GetValueOrDefault(ServiceMeta) ?? "")))
                {
                    context.WriteLine($"Stopping job: {job.Title}");
                    await jobs.CancelAsync(job.Id);
                }

                int result = plan.Command != null ? await context.RunAsync(plan.Command, stop) : 0;
                List<ServiceStatus> services = (await GetStatusAsync(project.Id, stop)).Services.Where(service => service.SharedWith.Count == 0).ToList();
                if (plan.Command == null)
                {
                    foreach (ServiceStatus service in services)
                    {
                        result = Math.Max(result, await FinishStopAsync(project, project.FindService(service.Name)!, service, context, stop));
                    }
                }

                return project.Stop?.FreePorts == true
                    ? Math.Max(result, await portCleaner.FreeAsync(services.SelectMany(service => service.Ports.Select(port => port.Port)).ToList(), context, stop))
                    : result;
            },
        });
    }

    private async Task<JobInfo> StopServiceAsync(ProjectConfig project, string name)
    {
        ServiceConfig config = project.FindService(name) ?? throw ApiException.NotFound($"{project.Name} has no service {name}");
        ServiceStatus service = (await GetStatusAsync(project.Id)).Services.First(item => item.Name == name);
        if (service.Origin == EServiceOrigin.Outside && !CanStopOutside(config))
        {
            throw ApiException.Conflict($"{name} was started outside DCX Ops. Stop it there, or stop the whole project.");
        }

        JobInfo? own = ActiveServiceJobs(project.Id).FirstOrDefault(job => job.Meta.GetValueOrDefault(ServiceMeta) == name);
        if (own == null && service.State == EServiceState.Stopped && !CanStopOutside(config))
        {
            throw ApiException.Conflict($"{name} is not running.");
        }

        ProcessSpec? command = new ServiceCommands(configStore.Config, project).Stop(config);
        return jobs.Start(new JobRequest(StopKind, $"Stop {project.Name} {name}")
        {
            Project = project.Id,
            ConcurrencyKey = QueueOf(project),
            CommandLine = command?.Display ?? (service.Origin == EServiceOrigin.Docker ? ServiceCommands.StopContainer(service.Container!).Display : $"stop {name}"),
            Body = async (context, stop) =>
            {
                if (own != null)
                {
                    context.WriteLine($"Stopping job: {own.Title}");
                    await jobs.CancelAsync(own.Id);
                }

                // Again: a build that was running a moment ago may have brought the container up.
                ServiceStatus now = (await GetStatusAsync(project.Id, stop)).Services.First(item => item.Name == name);
                return await FinishStopAsync(project, config, now, context, stop);
            },
        });
    }

    /// <summary>What is left to do for a service when its job has ended.</summary>
    private async Task<int> FinishStopAsync(ProjectConfig project, ServiceConfig config, ServiceStatus now, IJobContext context, CancellationToken stop)
    {
        ProcessSpec? command = new ServiceCommands(configStore.Config, project).Stop(config);
        int result = command != null ? await context.RunAsync(command, stop)
            : now.Origin == EServiceOrigin.Docker ? await context.RunAsync(ServiceCommands.StopContainer(now.Container!), stop) : 0;
        return config.Stop?.FreePorts == true ? Math.Max(result, await portCleaner.FreeAsync(config.Local.Ports, context, stop)) : result;
    }

    /// <summary>Its stop does more than ending the app's own job.</summary>
    private static bool CanStopOutside(ServiceConfig service) => service.Stop is { } stop && (stop.FreePorts || stop.Kind != EServiceStopKind.Job);

    // ---- preview

    public ServicePreview Preview(string projectId, PreviewRequest request)
    {
        ProjectConfig project = editor.DraftProject(projectId, request.Project, request.Services, request.Modes);
        try
        {
            return new ServicePreview(request.Stop ? DescribeStop(project, request) : DescribeStart(project, request), null);
        }
        catch (ApiException e) when (e.Status == StatusCodes.Status400BadRequest)
        {
            return new ServicePreview([], e.Message);
        }
    }

    private List<PreviewStep> DescribeStart(ProjectConfig project, PreviewRequest request)
    {
        StartPlan plan = PlanStart(project, request.Mode, request.Service, request.Args, request.OwnTerminal, othersRun: false);
        List<PreviewStep> steps = [];
        if (plan.Script != null)
        {
            string? note = plan.Panes == null ? null
                : $"then the app runs each script {plan.Panes.Files} it writes to {LauncherScripts.FolderOf(plan.Panes, plan.LauncherPath!)}{(request.Service == null ? "" : $", only for {request.Service}{(plan.Panes.SharedService == null ? "" : $" and {plan.Panes.SharedService}")}")}";
            steps.Add(new PreviewStep(null, plan.Script.Display, plan.Script.WorkingDirectory ?? "", note));
        }

        foreach ((ServiceConfig service, ServiceStartConfig start, ServiceCommand command) in plan.Own)
        {
            steps.Add(new PreviewStep(service.Name, command.Run.Display, command.Run.WorkingDirectory!, start.ReadyPort is { } port ? $"the next one starts when port {port} is open" : null));
            if (command.Follow != null)
            {
                steps.Add(new PreviewStep(service.Name, command.Follow.Display, command.Follow.WorkingDirectory!, "shows the output"));
            }
        }

        return steps;
    }

    private List<PreviewStep> DescribeStop(ProjectConfig project, PreviewRequest request)
    {
        List<PreviewStep> steps = [];
        if (request.Service != null)
        {
            Add(project.FindService(request.Service) ?? throw ApiException.NotFound($"{project.Name} has no service {request.Service}"));
            return steps;
        }

        if (PlanStop(project, request.Args).Command is { } command)
        {
            steps.Add(new PreviewStep(null, command.Display, command.WorkingDirectory ?? "", "after the app's own jobs have ended"));
        }
        else
        {
            project.Services.ForEach(Add);
        }

        if (project.Stop?.FreePorts == true)
        {
            steps.Add(new PreviewStep(null, "", "", "then ends what still listens on the ports of the services"));
        }

        return steps;

        void Add(ServiceConfig service)
        {
            ProcessSpec? own = new ServiceCommands(configStore.Config, project).Stop(service);
            string? container = service.Local.Container;
            steps.Add(own != null ? new PreviewStep(service.Name, own.Display, own.WorkingDirectory!, "after its job has ended")
                : string.IsNullOrEmpty(container) ? new PreviewStep(service.Name, "", "", "ends its job")
                : new PreviewStep(service.Name, ServiceCommands.StopContainer(container).Display, "", "when it runs in Docker; otherwise its job is ended"));
            if (service.Stop?.FreePorts == true)
            {
                steps.Add(new PreviewStep(service.Name, "", "", $"then ends what still listens on {string.Join(", ", service.Local.Ports)}"));
            }
        }
    }

    // ---- shared

    /// <summary>
    /// The list of listening ports, not a connection attempt: a probe every few seconds would count as failed logins for MySQL, which blocks the
    /// client's address after a while.
    /// </summary>
    private static HashSet<int> ListeningPorts() => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(end => end.Port).ToHashSet();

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
        return job == null ? null : new ServiceJob(job.Id, job.Meta.GetValueOrDefault(RunsInMeta) == nameof(EServiceRuntime.Process) ? EServiceRuntime.Process : EServiceRuntime.Docker);
    }

    private ProjectConfig Project(string id) => configStore.Config.FindProject(id) ?? throw ApiException.NotFound($"No project {id}");
    private static string QueueOf(ProjectConfig project) => $"services:{project.Id}";
    private static Dictionary<string, string> Meta(string service, string mode, EServiceRuntime runsIn) => new() { [ServiceMeta] = service, [ModeMeta] = mode, [RunsInMeta] = runsIn.ToString() };
}
