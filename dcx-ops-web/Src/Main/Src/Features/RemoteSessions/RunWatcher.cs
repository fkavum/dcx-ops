using System.Globalization;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Scheduling;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Logs;
using Main.Features.Notifications;
using Main.Features.Ssh.Contracts;

namespace Main.Features.RemoteSessions;

/// <summary>
/// Tells when a run in a screen session ends, for those that somebody wants to hear about. Their hosts are asked once a minute, through the one
/// connection that the watched logs of a host use, too: that one knows when to try again a host that is off, or refuses the login.
/// </summary>
public sealed class RunWatcher(
    RunNotices notices, IConfigStore configStore, ISshCommandBuilder ssh, IProcessRunner runner, HostLinks links, INotifier notifier, IConfiguration configuration, TimeProvider time)
    : IBackgroundTaskSource
{
    public const string TaskId = "run-watch";

    /// <summary>How much of the log goes into a message.</summary>
    private const int LinesOfFailure = 8, LinesOfSuccess = 3, MaxLine = 300;

    private static readonly TimeSpan Answer = TimeSpan.FromSeconds(20);

    /// <summary>Later than this a message says when the run really ended.</summary>
    private static readonly TimeSpan Late = TimeSpan.FromSeconds(90);

    /// <summary>A host that is gone for good would be tried forever.</summary>
    internal static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(7);

    /// <summary>The host gets this chance after a start of the app, however long that was off.</summary>
    private static readonly TimeSpan FirstTries = TimeSpan.FromHours(1);

    private readonly DateTime _startedAt = time.GetUtcNow().UtcDateTime;
    private readonly object _lock = new();
    private readonly Dictionary<string, IDisposable> _held = [];

    /// <summary>For tests: how long a round waits for a connection that is just being made.</summary>
    internal TimeSpan ConnectTime { get; init; } = TimeSpan.FromSeconds(15);

    private bool IsOff { get; } = string.Equals(configuration[BackgroundScheduler.Switch], "off", StringComparison.OrdinalIgnoreCase);
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public IEnumerable<BackgroundTask> GetTasks()
    {
        int count = notices.List().Count;
        if (count == 0 || notices.Paused)
        {
            KeepLinks([]);
        }

        return count == 0 ? [] :
        [
            new BackgroundTask(TaskId, "Runs in screen", ScheduleConfig.EveryMinutes(1), RunAsync)
            {
                Description = "Looks whether the runs with “Notify me when it ends” have ended",
                Page = "/general/remote-runs",
                RunAtStart = true, // one may have ended while the app was off
                Timeout = TimeSpan.FromMinutes(2),
                Enabled = !notices.Paused,
                SetEnabled = on => notices.Paused = !on,
            },
        ];
    }

    /// <summary>One look at all of them.</summary>
    internal async Task<string?> RunAsync(CancellationToken cancellationToken)
    {
        if (configStore.Current.Error != null)
        {
            return "The config cannot be read, so the hosts are not known";
        }

        List<IGrouping<string, WatchedRun>> hosts = notices.List().GroupBy(run => run.Host).ToList();
        List<string> remote = hosts.Select(host => host.Key).Where(host => !ssh.IsLocal(host) && configStore.Config.FindHost(host) != null).ToList();
        remote.Where(notices.TakeReached).ToList().ForEach(host => links.For(host).TryNow());
        KeepLinks(remote);
        try
        {
            string?[] problems = await Task.WhenAll(hosts.Select(host => CheckHostAsync(host.Key, host.ToList(), cancellationToken)));
            int left = notices.List().Count;
            return string.Join(". ", problems.OfType<string>().Prepend(left == 0 ? "All have ended" : $"{left} still {(left == 1 ? "runs" : "run")}"));
        }
        finally
        {
            KeepLinks(IsOff ? [] : notices.List().Select(run => run.Host).ToHashSet(), addNew: false);
        }
    }

    /// <summary>A connection stays while there is something to watch on its host: one login, not one a minute.</summary>
    private void KeepLinks(IEnumerable<string> hosts, bool addNew = true)
    {
        lock (_lock)
        {
            HashSet<string> wanted = hosts.ToHashSet();
            foreach (string host in _held.Keys.Where(host => !wanted.Contains(host)).ToList())
            {
                _held.Remove(host, out IDisposable? link);
                link!.Dispose();
            }

            foreach (string host in wanted.Where(host => addNew && !_held.ContainsKey(host)))
            {
                _held[host] = links.For(host).Hold();
            }
        }
    }

    /// <returns>Why nothing is known; null when it is.</returns>
    private async Task<string?> CheckHostAsync(string host, IReadOnlyList<WatchedRun> runs, CancellationToken cancellationToken)
    {
        bool isLocal = ssh.IsLocal(host);
        if (!isLocal && configStore.Config.FindHost(host) == null)
        {
            foreach (WatchedRun run in runs)
            {
                TellUnknown(run, $"The host \"{host}\" is not in the config any more.");
            }

            return null;
        }

        (string? output, string? problem) = await AskAsync(isLocal ? null : host, runs.Select(run => run.Session), cancellationToken);
        IReadOnlyList<RunCheck> checks = [];
        try
        {
            checks = output == null ? [] : RunCheck.ParseAll(output);
        }
        catch (FormatException e)
        {
            problem = e.Message;
        }

        foreach (WatchedRun run in runs)
        {
            if (problem != null)
            {
                Miss(run, problem);
            }
            else if (checks.FirstOrDefault(check => check.Name == run.Session) is { } check)
            {
                Look(run, check);
            }
        }

        return problem == null ? null : $"{Label(host)}: {problem}";
    }

    private async Task<(string? Output, string? Problem)> AskAsync(string? host, IEnumerable<string> sessions, CancellationToken cancellationToken)
    {
        ProcessSpec command;
        try
        {
            command = ssh.BuildCommand(host, "exec bash -s") with { StdinText = SessionScripts.Check(sessions) + "\n" };
        }
        catch (ApiException e)
        {
            return (null, e.Message);
        }

        if (host != null)
        {
            HostLink link = links.For(host);
            try
            {
                await link.WaitAsync(cancellationToken).WaitAsync(ConnectTime, cancellationToken);
            }
            catch (TimeoutException)
            {
                return (null, link.Reason ?? "no connection yet");
            }

            command = link.Through(command);
        }

        CapturedResult result = await runner.CaptureAsync(command, Answer, cancellationToken);
        return result.Succeeded ? (result.StdOut, null)
            : (null, result.TimedOut ? $"no answer within {Answer.TotalSeconds:0} seconds" : result.StdErr.Trim() is { Length: > 0 } error ? error.Split('\n')[^1] : $"exit code {result.ExitCode}");
    }

    private void Look(WatchedRun run, RunCheck check)
    {
        bool isLost = check.State is null or ERunState.Interrupted;
        if (isLost && !run.WasLost)
        {
            // Once more, a minute later: this ends the watching for good.
            notices.Change(run.Host, run.Session, current => current with { WasLost = true, UnreachableSince = null });
            return;
        }

        switch (check.State)
        {
            case null:
                TellUnknown(run, "The folder with its log and its exit code is not on the host any more.");
                break;
            case ERunState.Running:
                notices.Change(run.Host, run.Session, current => current with { WasLost = false, UnreachableSince = null });
                TellWaiting(run, check);
                break;
            default:
                TellEnd(run, check);
                break;
        }
    }

    private void Miss(WatchedRun run, string reason)
    {
        DateTime since = run.UnreachableSince ?? Now;
        if (Now - since > GiveUpAfter && Now - _startedAt > FirstTries)
        {
            TellUnknown(run, $"The host could not be asked for {GiveUpAfter.TotalDays:0} days, so nobody looks after the run any more. The last reason: {reason}");
        }
        else
        {
            notices.Change(run.Host, run.Session, current => current with { UnreachableSince = since });
        }
    }

    // ---- the messages

    private void TellEnd(WatchedRun run, RunCheck check)
    {
        // As it is now: the switch may have been changed meanwhile.
        if (notices.Take(run.Host, run.Session) is not { } wanted || check.State == ERunState.Cancelled || (wanted.Interrupted && check.ExitCode == 130)
            || (check.State == ERunState.Succeeded && wanted.Notify == ENotifyEnd.OnFailure))
        {
            return;
        }

        bool isGood = check.State == ERunState.Succeeded;
        string took = $"after {JobEndNotices.TimeText(check.Took)}";
        List<string> lines = check.State switch
        {
            ERunState.Failed => [$"It ended with exit code {check.ExitCode}."],
            ERunState.Interrupted => ["Its screen session is gone and there is no exit code: it was killed, or the machine was restarted."],
            _ => [],
        };
        if (check.EndedAgo > Late || Now - check.EndedAgo < _startedAt.AddSeconds(-10))
        {
            string at = TimeZoneInfo.ConvertTimeFromUtc(Now - check.EndedAgo, time.LocalTimeZone).ToString("ddd d MMM, HH:mm", CultureInfo.InvariantCulture);
            lines.Add($"That was on {at}, {JobEndNotices.TimeText(check.EndedAgo)} ago: DCX Ops was not running then, or could not ask.");
        }

        List<string> log = LastLines(check.Tail, isGood ? LinesOfSuccess : LinesOfFailure);
        if (log.Count > 0)
        {
            lines.AddRange(["The end of its log:", ..log]);
        }

        Send(wanted, isGood ? ENotificationSeverity.Info : ENotificationSeverity.Problem,
            check.State switch { ERunState.Succeeded => $"is done {took}", ERunState.Failed => $"failed {took}", _ => $"broke off {took}" }, lines);
    }

    private void TellUnknown(WatchedRun run, string reason)
    {
        if (notices.Take(run.Host, run.Session) is { } wanted)
        {
            Send(wanted, ENotificationSeverity.Problem, "is watched no more", [reason, "How it ended is not known."]);
        }
    }

    private void TellWaiting(WatchedRun run, RunCheck check)
    {
        if (run is not { Notify: ENotifyEnd.On, ToldWaiting: false } || check.Question is not { } question)
        {
            return;
        }

        notices.Change(run.Host, run.Session, current => current with { ToldWaiting = true });
        Send(run, ENotificationSeverity.Info, "seems to wait for input", ["Nothing came since this line:", LogText.Cut(notifier.Mask(question), MaxLine)], "/input");
    }

    private void Send(WatchedRun run, ENotificationSeverity severity, string what, IReadOnlyList<string> lines, string about = "") =>
        notifier.Notify(new NotificationEvent(severity, $"{run.Title} on {Label(run.Host)} {what}")
        {
            Lines = lines,
            Project = run.Project,
            Page = $"/general/remote-runs/{(run.Host.Length == 0 ? "-" : Uri.EscapeDataString(run.Host))}/{run.Session}",
            DedupKey = $"run/{run.Host}/{run.Session}{about}",
            RepeatAfter = TimeSpan.FromDays(365),
        });

    /// <summary>Masked as a whole, as a key may go over several lines, and before anything is cut off.</summary>
    private List<string> LastLines(string tail, int count) =>
        notifier.Mask(tail).Split('\n').Select(line => line.TrimEnd()).Where(line => line.Length > 0).TakeLast(count).Select(line => LogText.Cut(line, MaxLine)).ToList();

    private string Label(string host) => ssh.IsLocal(host) ? "this PC" : host;
}
