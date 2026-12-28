using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.RemoteSessions;

/// <summary>A run whose end somebody wants to hear about.</summary>
/// <param name="Host">Empty = this PC.</param>
/// <param name="Notify">Never "off": then there is no entry.</param>
public sealed record WatchedRun(string Host, string Session, ENotifyEnd Notify, string Title, string? Project)
{
    /// <summary>That it seems to wait for an answer was told.</summary>
    public bool ToldWaiting { get; init; }

    /// <summary>Ctrl-C was sent from here, so whoever did that knows that it ends.</summary>
    public bool Interrupted { get; init; }

    /// <summary>Its session or its folder was not there at the last look. Only the second look in a row counts.</summary>
    public bool WasLost { get; init; }

    /// <summary>Its host has not been reached since then.</summary>
    public DateTime? UnreachableSince { get; init; }
}

/// <summary>
/// "Notify me when it ends" of runs in screen sessions. In the data folder, because such a run survives the app. An entry goes before its message
/// is sent, so there is never a second one.
/// </summary>
public sealed class RunNotices(AppPaths paths, ILogger<RunNotices> logger)
{
    private readonly string _file = Path.Combine(paths.DataDir, "remote-runs", "notify.json");
    private readonly object _lock = new();
    private readonly HashSet<string> _reached = [];
    private Stored? _stored;

    private sealed record Stored(bool Paused, List<WatchedRun> Runs);

    private Stored Current => _stored ??= DataFile.Read<Stored>(_file) ?? new Stored(false, []);

    /// <summary>The switch on the list of background tasks. What is wanted stays.</summary>
    public bool Paused
    {
        get
        {
            lock (_lock)
            {
                return Current.Paused;
            }
        }
        set
        {
            lock (_lock)
            {
                Save(Current with { Paused = value });
            }
        }
    }

    public IReadOnlyList<WatchedRun> List()
    {
        lock (_lock)
        {
            return Current.Runs;
        }
    }

    public ENotifyEnd Get(string host, string session) => Find(host, session)?.Notify ?? ENotifyEnd.Off;

    /// <summary>For a run that was just started or looked at, so its host has just let the app in.</summary>
    public void Set(WatchedRun run)
    {
        lock (_lock)
        {
            _reached.Add(run.Host);
            WatchedRun? known = Find(run.Host, run.Session);
            Replace(run.Host, run.Session, run.Notify == ENotifyEnd.Off ? null : known == null ? run : known with { Notify = run.Notify });
        }
    }

    /// <summary>Once after each <see cref="Set"/>: whatever an older status check of this host said is over.</summary>
    public bool TakeReached(string host)
    {
        lock (_lock)
        {
            return _reached.Remove(host);
        }
    }

    /// <summary>Nothing happens when nobody wants to hear about it any more.</summary>
    public void Change(string host, string session, Func<WatchedRun, WatchedRun> change)
    {
        lock (_lock)
        {
            if (Find(host, session) is { } run && change(run) is { } changed && changed != run)
            {
                Replace(host, session, changed);
            }
        }
    }

    /// <summary>Takes it off the list. Only one caller gets it, and that one may send the message.</summary>
    public WatchedRun? Take(string host, string session)
    {
        lock (_lock)
        {
            WatchedRun? run = Find(host, session);
            if (run != null)
            {
                Replace(host, session, null);
            }

            return run;
        }
    }

    public void RenameHost(string from, string to)
    {
        lock (_lock)
        {
            if (from != to && Current.Runs.Any(run => run.Host == from))
            {
                Save(Current with { Runs = Current.Runs.Select(run => run.Host == from ? run with { Host = to } : run).ToList() });
            }
        }
    }

    private WatchedRun? Find(string host, string session)
    {
        lock (_lock)
        {
            return Current.Runs.Find(run => run.Host == host && run.Session == session);
        }
    }

    private void Replace(string host, string session, WatchedRun? run)
    {
        List<WatchedRun> runs = Current.Runs.Where(other => other.Host != host || other.Session != session).ToList();
        if (run != null)
        {
            runs.Add(run);
        }

        Save(Current with { Runs = runs });
    }

    private void Save(Stored stored)
    {
        _stored = stored;
        try
        {
            DataFile.Write(_file, stored);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Which runs are watched cannot be written: {Message}", e.Message);
        }
    }
}
