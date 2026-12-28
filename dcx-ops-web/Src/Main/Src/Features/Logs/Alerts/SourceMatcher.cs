using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Main.Core.Config;
using Main.Features.Notifications;

namespace Main.Features.Logs.Alerts;

/// <summary>
/// The rules about one log. Every line goes through all of them; what they find becomes messages and entries of the list of matches. Nothing here
/// waits: <see cref="Tick"/> is called about every second and sends what is due.
/// </summary>
public sealed class SourceMatcher(LogPlace place, INotifier notifier, AlertStore store, TimeProvider time)
{
    private const int LinesBefore = 3, LinesAfter = 3;
    private const int MaxLine = 1000, MaxContextLine = 300;

    /// <summary>A message waits so long for the lines that come after.</summary>
    private static readonly TimeSpan AfterTime = TimeSpan.FromSeconds(2);

    /// <summary>In a flood of matches only so many a minute are kept; the message says how many there were.</summary>
    private const int MaxKeptPerMinute = 20;

    /// <summary>A rule whose expression ran out of time so often is not used any more.</summary>
    private const int MaxTimeouts = 3;

    /// <summary>Files that are followed at the same time each have lines before; of more than this many the oldest are forgotten.</summary>
    private const int MaxFiles = 50;

    private readonly object _lock = new();
    private readonly Dictionary<string, Queue<string>> _before = [];
    private List<Watch> _watches = [];

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>One rule about this log.</summary>
    private sealed class Watch(LogAlertConfig rule)
    {
        public LogAlertConfig Rule { get; set; } = rule;
        public LineMatcher Matcher { get; } = new(rule);
        public AlertCounter Counter { get; } = new(rule.Count, TimeSpan.FromMinutes(rule.WithinMinutes), TimeSpan.FromMinutes(rule.CooldownMinutes));
        public List<Message> Waiting { get; } = [];

        /// <summary>The newest of the lines that are only counted, for the message that tells their number.</summary>
        public (string File, string Line, int Index)? LastHeld { get; set; }

        public int Timeouts { get; set; }
        public DateTime KeptSince { get; set; }
        public int Kept { get; set; }
        public bool IsSuspended => Timeouts >= MaxTimeouts;
    }

    /// <summary>A match on its way to a message.</summary>
    private sealed record Message(DateTime Time, string File, string Line, int Index, int Count, DateTime Since, List<string> Before)
    {
        public List<string> After { get; } = [];
    }

    /// <summary>Rules that did not change go on with what they have counted.</summary>
    public void SetRules(IReadOnlyList<LogAlertConfig> rules)
    {
        lock (_lock)
        {
            List<Watch> old = _watches;
            _watches = rules.Select(rule =>
            {
                if (old.FirstOrDefault(watch => watch.Rule.Name == rule.Name && CountsLike(watch.Rule) == CountsLike(rule)) is not { } same)
                {
                    return new Watch(rule);
                }

                same.Rule = rule;
                return same;
            }).ToList();
            foreach (Watch gone in old.Except(_watches))
            {
                gone.Waiting.ForEach(message => Send(gone.Rule, message));
            }
        }
    }

    public IReadOnlyList<string> GetRules()
    {
        lock (_lock)
        {
            return _watches.Select(watch => watch.Rule.Name).ToList();
        }
    }

    /// <summary>Rules that are not used here any more, because their expression is too slow for these lines.</summary>
    public IReadOnlyList<string> GetSuspended()
    {
        lock (_lock)
        {
            return _watches.Where(watch => watch.IsSuspended).Select(watch => watch.Rule.Name).ToList();
        }
    }

    /// <param name="file">Empty for a container.</param>
    public void Add(string file, string raw)
    {
        string line = LogText.Clean(raw);
        lock (_lock)
        {
            DateTime now = Now;
            if (!_before.TryGetValue(file, out Queue<string>? before))
            {
                if (_before.Count >= MaxFiles)
                {
                    _before.Clear();
                }

                _before[file] = before = new Queue<string>();
            }

            foreach (Watch watch in _watches)
            {
                foreach (Message message in watch.Waiting.Where(message => message.File == file && message.After.Count < LinesAfter))
                {
                    message.After.Add(line);
                }

                Look(watch, file, line, before, now);
                SendDue(watch, now);
            }

            before.Enqueue(line);
            if (before.Count > LinesBefore)
            {
                before.Dequeue();
            }
        }
    }

    /// <summary>Sends what waited long enough, and what came during a silence that is over.</summary>
    public void Tick()
    {
        lock (_lock)
        {
            DateTime now = Now;
            foreach (Watch watch in _watches)
            {
                SendDue(watch, now);
                SummarizeWhenDue(watch, now);
            }
        }
    }

    private void Look(Watch watch, string file, string line, Queue<string> before, DateTime now)
    {
        (int Index, int Length)? found;
        try
        {
            if (watch.IsSuspended || (found = watch.Matcher.Find(line, out bool isIgnored)) == null || isIgnored)
            {
                return;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            watch.Timeouts++;
            return;
        }

        SummarizeWhenDue(watch, now);
        LogAlertConfig rule = watch.Rule;
        if (store.FindMute(place.Project.Id, rule.Name, now) != null)
        {
            // Not counted: after the silence the next one is told at once.
            Keep(watch, file, line, found.Value.Index, EMatchOutcome.Muted, now);
            return;
        }

        Hit hit = watch.Counter.Add(now);
        switch (hit.Kind)
        {
            case EHit.Alert:
                watch.Waiting.Add(new Message(now, file, line, found.Value.Index, hit.Count, hit.Since, [..before]));
                break;
            case EHit.Held:
                watch.LastHeld = (file, line, found.Value.Index);
                Keep(watch, file, line, found.Value.Index, EMatchOutcome.Held, now);
                break;
            default:
                Keep(watch, file, line, found.Value.Index, EMatchOutcome.Counted, now);
                break;
        }
    }

    private void SendDue(Watch watch, DateTime now)
    {
        foreach (Message message in watch.Waiting.Where(message => message.After.Count >= LinesAfter || message.Time + AfterTime <= now).ToList())
        {
            watch.Waiting.Remove(message);
            Send(watch.Rule, message);
        }
    }

    private void SummarizeWhenDue(Watch watch, DateTime now)
    {
        if (watch.Counter.FindDue(now) is not { } held)
        {
            return;
        }

        (string file, string line, int index) = watch.LastHeld!.Value;
        LogAlertConfig rule = watch.Rule;
        if (store.FindMute(place.Project.Id, rule.Name, now) != null)
        {
            Keep(watch, file, line, index, EMatchOutcome.Muted, now, held.Count);
            return;
        }

        NotificationEntry? entry = Notify(rule, $"{held.Count} more", [
            $"Matched {Times(held.Count)} more since {Clock(held.Since)}. The last one:",
            Prepare(line, MaxLine, index),
        ], file);
        store.Add(place.Project.Id, rule.Name, NewMatch(file, line, index, OutcomeOf(entry, EMatchOutcome.Summary), now, held.Count));
    }

    private void Send(LogAlertConfig rule, Message message)
    {
        List<string> lines = [..Context(message.Before), $"▶ {Prepare(message.Line, MaxLine, message.Index)}", ..Context(message.After), ""];
        lines.Add(rule.Count == 1 ? $"At {Clock(message.Time)}." : $"Matched {Times(message.Count)} within {rule.WithinMinutes} min, since {Clock(message.Since)}.");
        NotificationEntry? entry = Notify(rule, null, lines, message.File);
        store.Add(place.Project.Id, rule.Name, NewMatch(message.File, message.Line, message.Index, OutcomeOf(entry, EMatchOutcome.Alerted), message.Time, message.Count));

        IEnumerable<string> Context(List<string> around) => around.Select(line => $"  {Prepare(line, MaxContextLine)}");
    }

    private NotificationEntry? Notify(LogAlertConfig rule, string? note, IReadOnlyList<string> lines, string file) => notifier.Notify(rule.Notify, new NotificationEvent(
        rule.Severity == ELogAlertSeverity.Info ? ENotificationSeverity.Info : ENotificationSeverity.Problem,
        $"{rule.Name}: {place.Service.Name} of {place.Project.Name} ({place.Environment.Name}){(note == null ? "" : $", {note}")}")
    {
        Lines = lines,
        Project = place.Project.Id,
        Environment = place.Environment.Name,
        Item = $"{place.Service.Name} / {place.Source.Name}{(file.Length == 0 ? "" : $" / {file.Split('/', '\\')[^1]}")}",
        DedupKey = $"log/{place.Key}/{rule.Name}#{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(CountsLike(rule))))[..6]}", // a changed rule is another one
        // The silence is kept here. This is for a restart of the app within it, which forgets that; and a little less, or the next message would be a repetition.
        RepeatAfter = TimeSpan.FromMinutes(rule.CooldownMinutes) - TimeSpan.FromSeconds(10),
        Page = $"/projects/{place.Project.Id}/logs/alerts?matches={Uri.EscapeDataString(rule.Name)}",
    });

    private EMatchOutcome OutcomeOf(NotificationEntry? entry, EMatchOutcome sent) => entry == null || (entry.Muted == null && entry.Deliveries.Count == 0) ? EMatchOutcome.NotSent
        : entry.Muted != null ? EMatchOutcome.Muted : entry.Repeats > 0 ? EMatchOutcome.Held : sent;

    /// <summary>Into the list of matches, unless there are too many of them.</summary>
    private void Keep(Watch watch, string file, string line, int index, EMatchOutcome outcome, DateTime now, int count = 1)
    {
        if (now - watch.KeptSince >= TimeSpan.FromMinutes(1))
        {
            (watch.KeptSince, watch.Kept) = (now, 0);
        }

        if (watch.Kept++ < MaxKeptPerMinute)
        {
            store.Add(place.Project.Id, watch.Rule.Name, NewMatch(file, line, index, outcome, now, count));
        }
    }

    private AlertMatch NewMatch(string file, string line, int index, EMatchOutcome outcome, DateTime at, int count) => new(
        at, place.Service.Name, place.Environment.Name, place.Source.Name, file.Length == 0 ? null : file, Prepare(line, MaxLine, index), outcome, count);

    private string Clock(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), time.LocalTimeZone).ToString("HH:mm:ss");
    private static string Times(int count) => count == 1 ? "once" : $"{count} times";

    /// <summary>Everything that decides when there is a message.</summary>
    private static string CountsLike(LogAlertConfig rule) => string.Join('\n', rule.Pattern, rule.Regex, rule.MatchCase, rule.Ignore, rule.Count, rule.WithinMinutes, rule.CooldownMinutes);

    // Masked before it is cut: half a password would not be recognised.
    private string Prepare(string line, int max, int index = 0) => LogText.Cut(notifier.Mask(line), max, index);
}
