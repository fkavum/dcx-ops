using System.Diagnostics;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Ssh;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Logs.Alerts;

public enum EWatchState
{
    Connecting,
    Connected,

    /// <summary>It will be tried again by itself.</summary>
    Waiting,

    /// <summary>Somebody has to do something first.</summary>
    Failed,
}

/// <param name="Reason">Why it is not connected.</param>
/// <param name="NextTry">Null: as soon as the reason is gone, or it is connected.</param>
public sealed record WatchStatus(EWatchState State, string? Reason, DateTime Since, DateTime? NextTry = null);

/// <summary>
/// Follows one log for all the rules about it, for as long as it is wanted: it begins again when the container was restarted or the connection
/// broke, where it stopped, so nothing is read twice and nothing is missed. The first time it begins with what is written from then on.
/// </summary>
/// <param name="onLine">The file (empty for a container) and the line.</param>
/// <param name="resume">Of an earlier run of the app, for files.</param>
public sealed class SourceWatcher(
    LogPlace place, IConfigStore configStore, IToolResolver tools, ISshCommandBuilder ssh, IProcessRunner runner, HostLinks links, TimeProvider time,
    Action<string, string> onLine, IReadOnlyList<FilePosition>? resume)
{
    private static readonly TimeSpan[] Waits =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1)];

    /// <summary>One that ran for so long was all right; the next time counts as the first again.</summary>
    private static readonly TimeSpan Good = TimeSpan.FromSeconds(30);

    /// <summary>A command that has not complained after this time follows its log: a quiet log says nothing.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _stop = new();
    private LineFileOutput? _lines;
    private IReadOnlyList<FilePosition>? _files = resume;
    private Func<IReadOnlyList<FilePosition>?>? _readPositions;

    /// <summary>The time of the last line of a container.</summary>
    private string? _lastStamp;

    private Task _run = Task.CompletedTask;
    private long _lineCount;
    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Shorter in tests.</summary>
    internal Func<TimeSpan, TimeSpan> Shorten { get; init; } = wait => wait;

    public LogPlace Place => place;
    public string? Host { get; } = configStore.Config.HostOf(place.Environment);
    public WatchStatus Status { get; private set; } = new(EWatchState.Connecting, null, time.GetUtcNow().UtcDateTime);
    public long LineCount => Interlocked.Read(ref _lineCount);
    public DateTime? LastLine { get; private set; }

    /// <summary>How often it began to follow; more than once when it had to begin again.</summary>
    public int Starts { get; private set; }

    /// <summary>For files; null while nothing is known.</summary>
    public IReadOnlyList<FilePosition>? GetPositions() => _readPositions is { } read ? read() : _files;

    public void Start() => _run = Task.Run(RunAsync);

    public async Task StopAsync()
    {
        await _stop.CancelAsync();
        await _run;
    }

    public void TryNow() => _wake.TrySetResult();

    /// <summary>One for all runs: what a connection that broke had begun, the next one completes.</summary>
    private LineFileOutput Lines => _lines ??= new LineFileOutput(Take);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private async Task RunAsync()
    {
        using IDisposable? hold = Host == null ? null : links.For(Host).Hold();
        int failures = 0;
        try
        {
            while (true)
            {
                if (Host != null && links.For(Host) is { IsUp: false } link)
                {
                    await WaitForLinkAsync(link);
                }

                DateTime started = Now;
                Set(EWatchState.Connecting);
                (bool isLasting, string reason) = await FollowAsync();
                failures = Now - started > Good ? 0 : failures;
                TimeSpan wait = Shorten(Waits[Math.Min(failures++, Waits.Length - 1)]);
                Set(isLasting ? EWatchState.Failed : EWatchState.Waiting, reason, Now + wait);
                await Task.WhenAny(_wake.Task, Task.Delay(wait, _stop.Token));
                _stop.Token.ThrowIfCancellationRequested();
                if (_wake.Task.IsCompleted)
                {
                    _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task WaitForLinkAsync(HostLink link)
    {
        Task up = link.WaitAsync(_stop.Token);
        while (!up.IsCompleted)
        {
            if (link.Reason == null)
            {
                Set(EWatchState.Connecting);
            }
            else
            {
                Set(link.NeedsUser ? EWatchState.Failed : EWatchState.Waiting, link.Reason, link.NextTry);
            }

            await Task.WhenAny(up, Task.Delay(TimeSpan.FromMilliseconds(500), _stop.Token));
        }

        await up;
    }

    /// <summary>Until it ends.</summary>
    /// <returns>Whether waiting does not help, and why it ended.</returns>
    private async Task<(bool IsLasting, string Reason)> FollowAsync()
    {
        Starts++;
        try
        {
            string target = place.Target;
            ConfigPaths paths = ConfigPaths.For(configStore.Config, place.Project, Host);
            return place.Source.Type == ELogSourceType.Docker ? await FollowContainerAsync(target)
                : Host == null ? await FollowFilesAsync(target, paths)
                : await FollowRemoteFilesAsync(paths.Resolve(target));
        }
        catch (ApiException e)
        {
            return (true, e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (false, e.Message);
        }
    }

    private async Task<(bool, string)> FollowFilesAsync(string target, ConfigPaths paths)
    {
        var follower = new FileFollower(() => LogCommands.LocalPattern(target, paths, DateTime.Now), 0, place.Source.NewestOnly, _files);
        _readPositions = () => follower.HasLooked ? follower.GetPositions() : _files;
        try
        {
            Set(EWatchState.Connected);
            await follower.RunAsync(Lines, _stop.Token);
            return (false, "It ended.");
        }
        finally
        {
            KeepPositions();
        }
    }

    private async Task<(bool, string)> FollowRemoteFilesAsync(string path)
    {
        using var broken = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var reader = new RemoteFileReader(Lines, path, broken.Cancel);
        // Until it has answered, what was known before counts.
        _readPositions = () => reader.HasAnswered ? Merge(_files, reader.GetPositions()) : _files;
        var errors = new LastLines();
        try
        {
            string command = LogCommands.RemoteFiles(path, place.Source.NewestOnly, 0, _files);
            int code = await RunAsync(links.For(Host!).Through(ssh.BuildCommand(Host, command)), reader, errors, () => reader.HasAnswered, broken.Token);
            return (false, Explain(errors.Text, reader.Stray, code));
        }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
        {
            return (false, "A file changed while it was read.");
        }
        finally
        {
            KeepPositions();
        }
    }

    private void KeepPositions()
    {
        _files = _readPositions!();
        _readPositions = null;
    }

    private static IReadOnlyList<FilePosition> Merge(IReadOnlyList<FilePosition>? before, IReadOnlyList<FilePosition> now) =>
        [..now, ..(before ?? []).Where(file => now.All(other => other.Path != file.Path)).Take(100)];

    private async Task<(bool, string)> FollowContainerAsync(string container)
    {
        // At the first time from now on, by the clock of the host. Later from the last line that was read.
        string? since = _lastStamp, message = null, seen = null;
        if (Host == null)
        {
            tools.Require("docker");
            _lastStamp ??= $"{Now:yyyy-MM-ddTHH:mm:ss.fffffff}00Z";
        }

        void Read(string line)
        {
            if (LogText.StampOf(line) is not { } stamp)
            {
                message = line.Trim().Length > 0 ? line.Trim() : message; // docker itself
                return;
            }

            seen = stamp;
            if (since != null && string.CompareOrdinal(stamp, since) <= 0)
            {
                return; // "since" begins with the line that was read last
            }

            // The two outputs of a container may come in another order than they were written.
            _lastStamp = string.CompareOrdinal(stamp, _lastStamp) > 0 ? stamp : _lastStamp;
            Take("", line[(LogText.StampLength + 1)..]);
        }

        int code;
        var errors = new LastLines();
        object oneAtATime = new();
        void ReadOne(string line)
        {
            lock (oneAtATime)
            {
                Read(line);
            }
        }

        if (Host == null)
        {
            ProcessSpec command = LogCommands.LocalDockerSince(container, _lastStamp!, isFirst: since == null);
            code = await RunAsync(command, new LineReader(ReadOne), new LineReader(ReadOne), () => seen != null, _stop.Token);
        }
        else
        {
            var output = new RemoteLineFilter(new LineReader(ReadOne), clock => _lastStamp ??= clock.Replace("Z", ".000000000Z"));
            ProcessSpec command = links.For(Host).Through(ssh.BuildCommand(Host, LogCommands.RemoteDockerSince(container, since)));
            code = await RunAsync(command, output, errors, () => seen != null, _stop.Token);
        }

        string text = errors.Text;
        return (false, code == 0 && text.Length == 0 ? $"The container {container} is not running." : Explain(text, message, code));
    }

    private string Explain(string errors, string? message, int code) =>
        Host != null && SshFailure.IsIn(errors) ? SshFailure.Explain(errors, false, links.HostOf(Host)).Message
            : message ?? SshFailure.LastLine(errors) ?? $"It ended with code {code}.";

    /// <summary>Runs it, and says "connected" as soon as something came or nothing went wrong for a moment.</summary>
    private async Task<int> RunAsync(ProcessSpec command, IOutputWriter output, IOutputWriter errors, Func<bool> hasAnswered, CancellationToken cancellationToken)
    {
        Task<int> run = runner.RunAsync(command, output, errors, cancellationToken);
        var watch = Stopwatch.StartNew();
        while (!run.IsCompleted && !hasAnswered() && watch.Elapsed < Quiet)
        {
            await Task.WhenAny(run, Task.Delay(100, CancellationToken.None));
        }

        if (!run.IsCompleted)
        {
            Set(EWatchState.Connected);
        }

        return await run;
    }

    private void Take(string file, string line)
    {
        Interlocked.Increment(ref _lineCount);
        LastLine = Now;
        onLine(file, line);
    }

    private void Set(EWatchState state, string? reason = null, DateTime? nextTry = null)
    {
        WatchStatus now = Status;
        Status = new WatchStatus(state, reason, now.State == state ? now.Since : Now, nextTry);
    }
}
