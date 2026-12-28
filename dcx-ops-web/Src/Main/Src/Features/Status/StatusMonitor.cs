using Main.Core.Common;

namespace Main.Features.Status;

/// <summary>How an item is, as far as it is known; also after a restart, before the first check.</summary>
/// <param name="Reason">What the last check found.</param>
/// <param name="Since">When it came into this state.</param>
/// <param name="Failures">Checks in a row that found it degraded or offline; 0 when it is neither.</param>
/// <param name="CertificateDays">Whole days that the certificate is still valid, from the last answer over https. Null for everything else, and while there is no answer.</param>
public sealed record StatusCondition(StatusItem Item, EStatusState State, string Reason, EProblem? Problem, DateTime Since, DateTime CheckedAt, int Failures, int? CertificateDays)
{
    public DateTime? CertificateEnds { get; init; }

    /// <summary>See <see cref="StatusResult.IsWarning"/>.</summary>
    public bool IsWarning { get; init; }

    /// <summary>See <see cref="StatusResult.IsStarting"/>.</summary>
    public bool IsStarting { get; init; }
}

/// <summary>A check found another state than the one before.</summary>
/// <param name="Project">Null when it belongs to none, or to several: see Item.Projects then.</param>
/// <param name="Environment">Null for a host, S3 and a program.</param>
/// <param name="Previous">Null: checked for the first time ever, or the config now says to check something else under this name.</param>
/// <param name="PreviousFailures">How many checks in a row had failed before this one.</param>
/// <param name="PreviousSince">With <paramref name="At"/>: how long the state before has lasted.</param>
/// <param name="Failures">1 for the first one that fails.</param>
public sealed record StatusChange(
    StatusItem Item, string? Project, string? Environment, EStatusState? Previous, EStatusState State, string Reason, EProblem? Problem,
    DateTime At, DateTime? PreviousSince, int PreviousFailures, int Failures, int? CertificateDays)
{
    public string ItemId => Item.Id;
    public EStatusGroup Kind => Item.Group;
}

/// <summary>What the checks find, for other features. Every check counts: the rounds in the background, and those that a page asks for.</summary>
public interface IStatusMonitor
{
    /// <summary>Everything that was ever checked with a result, and is still in the config.</summary>
    IReadOnlyList<StatusCondition> GetStates();

    StatusCondition? Find(string itemId);

    /// <summary>
    /// Only when the state is another one. "Unknown" (the check could not tell) is not a state here: it changes nothing. For one item in order,
    /// for several at the same time. A handler must be quick; its exceptions are logged and hurt nobody. Dispose to end it.
    /// </summary>
    IDisposable OnChange(Action<StatusChange> handler);

    /// <summary>After every check that could tell, changed or not, and after the change was reported. For "three times in a row" and certificates.</summary>
    IDisposable OnCheck(Action<StatusCondition> handler);

    /// <summary>
    /// When nothing is being checked any more: everything that was found since the last time, each item once. A round is one call, so what fails
    /// together is seen together.
    /// </summary>
    IDisposable OnSettled(Action<IReadOnlyList<StatusCondition>> handler);
}

public sealed class StatusMonitor : IStatusMonitor, IHostedService
{
    /// <summary>What is not checked any more is forgotten after this time, not at once: a config that cannot be read for a moment has no items.</summary>
    private static readonly TimeSpan Forget = TimeSpan.FromDays(30);

    private static readonly TimeSpan WriteAfter = TimeSpan.FromMilliseconds(500);

    private readonly Func<IEnumerable<StatusItem>> _getItems;
    private readonly ILogger<StatusMonitor> _logger;
    private readonly string _file;
    private readonly object _lock = new();
    private readonly object _writeLock = new();
    private readonly Dictionary<string, StatusCondition> _states;
    private readonly List<Action<StatusChange>> _onChange = [];
    private readonly List<Action<StatusCondition>> _onCheck = [];
    private readonly List<Action<IReadOnlyList<StatusCondition>>> _onSettled = [];

    /// <summary>Checked since it was quiet the last time, by item.</summary>
    private Dictionary<string, StatusCondition> _together = [];
    private bool _willWrite;
    private bool _closed;

    public StatusMonitor(StatusCatalog catalog, AppPaths paths, ILogger<StatusMonitor> logger) : this(() => catalog.GetChecks().SelectMany(check => check.Items), paths, logger)
    {
    }

    internal StatusMonitor(Func<IEnumerable<StatusItem>> getItems, AppPaths paths, ILogger<StatusMonitor> logger)
    {
        (_getItems, _logger) = (getItems, logger);
        _file = Path.Combine(paths.DataDir, "status", "states.json");
        _states = (DataFile.Read<List<StatusCondition>>(_file) ?? []).ToDictionary(state => state.Item.Id);
    }

    public IReadOnlyList<StatusCondition> GetStates()
    {
        List<StatusItem> items = _getItems().ToList();
        lock (_lock)
        {
            return items.Select(item => _states.GetValueOrDefault(item.Id) is { } state && state.Item.Target == item.Target ? state with { Item = item } : null).OfType<StatusCondition>().ToList();
        }
    }

    public StatusCondition? Find(string itemId) => GetStates().FirstOrDefault(state => state.Item.Id == itemId);

    public IDisposable OnChange(Action<StatusChange> handler) => Subscribe(_onChange, handler);
    public IDisposable OnCheck(Action<StatusCondition> handler) => Subscribe(_onCheck, handler);
    public IDisposable OnSettled(Action<IReadOnlyList<StatusCondition>> handler) => Subscribe(_onSettled, handler);

    /// <summary>For the board: no check runs any more.</summary>
    internal void Settle()
    {
        List<StatusCondition> together;
        List<Action<IReadOnlyList<StatusCondition>>> onSettled;
        lock (_lock)
        {
            (together, _together, onSettled) = ([.._together.Values], [], [.._onSettled]);
        }

        if (together.Count > 0)
        {
            Tell(onSettled, together);
        }
    }

    /// <summary>For the board: the answer of a check. Two checks of one item never run at the same time.</summary>
    internal void Observe(StatusItem item, StatusResult result)
    {
        if (result.State == EStatusState.Unknown)
        {
            return;
        }

        StatusCondition now;
        StatusCondition? before;
        List<Action<StatusChange>> onChange;
        List<Action<StatusCondition>> onCheck;
        lock (_lock)
        {
            before = _states.GetValueOrDefault(item.Id);
            before = before?.Item.Target == item.Target ? before : null;
            bool failed = result.State is EStatusState.Degraded or EStatusState.Offline;
            now = new StatusCondition(item, result.State, result.Message, result.Problem, before?.State == result.State ? before.Since : result.CheckedAt, result.CheckedAt,
                failed ? (before?.Failures ?? 0) + 1 : 0, result.CertificateDays)
            {
                CertificateEnds = result.CertificateEnds,
                IsWarning = result.IsWarning,
                IsStarting = result.IsStarting,
            };
            _states[item.Id] = _together[item.Id] = now;
            (onChange, onCheck) = ([.._onChange], [.._onCheck]);
            WriteSoon();
        }

        if (before?.State != now.State)
        {
            var change = new StatusChange(item, item.Projects.Count == 1 ? item.Projects[0] : null, item.RunsIn, before?.State, now.State, now.Reason, now.Problem,
                now.CheckedAt, before?.Since, before?.Failures ?? 0, now.Failures, now.CertificateDays);
            _logger.LogInformation("Status of {Item}: {Before} -> {Now}", item.Id, before?.State.ToString() ?? "first check", now.State);
            Tell(onChange, change);
        }

        Tell(onCheck, now);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Write();
        _closed = true;
        return Task.CompletedTask;
    }

    private void Tell<T>(List<Action<T>> handlers, T message)
    {
        foreach (Action<T> handler in handlers)
        {
            try
            {
                handler(message);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "A listener to the status checks failed");
            }
        }
    }

    private Subscription Subscribe<T>(List<Action<T>> handlers, Action<T> handler)
    {
        lock (_lock)
        {
            handlers.Add(handler);
        }

        return new Subscription(() =>
        {
            lock (_lock)
            {
                handlers.Remove(handler);
            }
        });
    }

    private sealed class Subscription(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    private void WriteSoon()
    {
        if (!_willWrite)
        {
            _willWrite = true;
            _ = Task.Delay(WriteAfter).ContinueWith(_ => Write(), TaskScheduler.Default);
        }
    }

    private void Write()
    {
        lock (_writeLock)
        {
            if (_closed)
            {
                return;
            }

            List<StatusCondition> states;
            lock (_lock)
            {
                _willWrite = false;
                foreach (string id in _states.Where(item => item.Value.CheckedAt < DateTime.UtcNow - Forget).Select(item => item.Key).ToList())
                {
                    _states.Remove(id);
                }

                states = [.._states.Values];
            }

            try
            {
                DataFile.Write(_file, states);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("The states cannot be written: {Message}", e.Message);
            }
        }
    }
}
