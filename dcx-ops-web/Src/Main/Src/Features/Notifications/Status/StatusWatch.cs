using System.Security.Cryptography;
using System.Text;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Scheduling;
using Main.Features.Status;

namespace Main.Features.Notifications.Status;

/// <summary>
/// Turns what the status checks find into messages, for items with "notify". It keeps its own count of failures, because not every failed check
/// says something about the item: this PC may have no network, or may have just come back from sleep. The rules are described in
/// dcx-ops-manager/docs/notifications.md.
/// </summary>
public sealed class StatusWatch : IHostedService
{
    /// <summary>The cause of what runs in a container on this PC.</summary>
    internal const string DockerCause = "docker";

    /// <summary>Two failures closer together are one: an open page and ↻ check much more often than the rounds.</summary>
    internal static readonly TimeSpan BetweenFailures = TimeSpan.FromSeconds(45);

    /// <summary>The app was not running for longer than this: what failed before says nothing about now.</summary>
    private static readonly TimeSpan ShortPause = TimeSpan.FromMinutes(15);

    /// <summary>The network needs a moment after waking up.</summary>
    private static readonly TimeSpan WakeTime = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan Forget = TimeSpan.FromDays(30);

    private readonly IStatusMonitor _monitor;
    private readonly IConfigStore _configStore;
    private readonly INotifier _notifier;
    private readonly NotificationMutes _mutes;
    private readonly IBackgroundScheduler _scheduler;
    private readonly IConnectivity _connectivity;
    private readonly TimeProvider _time;
    private readonly ILogger<StatusWatch> _logger;
    private readonly string _file;
    private readonly DateTime _startedAt;
    private readonly IDisposable _subscription;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();

    /// <summary>By item id. Changed only by the evaluation that runs; the lock is for those that read meanwhile.</summary>
    private readonly Dictionary<string, Watch> _watches;
    private DateTime? _offlineSince;

    /// <summary>How everything is, during an evaluation.</summary>
    private Dictionary<string, StatusCondition> _states = [];
    private Task _last = Task.CompletedTask;

    public StatusWatch(
        IStatusMonitor monitor, IConfigStore configStore, INotifier notifier, NotificationMutes mutes, IBackgroundScheduler scheduler, IConnectivity connectivity, AppPaths paths,
        TimeProvider time, ILogger<StatusWatch> logger)
    {
        (_monitor, _configStore, _notifier, _mutes, _scheduler, _connectivity, _time, _logger) = (monitor, configStore, notifier, mutes, scheduler, connectivity, time, logger);
        _file = Path.Combine(paths.DataDir, "notifications", "status.json");
        _startedAt = Now;
        _watches = DataFile.Read<Dictionary<string, Watch>>(_file) ?? [];
        // Here and not in StartAsync, or the first round could be over before.
        _subscription = monitor.OnSettled(Enqueue);
    }

    /// <summary>What is remembered about an item, also across restarts.</summary>
    internal sealed class Watch
    {
        /// <summary>What was checked. Another target under the same name begins anew.</summary>
        public string Target { get; set; } = "";
        public DateTime LastCheck { get; set; }

        /// <summary>To notice that "notify" is switched on.</summary>
        public bool IsOn { get; set; }

        /// <summary>It has not worked since it is known, so there is nothing to tell. Ends when it works, or when "notify" is switched on.</summary>
        public bool NeverWorked { get; set; }

        public Outage? Outage { get; set; }

        /// <summary>By the end of the certificate.</summary>
        public Dictionary<DateTime, CertificateTold> CertificatesTold { get; set; } = [];
    }

    /// <param name="Limit">The smallest number of days that was told.</param>
    /// <param name="WasSent">Not only shown as muted.</param>
    internal sealed record CertificateTold(int Limit, bool WasSent);

    internal sealed class Outage
    {
        public DateTime Since { get; set; }
        public DateTime LastFailure { get; set; }

        /// <summary>The last failure that was counted.</summary>
        public DateTime? LastCounted { get; set; }
        public int Failures { get; set; }

        /// <summary>The item itself, or what it depends on and which is down: "host/box", "docker".</summary>
        public string Cause { get; set; } = "";
        public int FailuresOfCause { get; set; }

        /// <summary>When the last message about it was sent, or shown as muted. Null: none yet.</summary>
        public DateTime? ToldAt { get; set; }

        /// <summary>That message went out, and was not only shown as muted.</summary>
        public bool WasSent { get; set; }

        /// <summary>The cause it was told with.</summary>
        public string? ToldCause { get; set; }
        public int Reminders { get; set; }

        public void CountAgain() => (Failures, FailuresOfCause, LastCounted) = (0, 0, null);
    }

    /// <summary>An item of the round that is looked at.</summary>
    private sealed record Seen(StatusCondition Condition, NotifyPlace Place, Watch Watch)
    {
        public StatusItem Item => Condition.Item;
        public string Id => Item.Id;
        public Outage Outage => Watch.Outage!;
        public bool DependsOnOther => Outage.Cause != Id;
    }

    private enum EFinding
    {
        Works,
        Fails,

        /// <summary>Says neither.</summary>
        Nothing,

        /// <summary>Not set up: nothing is watched.</summary>
        NotSetUp,
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    // ---- for the pages

    public StatusNotifyState Get()
    {
        IReadOnlyDictionary<string, NotifyPlace> places = StatusNotifySettings.Read(_configStore.Config);
        lock (_lock)
        {
            return new StatusNotifyState(_offlineSince, places.Values.Select(place =>
            {
                Watch? watch = _watches.GetValueOrDefault(place.Id);
                return new StatusNotifyItem(place.Id, place.Notify, place.CertificateNotify, place.HasCertificate, place.IsProduction)
                {
                    DownSince = watch?.Outage is { ToldAt: not null } outage ? outage.Since : null,
                    NeverWorked = watch is { NeverWorked: true },
                };
            }).ToList());
        }
    }

    // ---- running

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription.Dispose();
        await _stop.CancelAsync();
        await Task.WhenAny(WaitAsync(), Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None));
    }

    /// <summary>For tests: until everything that was found is worked through.</summary>
    internal Task WaitAsync()
    {
        lock (_lock)
        {
            return _last;
        }
    }

    /// <summary>The caller is a check, so it does not wait. One after the other.</summary>
    private void Enqueue(IReadOnlyList<StatusCondition> round)
    {
        if (_scheduler.IsOff)
        {
            return; // an instance that must do nothing by itself
        }

        lock (_lock)
        {
            _last = _last.ContinueWith(_ => RunAsync(round), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    private async Task RunAsync(IReadOnlyList<StatusCondition> round)
    {
        try
        {
            if (_configStore.Current.Status == EConfigStatus.Ok)
            {
                await EvaluateAsync(round);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            _logger.LogError(e, "The status checks could not be turned into messages");
        }
    }

    private async Task EvaluateAsync(IReadOnlyList<StatusCondition> round)
    {
        AppConfig config = _configStore.Config;
        IReadOnlyDictionary<string, NotifyPlace> places = StatusNotifySettings.Read(config);
        // In the order of the config, not in the one in which the checks ended: the same outage always reads the same.
        Dictionary<string, StatusCondition> found = round.ToDictionary(condition => condition.Item.Id);
        List<StatusCondition> known = places.Keys.Select(id => found.GetValueOrDefault(id)).OfType<StatusCondition>().ToList();
        bool isOffline = await IsOfflineAsync(known, places);
        DateTime? woke = _scheduler.WokeAt;
        _states = _monitor.GetStates().ToDictionary(state => state.Item.Id);
        lock (_lock)
        {
            StatusRulesConfig rules = config.Notifications?.Status is { } own && own.FindProblem() == null ? own : new StatusRulesConfig();
            var now = Now;
            var messages = new StatusMessages(config, now, _time.LocalTimeZone);
            List<Seen> failing = [];
            List<(Seen Seen, Outage Outage)> back = [];
            List<Seen> certificates = [];
            foreach (StatusCondition condition in known)
            {
                Look(condition, places[condition.Item.Id], isOffline, woke, failing, back, certificates);
            }

            // After all were looked at: whether the host behind an item is down is only known now.
            foreach (Seen seen in failing)
            {
                FindCause(seen);
            }

            // First what is back, so that a phone shows the messages in the order in which it happened.
            TellBack(back, messages, now);
            TellDown(failing, rules, messages, now);
            Remind(failing, rules, messages, now);
            TellCertificates(certificates, rules, messages);
            foreach (string id in _watches.Where(item => item.Value.LastCheck < now - Forget).Select(item => item.Key).ToList())
            {
                _watches.Remove(id);
            }

            Save();
        }
    }

    /// <summary>Something elsewhere fails, and nothing else can be reached either. Without a remote item in this round nothing new is known.</summary>
    private async Task<bool> IsOfflineAsync(List<StatusCondition> round, IReadOnlyDictionary<string, NotifyPlace> places)
    {
        List<StatusCondition> remote = round.Where(condition => places[condition.Item.Id].IsRemote && Classify(condition) is EFinding.Works or EFinding.Fails).ToList();
        if (remote.Count == 0)
        {
            return _offlineSince != null;
        }

        bool isOffline = places.Values.Any(place => place.IsOn || place.CertificateNotify is { Enabled: true }) && remote.Any(condition => condition.State == EStatusState.Offline) && !await _connectivity.IsOnlineAsync(_stop.Token);
        _stop.Token.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (isOffline != (_offlineSince != null))
            {
                _logger.LogInformation("This PC {State}", isOffline ? "has no network: what fails elsewhere is not counted" : "has a network again");
            }

            _offlineSince = isOffline ? _offlineSince ?? remote.Min(condition => condition.CheckedAt) : null;
        }

        return isOffline;
    }

    /// <summary>What one check says about one item, and what is remembered of it.</summary>
    private void Look(StatusCondition condition, NotifyPlace place, bool isOffline, DateTime? woke, List<Seen> failing, List<(Seen, Outage)> back, List<Seen> certificates)
    {
        EFinding finding = Classify(condition);
        string id = condition.Item.Id;
        if (finding == EFinding.NotSetUp)
        {
            _watches.Remove(id);
            return;
        }

        Watch? watch = _watches.GetValueOrDefault(id);
        watch = watch?.Target == condition.Item.Target ? watch : null;
        // Failures in the first moments after sleep, or without a network, say nothing about the item.
        bool isDoubtful = finding == EFinding.Fails && ((isOffline && place.IsRemote) || condition.CheckedAt < woke + WakeTime);
        if (finding == EFinding.Nothing || isDoubtful)
        {
            if (isDoubtful && watch?.Outage is { } open)
            {
                open.CountAgain();
                watch.Outage = open.ToldAt == null ? null : open;
            }

            return;
        }

        bool isNew = watch == null;
        if (watch == null)
        {
            _watches[id] = watch = new Watch { Target = condition.Item.Target, NeverWorked = finding == EFinding.Fails };
        }
        else if (watch.LastCheck < woke || (watch.LastCheck < _startedAt && condition.CheckedAt - watch.LastCheck > ShortPause))
        {
            // Nobody looked for a while: what failed before does not make this failure the second one.
            watch.Outage?.CountAgain();
            watch.Outage = watch.Outage?.ToldAt == null ? null : watch.Outage;
        }

        if (place.IsOn && !watch.IsOn && !isNew)
        {
            watch.NeverWorked = false; // somebody wants to hear about it now
        }

        if (!place.IsOn && watch.Outage != null)
        {
            (watch.Outage.ToldAt, watch.Outage.ToldCause, watch.Outage.WasSent) = (null, null, false);
        }

        watch.IsOn = place.IsOn;
        watch.LastCheck = condition.CheckedAt;
        var seen = new Seen(condition, place, watch);
        if (!isNew && condition is { CertificateDays: >= 0, CertificateEnds: not null })
        {
            certificates.Add(seen);
        }

        if (finding == EFinding.Works)
        {
            if (watch.Outage is { } over)
            {
                back.Add((seen, over));
            }

            watch.Outage = null;
            watch.NeverWorked = false;
            return;
        }

        Outage outage = watch.Outage ??= new Outage { Since = condition.CheckedAt, Cause = id };
        outage.LastFailure = condition.CheckedAt;
        if (outage.LastCounted == null || condition.CheckedAt - outage.LastCounted >= BetweenFailures)
        {
            outage.LastCounted = condition.CheckedAt;
            outage.Failures++;
            outage.FailuresOfCause++;
        }

        failing.Add(seen);
    }

    private static EFinding Classify(StatusCondition condition) => condition switch
    {
        { State: EStatusState.NotConfigured or EStatusState.Unknown } => EFinding.NotSetUp,
        { State: EStatusState.Online } or { IsWarning: true } => EFinding.Works,
        { IsStarting: true } => EFinding.Nothing,
        // Its login is not set up yet, but the host itself is there; about a database behind it nothing is known then.
        { Problem: EProblem.SshNotSetUp or EProblem.HostNotTrusted or EProblem.HostConfig or EProblem.TargetConfig or EProblem.Program } =>
            condition.Item.Group == EStatusGroup.Host ? EFinding.Works : EFinding.NotSetUp,
        _ => EFinding.Fails,
    };

    /// <summary>The first layer that fails: a host takes with it what runs there, and Docker its containers.</summary>
    private void FindCause(Seen seen)
    {
        string cause = seen.Item.Group switch
        {
            EStatusGroup.Database when seen.Item.Host != null && seen.Condition.Problem is >= EProblem.HostConfig and <= EProblem.SshFailed => StatusItem.HostId(seen.Item.Host),
            EStatusGroup.Database or EStatusGroup.Service when seen.Item.Host == null && seen.Condition.Problem == EProblem.Docker => DockerCause,
            EStatusGroup.Endpoint when seen.Place.Host != null && _states.GetValueOrDefault(StatusItem.HostId(seen.Place.Host)) is { State: EStatusState.Offline } => StatusItem.HostId(seen.Place.Host),
            _ => seen.Id,
        };
        if (cause != seen.Outage.Cause)
        {
            seen.Outage.Cause = cause;
            seen.Outage.FailuresOfCause = 1;
        }
    }

    // ---- messages

    private void TellDown(List<Seen> failing, StatusRulesConfig rules, StatusMessages messages, DateTime now)
    {
        List<Seen> candidates = failing.Where(seen => seen.Place.IsOn && !seen.Watch.NeverWorked).ToList();
        foreach (Seen seen in candidates.Where(seen => seen.DependsOnOther && seen.Outage.ToldAt == null).ToList())
        {
            // The message about its host is out already.
            Outage? told = _watches.Values.Select(watch => watch.Outage).FirstOrDefault(outage => outage is { ToldAt: not null, WasSent: true } && outage.ToldCause == seen.Outage.Cause);
            if (told != null && MuteOf(seen) == "" && seen.Outage.Failures >= rules.Failures)
            {
                (seen.Outage.ToldAt, seen.Outage.WasSent, seen.Outage.ToldCause, seen.Outage.Reminders) = (told.ToldAt, true, told.ToldCause, told.Reminders);
            }
        }

        List<Seen> due = candidates.Where(IsDue).ToList();
        foreach (IGrouping<string, Seen> group in due.GroupBy(GroupOf).ToList())
        {
            Seen first = group.First();
            // What fails for the same reason but not as often yet belongs into the same message.
            List<Seen> items = IsCause(first.Outage.Cause)
                ? [..group, ..candidates.Where(seen => seen.Outage.ToldAt == null && !group.Contains(seen) && GroupOf(seen) == group.Key)]
                : [..group];
            Send(items, "down", messages, now);
            items.ForEach(seen => seen.Outage.Reminders = 0);
        }

        bool IsDue(Seen seen)
        {
            Outage outage = seen.Outage;
            return outage.Failures >= rules.Failures
                && (outage.ToldAt == null
                    // It was muted then and is not any more, or there was no channel.
                    || (!outage.WasSent && CanSend(seen, seen.Place.Notify))
                    // The host is back, but this is not.
                    || (outage.ToldCause != outage.Cause && !seen.DependsOnOther && outage.FailuresOfCause >= rules.Failures));
        }
    }

    private void Remind(List<Seen> failing, StatusRulesConfig rules, StatusMessages messages, DateTime now)
    {
        if (rules.ReminderHours == 0)
        {
            return;
        }

        // Rounds are not exactly on time.
        DateTime before = now - TimeSpan.FromHours(rules.ReminderHours) + TimeSpan.FromSeconds(30);
        List<Seen> told = failing.Where(seen => seen.Place.IsOn && seen.Outage.ToldAt != null && seen.Outage.Failures >= rules.Failures).ToList();
        foreach (IGrouping<string, Seen> group in told.GroupBy(GroupOf).Where(group => group.Any(seen => seen.Outage.ToldAt <= before)).ToList())
        {
            List<Seen> items = [..group];
            int number = items.Max(seen => seen.Outage.Reminders) + 1;
            Send(items, $"reminder{number}", messages, now);
            items.ForEach(seen => seen.Outage.Reminders = number);
        }
    }

    private void Send(List<Seen> items, string kind, StatusMessages messages, DateTime now)
    {
        string? cause = IsCause(items[0].Outage.Cause) ? items[0].Outage.Cause : null;
        items = items.OrderBy(seen => seen.Id == cause ? 0 : 1).ToList();
        Seen? self = items.Find(seen => seen.Id == cause);
        StatusCondition? ofCause = cause == null ? null : self?.Condition ?? _states.GetValueOrDefault(cause);
        bool causeFails = ofCause is { State: EStatusState.Offline or EStatusState.Degraded };
        // Without an answer about the host itself the items say what is wrong with it, with its name in front.
        string? reason = causeFails ? ofCause!.Reason : cause == null ? null : WithoutHost(items[0].Condition.Reason, cause);
        bool isBroken = causeFails ? ofCause!.State == EStatusState.Offline : items[0].Condition.State == EStatusState.Offline;
        (string title, IReadOnlyList<string> lines) = messages.Down(
            items.Select(LineOf).ToList(), cause, isBroken, reason, isReminder: kind != "down");
        NotificationEntry entry = Notify(items, ENotificationSeverity.Problem, title, lines, KeyOf(kind, items, items.Min(seen => seen.Outage.Since)));
        foreach (Seen seen in items)
        {
            seen.Outage.ToldAt = now;
            seen.Outage.WasSent = entry.Deliveries.Count > 0;
            seen.Outage.ToldCause = seen.Outage.Cause;
        }
    }

    private void TellBack(List<(Seen Seen, Outage Outage)> back, StatusMessages messages, DateTime now)
    {
        // Nobody needs to hear that something is back who was never told that it was gone.
        List<(Seen Seen, Outage Outage)> told = back.Where(item => item.Seen.Place.IsOn && item.Outage.ToldAt != null && (item.Outage.WasSent || IsMuted(item.Seen))).ToList();
        foreach (var group in told.GroupBy(item => GroupOf(item.Seen, item.Outage.ToldCause ?? item.Seen.Id)).ToList())
        {
            string? cause = IsCause(group.First().Outage.ToldCause) ? group.First().Outage.ToldCause : null;
            List<StatusItem> stillDown = cause == null ? [] : _states.Values
                .Where(state => state.State is EStatusState.Offline or EStatusState.Degraded && _watches.GetValueOrDefault(state.Item.Id)?.Outage is { ToldAt: not null } outage && outage.ToldCause == cause)
                .Select(state => state.Item).ToList();
            List<StatusMessages.Line> lines = group.OrderBy(item => item.Seen.Id == cause ? 0 : 1)
                .Select(item => new StatusMessages.Line(item.Seen.Item, item.Seen.Condition.State, item.Seen.Condition.Reason, item.Outage.Since, item.Outage.Failures)).ToList();
            bool causeIsBack = cause != null && _states.GetValueOrDefault(cause) is not { State: EStatusState.Offline };
            (string title, IReadOnlyList<string> text) = messages.Recovered(lines, causeIsBack ? cause : null, group.Max(item => item.Outage.LastFailure), stillDown);
            List<Seen> items = group.Select(item => item.Seen).ToList();
            Notify(items, ENotificationSeverity.Recovered, title, text, KeyOf("back", items, group.Min(item => item.Outage.Since)));
        }
    }

    private void TellCertificates(List<Seen> endpoints, StatusRulesConfig rules, StatusMessages messages)
    {
        List<(Seen Seen, DateTime Ends, int Days, int Limit)> due = [];
        foreach (Seen seen in endpoints)
        {
            Dictionary<DateTime, CertificateTold> told = seen.Watch.CertificatesTold;
            foreach (DateTime over in told.Keys.Where(ends => ends < Now).ToList())
            {
                told.Remove(over);
            }

            (DateTime ends, int days) = (seen.Condition.CertificateEnds!.Value, seen.Condition.CertificateDays!.Value);
            NotifyConfig? setting = seen.Place.CertificateNotify ?? seen.Place.Notify;
            List<int> limits = rules.CertificateDays.Where(limit => days <= limit).ToList();
            // By its end, so a new certificate begins anew, and two that take turns are told once each.
            if (setting is { Enabled: true } && limits.Count > 0 && (told.GetValueOrDefault(ends) is not { } last || last.Limit > limits.Min() || (!last.WasSent && CanSend(seen, setting))))
            {
                due.Add((seen, ends, days, limits.Min()));
            }
        }

        foreach (var group in due.GroupBy(item => $"{item.Seen.Item.Projects.FirstOrDefault()}|{MuteOf(item.Seen)}|{ChannelsOf(item.Seen.Place.CertificateNotify ?? item.Seen.Place.Notify)}").ToList())
        {
            List<Seen> items = group.Select(item => item.Seen).ToList();
            (string title, IReadOnlyList<string> lines) = messages.Certificate(group.Select(item => (item.Seen.Item, item.Ends, item.Days)).ToList());
            NotificationEntry entry = Notify(items, ENotificationSeverity.Problem, title, lines, KeyOf($"certificate{group.Min(item => item.Limit)}", items, group.Min(item => item.Ends)),
                items[0].Place.CertificateNotify ?? items[0].Place.Notify);
            foreach (var item in group)
            {
                item.Seen.Watch.CertificatesTold[item.Ends] = new CertificateTold(item.Limit, entry.Deliveries.Count > 0);
            }
        }
    }

    private NotificationEntry Notify(List<Seen> items, ENotificationSeverity severity, string title, IReadOnlyList<string> lines, string key, NotifyConfig? setting = null)
    {
        Seen first = items[0];
        string mute = MuteOf(first);
        // One project that all of them belong to; of a group that is silent because of its project, that one.
        string? project = mute.StartsWith("project:", StringComparison.Ordinal) ? mute["project:".Length..]
            : first.Item.Projects.Count == 1 && items.All(seen => seen.Item.Projects.Count == 1 && seen.Item.Projects[0] == first.Item.Projects[0]) ? first.Item.Projects[0] : null;
        return _notifier.Notify(new NotificationEvent(severity, title)
        {
            Lines = lines,
            Project = project,
            Environment = items.All(seen => seen.Item.RunsIn == first.Item.RunsIn) ? first.Item.RunsIn : null,
            Item = items.Count == 1 ? first.Item.Title : null,
            StatusItems = items.Select(seen => seen.Id).ToList(),
            Channels = (setting ?? first.Place.Notify)?.Channels,
            DedupKey = key,
            RepeatAfter = TimeSpan.FromDays(400), // the key says which outage it is, so it never comes twice
            Page = project == null ? "/general/status" : $"/projects/{project}/status",
        });
    }

    // ---- what belongs into one message

    /// <summary>A host or Docker: its own group. Everything else goes with what fails in the same project at the same time.</summary>
    private static bool IsCause(string? cause) => cause == DockerCause || cause?.StartsWith("host/", StringComparison.Ordinal) == true;

    private string GroupOf(Seen seen) => GroupOf(seen, seen.Outage.Cause);

    private string GroupOf(Seen seen, string cause) => string.Join('|',
        IsCause(cause) ? cause : seen.Item.Projects.Count == 1 ? $"project/{seen.Item.Projects[0]}" : seen.Id, MuteOf(seen), ChannelsOf(seen.Place.Notify));

    private static string ChannelsOf(NotifyConfig? setting) => string.Join(',', (setting?.Channels ?? []).Order());

    /// <summary>Which mute silences this one: "item", "project:shop" or none. One that several projects use is silent when all of them are.</summary>
    private string MuteOf(Seen seen)
    {
        MuteState mutes = _mutes.Get();
        return mutes.Items.ContainsKey(seen.Id) ? "item" : seen.Item.Projects.Count > 0 && seen.Item.Projects.All(mutes.Projects.ContainsKey) ? $"project:{seen.Item.Projects[0]}" : "";
    }

    private bool IsMuted(Seen seen) => _mutes.Get().All != null || MuteOf(seen) != "";

    private bool CanSend(Seen seen, NotifyConfig? setting) => !IsMuted(seen) && _configStore.Config.Notifications?.Channels
        .Any(channel => channel.Enabled && (setting?.Channels is not { Count: > 0 } names || names.Contains(channel.Name))) == true;

    private static StatusMessages.Line LineOf(Seen seen) => new(seen.Item, seen.Condition.State, seen.Condition.Reason, seen.Outage.Since, seen.Outage.Failures);

    private static string WithoutHost(string reason, string cause)
    {
        string name = $"Host \"{cause[(cause.IndexOf('/') + 1)..]}\": ";
        return reason.StartsWith(name, StringComparison.Ordinal) ? reason[name.Length..] : reason;
    }

    /// <summary>The same for the same outage, also when the app ended before it could remember that it was told.</summary>
    private static string KeyOf(string kind, List<Seen> items, DateTime since)
    {
        List<string> ids = items.Select(seen => seen.Id).Order(StringComparer.Ordinal).ToList();
        string more = ids.Count == 1 ? "" : $"+{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', ids))))[..8]}";
        return $"status/{kind}/{since:yyyyMMddTHHmmss}/{ids[0]}{more}";
    }

    private void Save()
    {
        try
        {
            DataFile.Write(_file, _watches);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("What was told about the status cannot be written: {Message}", e.Message);
        }
    }
}
