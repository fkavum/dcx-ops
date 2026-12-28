using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Scheduling;
using Main.Features.Notifications;
using Main.Features.Ssh.Contracts;
using Main.Features.Status;

namespace Main.Features.Logs.Alerts;

/// <summary>
/// Follows every log that a rule is about, whether or not a page is open: one <see cref="SourceWatcher"/> for each log, however many rules there are
/// about it. Looks every second whether the config wants others now.
/// </summary>
public sealed class LogWatcher(
    IConfigStore configStore, IToolResolver tools, ISshCommandBuilder ssh, IProcessRunner runner, HostLinks links, INotifier notifier, AlertStore store, IStatusMonitor status,
    IConfiguration configuration, TimeProvider time, ILogger<LogWatcher> logger) : IHostedService
{
    private static readonly TimeSpan TickEvery = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SavePositionsEvery = TimeSpan.FromSeconds(5);

    /// <summary>Also when nothing was written: the time says how long the app was off.</summary>
    private static readonly TimeSpan SaveTimeEvery = TimeSpan.FromMinutes(5);

    /// <summary>After a longer pause files are followed from their end: what happened long ago is no news.</summary>
    internal static readonly TimeSpan ResumeWithin = TimeSpan.FromDays(1);

    /// <summary>Not at once: a project whose file cannot be read right now has no rules either.</summary>
    private static readonly TimeSpan ForgetAfter = TimeSpan.FromDays(90);

    private readonly object _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, Watched> _watched = [];
    private Task _loop = Task.CompletedTask;
    private IDisposable? _statusEvents;

    /// <summary>What was looked at last, to notice a change.</summary>
    private (AppConfig Config, bool Paused)? _seen;

    private Dictionary<string, List<string>> _ruleNames = [];
    private DateTime _positionsRead;
    private DateTime _positionsSaved;
    private string _savedPositions = "";

    private sealed record Watched(string Signature, SourceWatcher Watcher, SourceMatcher Matcher);

    /// <summary>For tests.</summary>
    internal Func<TimeSpan, TimeSpan> Shorten { get; init; } = wait => wait;

    /// <summary>This instance does nothing by itself, see <see cref="BackgroundScheduler.Switch"/>.</summary>
    public bool IsOff { get; } = string.Equals(configuration[BackgroundScheduler.Switch], "off", StringComparison.OrdinalIgnoreCase);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!IsOff)
        {
            // It is back: no need to wait for the next try.
            _statusEvents = status.OnCheck(state =>
            {
                if (state.Item.Group == EStatusGroup.Host && state.State == EStatusState.Online && state.Item.Host is { } host)
                {
                    links.Find(host)?.TryNow();
                }
            });
            _loop = Task.Run(LoopAsync, CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _statusEvents?.Dispose();
        await _stop.CancelAsync();
        await _loop;
        SavePositions(always: true);
        List<Watched> open;
        lock (_lock)
        {
            open = [.._watched.Values];
            _watched.Clear();
        }

        open.ForEach(item => item.Matcher.SetRules([])); // sends what waits for its next lines
        await Task.WhenAny(Task.WhenAll([..open.Select(item => item.Watcher.StopAsync()), links.EndAsync()]), Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None));
        store.Dispose();
    }

    public IReadOnlyList<(SourceWatcher Watcher, SourceMatcher Matcher)> GetWatched()
    {
        lock (_lock)
        {
            return _watched.Values.Select(item => (item.Watcher, item.Matcher)).ToList();
        }
    }

    /// <summary>The user does not want to wait for the next try.</summary>
    public void TryNow()
    {
        foreach ((SourceWatcher watcher, _) in GetWatched())
        {
            if (watcher.Host != null)
            {
                links.Find(watcher.Host)?.TryNow();
            }

            watcher.TryNow();
        }
    }

    private async Task LoopAsync()
    {
        using var timer = new PeriodicTimer(TickEvery);
        try
        {
            do
            {
                try
                {
                    Tick();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogError(e, "The logs could not be watched");
                }
            }
            while (await timer.WaitForNextTickAsync(_stop.Token));
        }
        catch (OperationCanceledException)
        {
        }
    }

    internal void Tick()
    {
        ConfigSnapshot current = configStore.Current;
        (AppConfig, bool) now = (current.Config, store.Paused);
        if (current.Error == null && _seen != now)
        {
            FollowNames(current.Config);
            links.OnConfigChange();
            Sync(current.Config, now.Item2);
            store.Forget(current.Config.Projects.SelectMany(project => project.LogAlerts.Select(rule => AlertStore.KeyOf(project.Id, rule.Name))).ToHashSet(), time.GetUtcNow().UtcDateTime - ForgetAfter);
            _seen = now;
        }

        foreach ((_, SourceMatcher matcher) in GetWatched())
        {
            matcher.Tick();
        }

        if (time.GetUtcNow().UtcDateTime - _positionsRead > SavePositionsEvery)
        {
            SavePositions();
        }
    }

    private void Sync(AppConfig config, bool paused)
    {
        Dictionary<string, (LogPlace Place, List<LogAlertConfig> Rules)> wanted = paused ? [] : FindWanted(config).ToDictionary(item => item.Place.Key);
        lock (_lock)
        {
            foreach ((string key, Watched item) in _watched.ToList())
            {
                if (!wanted.TryGetValue(key, out (LogPlace Place, List<LogAlertConfig> Rules) still) || SignatureOf(config, still.Place) != item.Signature)
                {
                    _watched.Remove(key);
                    item.Matcher.SetRules([]);
                    _ = item.Watcher.StopAsync();
                }
            }

            foreach ((string key, (LogPlace place, List<LogAlertConfig> rules)) in wanted)
            {
                if (!_watched.TryGetValue(key, out Watched? item))
                {
                    var matcher = new SourceMatcher(place, notifier, store, time);
                    matcher.SetRules(rules);
                    item = new Watched(SignatureOf(config, place), new SourceWatcher(place, configStore, tools, ssh, runner, links, time, matcher.Add, FindResume(place)) { Shorten = Shorten }, matcher);
                    _watched[key] = item;
                    item.Watcher.Start();
                }
                else
                {
                    item.Matcher.SetRules(rules);
                }
            }
        }
    }

    public static IEnumerable<(LogPlace Place, List<LogAlertConfig> Rules)> FindWanted(AppConfig config) =>
        from project in config.Projects
        from place in LogPlace.All(project)
        let rules = project.LogAlerts.Where(rule => IsUsable(rule) && rule.Watches(place.Service.Name, place.Environment.Name, place.Source.Name)).ToList()
        where rules.Count > 0 && (place.Environment.IsLocal || !string.IsNullOrEmpty(place.Environment.Host))
        select (place, rules);

    /// <summary>A file that was edited by hand may hold anything; the page says what is wrong with it.</summary>
    private static bool IsUsable(LogAlertConfig rule) => rule is { Enabled: true, Pattern.Length: > 0, Count: > 0, WithinMinutes: > 0, CooldownMinutes: > 0 }
        && LogPattern.FindProblem(rule.Pattern, rule.Regex, rule.MatchCase) == null
        && (string.IsNullOrEmpty(rule.Ignore) || LogPattern.FindProblem(rule.Ignore, rule.Regex, rule.MatchCase) == null);

    /// <summary>With another one it is another log, and followed from the beginning.</summary>
    private static string SignatureOf(AppConfig config, LogPlace place)
    {
        string? host = config.HostOf(place.Environment);
        HostConfig? remote = host == null ? null : config.FindHost(host);
        return string.Join('\n', place.Project.Name, host, remote?.Alias, remote?.Address, remote?.Port, remote?.User, remote?.Key, remote?.ProjectsRoot, config.ProjectsRoot, place.Project.RootPath,
            place.Source.Type, place.Container, place.Source.Path, place.Source.NewestOnly);
    }

    /// <summary>Only when the app starts. After a pause, or with another config, a log is followed from then on.</summary>
    private IReadOnlyList<FilePosition>? FindResume(LogPlace place) => _seen == null && place.Source.Type == ELogSourceType.File
        && store.FindPositions(PositionKey(place)) is { } saved && time.GetUtcNow().UtcDateTime - saved.Time < ResumeWithin ? saved.Files : null;

    /// <summary>With the path: another one has nothing to do with these positions.</summary>
    private static string PositionKey(LogPlace place) => $"{place.Key}: {place.Source.Path}{(place.Source.NewestOnly ? " (newest)" : "")}";

    private void SavePositions(bool always = false)
    {
        DateTime now = _positionsRead = time.GetUtcNow().UtcDateTime;
        var positions = GetWatched().Where(item => item.Watcher.Place.Source.Type == ELogSourceType.File).Select(item => (item.Watcher.Place, Files: item.Watcher.GetPositions()))
            .Where(item => item.Files != null).ToDictionary(item => PositionKey(item.Place), item => new AlertStore.SourcePositions(now, item.Files!));
        string text = string.Join('\n', positions.SelectMany(item => item.Value.Files.Select(file => $"{item.Key} {file}")));
        if (positions.Count > 0 && (always || text != _savedPositions || now - _positionsSaved > SaveTimeEvery))
        {
            store.SetPositions(positions);
            (_savedPositions, _positionsSaved) = (text, now);
        }
    }

    /// <summary>What is remembered about a rule follows its new name, and goes with it.</summary>
    private void FollowNames(AppConfig config)
    {
        Dictionary<string, List<string>> names = config.Projects.ToDictionary(project => project.Id, project => project.LogAlerts.Select(rule => rule.Name).ToList());
        foreach ((string project, List<string> before) in _ruleNames)
        {
            if (!names.TryGetValue(project, out List<string>? after))
            {
                names[project] = before; // cannot be read right now, or was removed
                continue;
            }

            List<string> gone = before.Except(after).ToList(), added = after.Except(before).ToList();
            // A rule that gets a new name keeps its place in the list.
            bool isRename = gone.Count == 1 && added.Count == 1 && before.IndexOf(gone[0]) == after.IndexOf(added[0]);
            gone.ForEach(name => store.Rename(project, name, isRename ? added[0] : null));
        }

        _ruleNames = names;
    }
}

/// <summary>Shows it in the list of everything that runs by itself, with the switch for all of it. The following itself goes on all the time.</summary>
public sealed class LogAlertTask(IConfigStore configStore, AlertStore store, LogWatcher watcher) : IBackgroundTaskSource
{
    public IEnumerable<BackgroundTask> GetTasks() => configStore.Config.Projects.All(project => project.LogAlerts.Count == 0) ? [] :
    [
        new BackgroundTask("log-alerts", "Log alerts", ScheduleConfig.EveryMinutes(5), _ => Task.FromResult<string?>(Describe(watcher.GetWatched().Select(item => item.Watcher.Status.State).ToList())))
        {
            Description = "Follows the logs that have alerts all the time; every few minutes it notes here how that goes",
            Page = "/general/logs/alerts",
            Enabled = !store.Paused,
            SetEnabled = on => store.Paused = !on,
        },
    ];

    public static string Describe(IReadOnlyList<EWatchState> states)
    {
        int connected = states.Count(state => state == EWatchState.Connected);
        return states.Count == 0 ? "No log to watch" : $"Watching {connected} of {states.Count} logs" + string.Concat(
            new[] { (EWatchState.Connecting, "connecting"), (EWatchState.Waiting, "waiting"), (EWatchState.Failed, "failed") }
                .Select(item => (Count: states.Count(state => state == item.Item1), Name: item.Item2)).Where(item => item.Count > 0).Select(item => $", {item.Count} {item.Name}"));
    }
}
