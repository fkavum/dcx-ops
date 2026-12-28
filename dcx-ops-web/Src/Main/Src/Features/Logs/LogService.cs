using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Ssh;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Logs;

/// <summary>Names from the config; the commands are built here.</summary>
/// <param name="Environment">Empty: local.</param>
public sealed record OpenLogRequest(string Project, string Service, string? Environment, string Source, int Lines = 200);

/// <summary>A log source as in a form, which need not be saved.</summary>
/// <param name="Container">Of the service in this environment, for a source without one of its own.</param>
public sealed record TestLogRequest(string Project, string? Environment, LogSourceConfig Source, string? Container = null, int Lines = 5);

/// <param name="Where">What was looked at: the container, or the path with the date filled in, and the host.</param>
/// <param name="Files">The files that match, the newest last.</param>
/// <param name="Lines">The last ones of the container or of the newest file.</param>
public sealed record LogTest(bool Ok, string Message, string Where, IReadOnlyList<string> Files, IReadOnlyList<string> Lines);

public sealed class LogService(IConfigStore configStore, ITailService tails, IToolResolver tools, ISshCommandBuilder ssh, IProcessRunner runner)
{
    private const int MaxLines = 50_000;

    public TailInfo Open(OpenLogRequest request)
    {
        ProjectConfig project = Find(request.Project);
        ServiceConfig service = project.FindService(request.Service) ?? throw ApiException.NotFound($"{project.Name} has no service {request.Service}");
        EnvironmentConfig environment = Find(project, request.Environment);
        ServiceEnvironmentConfig? place = service.In(environment.Name);
        LogSourceConfig source = place?.LogSources.FirstOrDefault(item => item.Name == request.Source)
                                 ?? throw ApiException.NotFound($"{project.Name} {service.Name} has no log source {request.Source} in {environment.Name}");
        return tails.Start(BuildTail(project, service, environment, source, Math.Clamp(request.Lines, 0, MaxLines)));
    }

    /// <summary>Whether the container or the file is there, with a look into it. Changes nothing.</summary>
    public async Task<LogTest> TestAsync(TestLogRequest request, CancellationToken cancellationToken)
    {
        ProjectConfig project = Find(request.Project);
        int lines = Math.Clamp(request.Lines, 1, 100);
        LogSourceConfig source = request.Source;
        string where = "";
        try
        {
            string? host = configStore.Config.HostOf(Find(project, request.Environment));
            string? container = FirstOf(source.Container, request.Container);
            string target = TargetOf(source, container);
            ConfigPaths paths = ConfigPaths.For(configStore.Config, project, host);
            where = $"{(source.Type == ELogSourceType.Docker ? $"container {target}" : paths.Resolve(LogPath.Fill(target, DateTime.Now)))} on {host ?? "this PC"}";
            if (!paths.IsRemote && source.Type == ELogSourceType.File)
            {
                return TestFile(LogCommands.LocalPattern(target, paths, DateTime.Now), where, lines);
            }

            if (!paths.IsRemote)
            {
                tools.Require("docker");
            }

            ProcessSpec command = paths.IsRemote
                ? SshFailure.Quick(ssh.BuildCommand(host, LogCommands.RemoteLook(source, container, paths, lines)))
                : new ProcessSpec("docker", "logs", "--tail", lines.ToString(), target);
            CapturedResult result = await runner.CaptureAsync(command, TimeSpan.FromSeconds(20), cancellationToken);
            List<string> output = Split(result.StdOut);
            if (!result.Succeeded)
            {
                return new LogTest(false, result.TimedOut ? "No answer in time." : SshFailure.LastLine(result.StdErr) ?? output.LastOrDefault() ?? $"Exit code {result.ExitCode}.", where, [], []);
            }

            if (source.Type == ELogSourceType.Docker)
            {
                List<string> shown = paths.IsRemote ? output : [..output, ..Split(result.StdErr)]; // a container writes to both
                return new LogTest(true, shown.Count == 0 ? "The container is there. It has not written anything yet." : "The container is there.", where, [], shown.TakeLast(lines).ToList());
            }

            const string mark = "@file ";
            List<string> files = output.TakeWhile(line => line.StartsWith(mark)).Select(line => line[mark.Length..]).ToList();
            return Describe(files, where, output.Skip(files.Count).ToList());
        }
        catch (ApiException e)
        {
            return new LogTest(false, e.Message, where, [], []);
        }
    }

    private static LogTest TestFile(string pattern, string where, int lines)
    {
        try
        {
            List<string> files = FileFollower.Find(pattern);
            return Describe(files, where, files.Count == 0 ? [] : FileFollower.LastLines(files[^1], lines));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new LogTest(false, e.Message, where, [], []);
        }
    }

    private static LogTest Describe(List<string> files, string where, IReadOnlyList<string> lines) => files.Count == 0
        ? new LogTest(false, "No file matches now. The log waits for one, so this is fine before the service has run.", where, [], [])
        : new LogTest(true, files.Count == 1 ? "1 file matches." : $"{files.Count} files match.", where, files.TakeLast(20).ToList(), lines);

    internal TailRequest BuildTail(ProjectConfig project, ServiceConfig service, EnvironmentConfig environment, LogSourceConfig source, int lines)
    {
        string? container = FirstOf(source.Container, service.In(environment.Name)?.Container);
        string target = TargetOf(source, container);
        string? host = configStore.Config.HostOf(environment);
        var request = new TailRequest($"{project.Name} {service.Name} · {(environment.IsLocal ? "" : $"{environment.Name} ")}{source.Name}", project.Id);
        ConfigPaths paths = ConfigPaths.For(configStore.Config, project, host);
        if (paths.IsRemote)
        {
            return request with
            {
                Pipeline = ssh.BuildCommand(host, LogCommands.Remote(source, container, paths, lines)),
                CommandLine = $"on {host}: {(source.Type == ELogSourceType.Docker ? $"docker logs -f --tail {lines} {target}" : $"tail -n {lines} -F {paths.Resolve(target)}")}",
            };
        }

        if (source.Type == ELogSourceType.Docker)
        {
            tools.Require("docker");
            return request with { Pipeline = LogCommands.LocalDocker(target, lines) };
        }

        Func<string> pattern = () => LogCommands.LocalPattern(target, paths, DateTime.Now);
        return request with
        {
            Body = new FileFollower(pattern, lines, source.NewestOnly).RunAsync,
            CommandLine = $"follow {(source.NewestOnly ? "the newest of " : "")}{pattern()} (last {lines} lines)",
        };
    }

    private static string TargetOf(LogSourceConfig source, string? container)
    {
        string? target = source.Type == ELogSourceType.Docker ? container : source.Path;
        if (string.IsNullOrWhiteSpace(target))
        {
            throw ApiException.BadRequest($"The log source {source.Name} has no {(source.Type == ELogSourceType.Docker ? "container" : "path")} in the config.");
        }

        return source.Type == ELogSourceType.File && LogPath.FindProblem(target) is { } problem ? throw ApiException.BadRequest(problem) : target.Trim();
    }

    private ProjectConfig Find(string id) => configStore.Config.FindProject(id) ?? throw ApiException.NotFound($"No project {id}");

    private static EnvironmentConfig Find(ProjectConfig project, string? name) =>
        project.FindEnvironment(string.IsNullOrEmpty(name) ? EnvironmentConfig.LocalName : name) ?? throw ApiException.NotFound($"{project.Name} has no environment {name}");

    private static string? FirstOf(string? first, string? second) => string.IsNullOrWhiteSpace(first) ? second : first;
    private static List<string> Split(string text) => text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).ToList();
}
