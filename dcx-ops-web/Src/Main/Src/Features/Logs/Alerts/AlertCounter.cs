namespace Main.Features.Logs.Alerts;

public enum EHit
{
    /// <summary>Not enough of them yet.</summary>
    Counted,

    /// <summary>A message is due.</summary>
    Alert,

    /// <summary>Too soon after the last message: it is told in the next one.</summary>
    Held,
}

/// <param name="Count">Lines within the window, this one included; or how many are held.</param>
/// <param name="Since">When the first of them came.</param>
public readonly record struct Hit(EHit Kind, int Count, DateTime Since);

/// <summary>
/// When matching lines of one log become a message: at least <paramref name="count"/> within <paramref name="window"/>. Then it is silent for the
/// time of <paramref name="cooldown"/>, and afterwards tells in one message how many came meanwhile, when they would have been enough for one.
/// That one begins the next silence, so an endless stream of errors is one message in each cooldown.
/// </summary>
public sealed class AlertCounter(int count, TimeSpan window, TimeSpan cooldown)
{
    private readonly Queue<DateTime> _hits = new();
    private DateTime? _silentUntil;
    private int _held;
    private DateTime _heldSince;

    public DateTime? SilentUntil => _silentUntil;

    /// <summary>A line matched. Call <see cref="FindDue"/> first.</summary>
    public Hit Add(DateTime now)
    {
        if (_silentUntil != null)
        {
            _heldSince = _held == 0 ? now : _heldSince;
            return new Hit(EHit.Held, ++_held, _heldSince);
        }

        _hits.Enqueue(now);
        while (_hits.Peek() <= now - window)
        {
            _hits.Dequeue();
        }

        if (_hits.Count < count)
        {
            return new Hit(EHit.Counted, _hits.Count, _hits.Peek());
        }

        var alert = new Hit(EHit.Alert, _hits.Count, _hits.Peek());
        _hits.Clear();
        _silentUntil = now + cooldown;
        return alert;
    }

    /// <summary>The silence is over: what came meanwhile, when it is worth a message.</summary>
    public Hit? FindDue(DateTime now)
    {
        if (_silentUntil == null || now < _silentUntil)
        {
            return null;
        }

        int held = _held;
        _held = 0;
        _silentUntil = held >= count ? now + cooldown : null;
        return held >= count ? new Hit(EHit.Alert, held, _heldSince) : null;
    }
}

/// <summary>What a rule looks for in a line.</summary>
public sealed class LineMatcher(Core.Config.LogAlertConfig rule)
{
    private readonly Core.Config.LogPattern _pattern = new(rule.Pattern, rule.Regex, rule.MatchCase);
    private readonly Core.Config.LogPattern? _ignore = string.IsNullOrEmpty(rule.Ignore) ? null : new Core.Config.LogPattern(rule.Ignore, rule.Regex, rule.MatchCase);

    /// <param name="line">Clean, see <see cref="LogText.Clean"/>.</param>
    /// <param name="isIgnored">It matches, but does not count.</param>
    public (int Index, int Length)? Find(string line, out bool isIgnored)
    {
        (int Index, int Length)? found = _pattern.Find(line);
        isIgnored = found != null && _ignore?.Find(line) != null;
        return found;
    }
}
