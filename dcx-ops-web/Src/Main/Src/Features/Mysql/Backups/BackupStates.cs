using Main.Core.Common;

namespace Main.Features.Mysql.Backups;

/// <summary>What is remembered about the backups of a target across restarts.</summary>
public sealed class BackupState
{
    /// <summary>Of the last look, to notice a change.</summary>
    public string Schedule { get; set; } = "";
    public bool WasOn { get; set; }

    /// <summary>Since when there should be backups in this rhythm: nothing is overdue because of the time before.</summary>
    public DateTime Since { get; set; }

    public BackupRun? Last { get; set; }
    public BackupRun? LastGood { get; set; }

    /// <summary>Runs in a row that were skipped.</summary>
    public int Skips { get; set; }

    // Whether the user was told, so that it is said once, and once more when it works again.
    public bool ToldFailure { get; set; }
    public bool ToldSkips { get; set; }
    public bool ToldOverdue { get; set; }

    public bool HasTold => ToldFailure || ToldSkips || ToldOverdue;
    public void ForgetTold() => (Skips, ToldFailure, ToldSkips, ToldOverdue) = (0, false, false, false);
}

/// <summary>One file in the data folder, by the name of the target.</summary>
public sealed class BackupStates(AppPaths paths, ILogger<BackupStates> logger)
{
    /// <summary>What is remembered about a target without a schedule goes after this time.</summary>
    private static readonly TimeSpan Forget = TimeSpan.FromDays(90);

    private readonly string _file = Path.Combine(paths.DataDir, "backups", "state.json");
    private readonly object _lock = new();
    private Dictionary<string, BackupState>? _states;

    /// <summary>Reads or changes one. Quick things only.</summary>
    public T Use<T>(string target, Func<BackupState, T> use, bool save = true)
    {
        lock (_lock)
        {
            Dictionary<string, BackupState> states = Load();
            BackupState state = states.TryGetValue(target, out BackupState? known) ? known : states[target] = new BackupState();
            T result = use(state);
            if (save)
            {
                Save(states);
            }

            return result;
        }
    }

    public void Rename(string from, string to)
    {
        lock (_lock)
        {
            Dictionary<string, BackupState> states = Load();
            if (from != to && states.Remove(from, out BackupState? state))
            {
                states[to] = state;
                Save(states);
            }
        }
    }

    /// <summary>One whose schedule was taken away and comes back later has missed nothing.</summary>
    public void SwitchOffWhere(Func<string, bool> isGone, DateTime now)
    {
        lock (_lock)
        {
            Dictionary<string, BackupState> states = Load();
            List<BackupState> gone = states.Where(item => item.Value.WasOn && isGone(item.Key)).Select(item => item.Value).ToList();
            foreach (BackupState state in gone)
            {
                state.WasOn = false;
                state.ForgetTold();
            }

            List<string> old = states.Where(item => !item.Value.WasOn && item.Value.Since < now - Forget && !(item.Value.Last?.EndedAt >= now - Forget) && isGone(item.Key)).Select(item => item.Key).ToList();
            old.ForEach(name => states.Remove(name));
            if (gone.Count + old.Count > 0)
            {
                Save(states);
            }
        }
    }

    private Dictionary<string, BackupState> Load() => _states ??= DataFile.Read<Dictionary<string, BackupState>>(_file) ?? [];

    private void Save(Dictionary<string, BackupState> states)
    {
        try
        {
            DataFile.Write(_file, states);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The state of the backups cannot be written: {Message}", e.Message);
        }
    }
}
