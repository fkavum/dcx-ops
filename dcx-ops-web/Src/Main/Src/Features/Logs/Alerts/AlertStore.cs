using Main.Core.Common;

namespace Main.Features.Logs.Alerts;

public enum EMatchOutcome
{
    /// <summary>A message was sent, or is on its way.</summary>
    Alerted,

    /// <summary>The message at the end of a silence, about all that came meanwhile.</summary>
    Summary,

    /// <summary>Not enough lines yet.</summary>
    Counted,

    /// <summary>In the silence after a message.</summary>
    Held,

    /// <summary>The rule, its project or everything is muted.</summary>
    Muted,

    /// <summary>Nothing was sent, because the rule sends nothing or there is no channel.</summary>
    NotSent,
}

/// <summary>A line that matched, for the list of a rule. Secrets are taken out.</summary>
/// <param name="File">Null for a container.</param>
/// <param name="Count">How many lines it stands for.</param>
public sealed record AlertMatch(DateTime Time, string Service, string Environment, string Source, string? File, string Line, EMatchOutcome Outcome, int Count);

/// <summary>What is remembered about the rules, in the data folder: matches, mutes, how far files were read.</summary>
public sealed class AlertStore : IDisposable
{
    /// <summary>For each rule. Those that led to a message stay longer than the others.</summary>
    internal const int MaxMatches = 200, MaxQuiet = 150;

    private static readonly TimeSpan WriteAfter = TimeSpan.FromSeconds(2);

    private readonly object _lock = new();
    private readonly object _writeLock = new();
    private readonly ILogger<AlertStore> _logger;
    private readonly string _matchesFile;
    private readonly string _stateFile;
    private readonly Dictionary<string, List<AlertMatch>> _matches;
    private State _state;
    private bool _willWrite;
    private bool _closed;

    public AlertStore(AppPaths paths, ILogger<AlertStore> logger)
    {
        _logger = logger;
        _matchesFile = Path.Combine(paths.DataDir, "log-alerts", "matches.json");
        _stateFile = Path.Combine(paths.DataDir, "log-alerts", "state.json");
        _matches = DataFile.Read<Dictionary<string, List<AlertMatch>>>(_matchesFile) ?? [];
        _state = DataFile.Read<State>(_stateFile) ?? new State();
    }

    /// <param name="Until">Null: until it is ended by hand.</param>
    public sealed record RuleMute(DateTime? Until);

    public sealed record SourcePositions(DateTime Time, IReadOnlyList<FilePosition> Files);

    private sealed record State
    {
        public bool Paused { get; init; }
        public Dictionary<string, RuleMute> Mutes { get; init; } = [];
        public Dictionary<string, SourcePositions> Positions { get; init; } = [];
    }

    public static string KeyOf(string project, string rule) => $"{project}/{rule}";

    public bool Paused
    {
        get
        {
            lock (_lock)
            {
                return _state.Paused;
            }
        }
        set => Change(state => state with { Paused = value });
    }

    public RuleMute? FindMute(string project, string rule, DateTime now)
    {
        lock (_lock)
        {
            return _state.Mutes.GetValueOrDefault(KeyOf(project, rule)) is { } mute && !(mute.Until <= now) ? mute : null;
        }
    }

    public void SetMute(string project, string rule, RuleMute? mute) => Change(state =>
    {
        var mutes = new Dictionary<string, RuleMute>(state.Mutes);
        mutes.Remove(KeyOf(project, rule));
        if (mute != null)
        {
            mutes[KeyOf(project, rule)] = mute;
        }

        return state with { Mutes = mutes };
    });

    public SourcePositions? FindPositions(string source)
    {
        lock (_lock)
        {
            return _state.Positions.GetValueOrDefault(source);
        }
    }

    public void SetPositions(Dictionary<string, SourcePositions> positions) => Change(state => state with { Positions = positions });

    /// <summary>The newest first.</summary>
    public IReadOnlyList<AlertMatch> GetMatches(string project, string rule)
    {
        lock (_lock)
        {
            return _matches.GetValueOrDefault(KeyOf(project, rule))?.AsEnumerable().Reverse().ToList() ?? [];
        }
    }

    public AlertMatch? FindLast(string project, string rule, Func<AlertMatch, bool> isMeant)
    {
        lock (_lock)
        {
            return _matches.GetValueOrDefault(KeyOf(project, rule))?.LastOrDefault(isMeant);
        }
    }

    public void Add(string project, string rule, AlertMatch match)
    {
        lock (_lock)
        {
            string key = KeyOf(project, rule);
            if (!_matches.TryGetValue(key, out List<AlertMatch>? list))
            {
                _matches[key] = list = [];
            }

            // A message waits a moment for the lines that follow, so others may be in the list already.
            int index = list.Count;
            while (index > 0 && list[index - 1].Time > match.Time)
            {
                index--;
            }

            list.Insert(index, match);
            if (!IsMessage(match) && list.Count(item => !IsMessage(item)) > MaxQuiet)
            {
                list.RemoveAt(list.FindIndex(item => !IsMessage(item)));
            }

            if (list.Count > MaxMatches)
            {
                list.RemoveAt(0);
            }

            WriteSoon();
        }

        static bool IsMessage(AlertMatch item) => item.Outcome is EMatchOutcome.Alerted or EMatchOutcome.Summary;
    }

    /// <summary>A rule has another name now; null: it is gone.</summary>
    public void Rename(string project, string before, string? after)
    {
        lock (_lock)
        {
            if (_matches.Remove(KeyOf(project, before), out List<AlertMatch>? list) && after != null)
            {
                _matches[KeyOf(project, after)] = list;
            }

            WriteSoon();
        }

        RuleMute? mute;
        lock (_lock)
        {
            mute = _state.Mutes.GetValueOrDefault(KeyOf(project, before));
        }

        if (mute != null)
        {
            SetMute(project, before, null);
            if (after != null)
            {
                SetMute(project, after, mute);
            }
        }
    }

    /// <summary>Rules that are not there any more, e.g. of a project that was removed, and whose last match is long ago.</summary>
    public void Forget(IReadOnlySet<string> rules, DateTime before)
    {
        lock (_lock)
        {
            List<string> old = _matches.Where(item => !rules.Contains(item.Key) && !(item.Value.LastOrDefault()?.Time >= before)).Select(item => item.Key).ToList();
            old.ForEach(rule => _matches.Remove(rule));
            if (old.Count > 0)
            {
                WriteSoon();
            }

            if (_state.Mutes.Any(IsOver))
            {
                Change(state => state with { Mutes = state.Mutes.Where(item => !IsOver(item)).ToDictionary() });
            }
        }

        bool IsOver(KeyValuePair<string, RuleMute> mute) => mute.Value.Until < before;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }
        }

        WriteMatches();
        _closed = true;
    }

    private void Change(Func<State, State> change)
    {
        lock (_lock)
        {
            _state = change(_state);
            Write(_stateFile, _state);
        }
    }

    private void WriteSoon()
    {
        if (!_willWrite)
        {
            _willWrite = true;
            _ = Task.Delay(WriteAfter).ContinueWith(_ => WriteMatches(), TaskScheduler.Default);
        }
    }

    private void WriteMatches()
    {
        lock (_writeLock)
        {
            if (_closed)
            {
                return;
            }

            Dictionary<string, List<AlertMatch>> copy;
            lock (_lock)
            {
                _willWrite = false;
                copy = _matches.ToDictionary(item => item.Key, item => item.Value.ToList());
            }

            Write(_matchesFile, copy);
        }
    }

    private void Write(string file, object value)
    {
        try
        {
            DataFile.Write(file, value);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("What the log alerts remember cannot be written: {Message}", e.Message);
        }
    }
}
