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

/// <param name="Before">Null: the last lines.</param>
public sealed record OlderRequest(string Project, string Service, string? Environment, string Source, LogCursor? Before, int Lines = 5000);

/// <summary>A log source as in a form, which need not be saved.</summary>
/// <param name="Container">Of the service in this environment, for a source without one of its own.</param>
public sealed record TestLogRequest(string Project, string? Environment, LogSourceConfig Source, string? Container = null, int Lines = 5);

/// <param name="Where">What was looked at: the container, or the path with the date filled in, and the host.</param>
/// <param name="Files">The files that match, the newest last.</param>
/// <param name="Lines">The last ones of the container or of the newest file.</param>
public sealed record LogTest(bool Ok, string Message, string Where, IReadOnlyList<string> Files, IReadOnlyList<string> Lines);

public sealed class LogService(IConfigStore configStore, ITailService tails, IToolResolver tools, ISshCommandBuilder ssh, IProcessRunner runner, HostLinks links)
{
    private const int MaxLines = 50_000;

    /// <summary>The lines of a container come with their time in front (<see cref="LogText.StampLength"/>), and those of a file with marks (<see cref="PaneFileOutput"/>).</summary>
    public TailInfo Open(OpenLogRequest request) =>
        tails.Start(BuildTail(LogPlace.Find(configStore.Config, request.Project, request.Service, request.Environment, request.Source), Math.Clamp(request.Lines, 0, MaxLines)));

    /// <summary>Whether the container or the file is there, with a look into it. Changes nothing.</summary>
    public async Task<LogTest> TestAsync(TestLogRequest request, CancellationToken cancellationToken)
    {
        ProjectConfig project = configStore.Config.FindProject(request.Project) ?? throw ApiException.NotFound($"No project {request.Project}");
        int lines = Math.Clamp(request.Lines, 1, 100);
        LogSourceConfig source = request.Source;
        string where = "";
        try
        {
            string? host = configStore.Config.HostOf(LogPlace.FindEnvironment(project, request.Environment));
            string? container = string.IsNullOrWhiteSpace(source.Container) ? request.Container : source.Container;
            string target = LogPlace.TargetOf(source, container);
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

    internal TailRequest BuildTail(LogPlace place, int lines)
    {
        (ProjectConfig project, ServiceConfig service, EnvironmentConfig environment, LogSourceConfig source) = place;
        string target = place.Target;
        string? host = configStore.Config.HostOf(environment);
        var request = new TailRequest($"{project.Name} {service.Name} · {(environment.IsLocal ? "" : $"{environment.Name} ")}{source.Name}", project.Id);
        ConfigPaths paths = ConfigPaths.For(configStore.Config, project, host);
        bool isDocker = source.Type == ELogSourceType.Docker;
        if (paths.IsRemote)
        {
            string path = isDocker ? "" : paths.Resolve(target);
            ProcessSpec command = ssh.BuildCommand(host, isDocker ? LogCommands.RemoteDocker(target, lines) : LogCommands.RemoteFiles(path, source.NewestOnly, lines));
            return request with
            {
                Body = (output, cancellationToken) => FollowRemoteAsync(host!, command, isDocker ? null : path, output, cancellationToken),
                CommandLine = $"on {host}: {(isDocker ? $"docker logs -f --tail {lines} {target}" : $"follow {(source.NewestOnly ? "the newest of " : "")}{path} (last {lines} lines)")}",
            };
        }

        if (isDocker)
        {
            tools.Require("docker");
            ProcessSpec command = LogCommands.LocalDocker(target, lines);
            return request with
            {
                Body = (output, cancellationToken) =>
                {
                    var merger = new LineMerger(output);
                    return runner.RunAsync(command, merger.NewWriter(), merger.NewWriter(), cancellationToken);
                },
                CommandLine = command.Display,
            };
        }

        Func<string> pattern = () => LogCommands.LocalPattern(target, paths, DateTime.Now);
        return request with
        {
            Body = (output, cancellationToken) => new FileFollower(pattern, lines, source.NewestOnly).RunAsync(new PaneFileOutput(output, marks: true), cancellationToken),
            CommandLine = $"follow {(source.NewestOnly ? "the newest of " : "")}{pattern()} (last {lines} lines)",
        };
    }

    /// <summary>Through the connection that the alerts have to this host, when there is one; else with a login of its own.</summary>
    /// <param name="path">Null: a container.</param>
    private async Task<int> FollowRemoteAsync(string host, ProcessSpec command, string? path, IOutputWriter output, CancellationToken cancellationToken)
    {
        using IDisposable? hold = links.Find(host)?.TryHold();
        command = hold == null ? command : links.For(host).Through(command);
        if (path == null)
        {
            return await runner.RunAsync(command, new RemoteLineFilter(output), output, cancellationToken);
        }

        using var broken = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            return await runner.RunAsync(command, new RemoteFileReader(new PaneFileOutput(output, marks: true), path, broken.Cancel), output, broken.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("A file changed while it was read. Open the log again.");
        }
    }

    private static List<string> Split(string text) => text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).ToList();
}
