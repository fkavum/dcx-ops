using System.Text.Json;
using Main.Core.Common;

namespace Main.Core.Scheduling;

public sealed class BackgroundScheduler : IBackgroundScheduler, IHostedService
{
    /// <summary>Set to "off" for a second instance that must not act by itself.</summary>
    public const string Switch = "DCX_OPS_BACKGROUND";

    /// <summary>What is remembered about a task that is not there any more goes after this time.</summary>
    private static readonly TimeSpan Forget = TimeSpan.FromDays(90);

    private static readonly TimeSpan TickEvery = TimeSpan.FromSeconds(5);

    /// <summary>No tick for this long: the PC was asleep.</summary>
    private static readonly TimeSpan Asleep = TimeSpan.FromMinutes(1);

    /// <summary>After waking up the network needs a moment, and everything would look offline.</summary>
    internal static readonly TimeSpan WakeTime = TimeSpan.FromSeconds(20);

    private readonly IReadOnlyList<IBackgroundTaskSource> _sources;
    private readonly TimeProvider _time;
    private readonly ILogger<BackgroundScheduler> _logger;
    private readonly string _file;
    private readonly object _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly HashSet<string> _reported = [];

    /// <summary>What is remembered across restarts, by task id.</summary>
    private Dictionary<string, State> _states = [];

    /// <summary>The runs of now; also one that did not end in time, until it does.</summary>
    private readonly Dictionary<string, (DateTime Since, Task Run)> _running = [];

    /// <summary>Tasks that this process has seen.</summary>
    private readonly HashSet<string> _seen = [];

    private DateTime? _lastTick;
    private DateTime? _wokeAt;
    private DateTime _holdUntil;
    private Task _loop = Task.CompletedTask;

    public BackgroundScheduler(IEnumerable<IBackgroundTaskSource> sources, AppPaths paths, IConfiguration configuration, TimeProvider time, ILogger<BackgroundScheduler> logger)
    {
        (_sources, _time, _logger) = (sources.ToList(), time, logger);
        _file = Path.Combine(paths.DataDir, "background", "tasks.json");
        IsOff = string.Equals(configuration[Switch], "off", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class State
    {
        /// <summary>The next run is the first time of the schedule after this.</summary>
        public DateTime Since { get; set; }

        /// <summary>Of the last look, to notice a change.</summary>
        public string Schedule { get; set; } = "";
        public bool WasOn { get; set; }

        /// <summary>By the user on the list; for tasks without a switch of their own.</summary>
        public bool SwitchedOff { get; set; }

        /// <summary>To be run at once, whatever the schedule says.</summary>
        public bool IsDue { get; set; }

        /// <summary>Since when there is no such task.</summary>
        public DateTime? GoneSince { get; set; }

        public TaskRun? LastRun { get; set; }
    }

    public bool IsOff { get; }

    public DateTime? WokeAt
    {
        get
        {
            lock (_lock)
            {
                // Also in the seconds before the first tick notices it.
                return Now - _lastTick > Asleep ? Now : _wokeAt;
            }
        }
    }

    /// <summary>How long a task that was told to stop may take to do so.</summary>
    internal TimeSpan StopTime { get; init; } = TimeSpan.FromSeconds(5);

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    // ---- the pages

    public IReadOnlyList<BackgroundTaskInfo> List()
    {
        IReadOnlyList<BackgroundTask> tasks = ReadTasks(out _);
        lock (_lock)
        {
            return tasks.Select(Describe).ToList();
        }
    }

    public BackgroundTaskInfo? Get(string id)
    {
        BackgroundTask? task = ReadTasks(out _).FirstOrDefault(task => task.Id == id);
        lock (_lock)
        {
            return task == null ? null : Describe(task);
        }
    }

    public BackgroundTaskInfo RunNow(string id)
    {
        BackgroundTask task = Require(id);
        lock (_lock)
        {
            if (_running.ContainsKey(id))
            {
                throw ApiException.Conflict($"\"{task.Title}\" is running already.");
            }

            Start(task, StateOf(id));
            return Describe(task);
        }
    }

    public BackgroundTaskInfo SetEnabled(string id, bool enabled)
    {
        BackgroundTask task = Require(id);
        if (task.SetEnabled is { } setOwn)
        {
            setOwn(enabled);
            task = Require(id);
        }

        lock (_lock)
        {
            State state = StateOf(id);
            if (task.SetEnabled == null)
            {
                state.SwitchedOff = !enabled;
            }

            Observe(task, state, Now);
            Save();
            return Describe(task);
        }
    }

    // ---- the clock

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Load();
        if (IsOff)
        {
            _logger.LogInformation("{Switch}=off: nothing runs in the background of this instance", Switch);
        }
        else
        {
            _loop = Task.Run(LoopAsync, CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    internal void Load()
    {
        lock (_lock)
        {
            _states = DataFile.Read<Dictionary<string, State>>(_file) ?? [];
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stop.CancelAsync();
        List<Task> open;
        lock (_lock)
        {
            open = [_loop, .._running.Values.Select(item => item.Run)];
        }

        await Task.WhenAny(Task.WhenAll(open), Task.Delay(StopTime, cancellationToken));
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
                    _logger.LogError(e, "The background tasks could not be looked at");
                }
            }
            while (await timer.WaitForNextTickAsync(_stop.Token));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Starts what is due.</summary>
    internal void Tick()
    {
        IReadOnlyList<BackgroundTask> tasks = ReadTasks(out bool complete);
        lock (_lock)
        {
            DateTime now = Now;
            if (now - _lastTick > Asleep)
            {
                _wokeAt = now;
                _holdUntil = now + WakeTime;
                TimeZoneInfo.ClearCachedData(); // the PC may have travelled
            }

            _lastTick = now;
            bool changed = false;
            foreach (BackgroundTask task in tasks)
            {
                State state = StateOf(task.Id);
                changed |= Observe(task, state, now) || state.GoneSince != null;
                state.GoneSince = null;
                if (now >= _holdUntil && !_running.ContainsKey(task.Id) && NextRun(task, state) <= now)
                {
                    Start(task, state);
                }
            }

            // One that is gone and comes back, or another one with its id, has missed nothing.
            foreach ((string id, State state) in _states.Where(item => complete && item.Value.WasOn && tasks.All(task => task.Id != item.Key)))
            {
                state.WasOn = false;
                _seen.Remove(id);
                changed = true;
            }

            foreach ((string id, State state) in _states.Where(item => complete && !_running.ContainsKey(item.Key) && tasks.All(task => task.Id != item.Key)).ToList())
            {
                changed |= state.GoneSince == null;
                state.GoneSince ??= now;
                changed |= now - state.GoneSince > Forget && _states.Remove(id);
            }

            if (changed)
            {
                Save();
            }
        }
    }

    /// <summary>For tests: until nothing runs.</summary>
    internal Task WaitAsync()
    {
        lock (_lock)
        {
            return Task.WhenAll(_running.Values.Select(item => item.Run));
        }
    }

    private BackgroundTask Require(string id) => ReadTasks(out _).FirstOrDefault(task => task.Id == id) ?? throw ApiException.NotFound($"There is no background task \"{id}\".");

    /// <param name="complete">False when a source failed: nothing can be said about tasks that are missing.</param>
    private IReadOnlyList<BackgroundTask> ReadTasks(out bool complete)
    {
        List<BackgroundTask> tasks = [];
        complete = true;
        foreach (IBackgroundTaskSource source in _sources)
        {
            string name = source.GetType().Name;
            try
            {
                tasks.AddRange(source.GetTasks());
                lock (_lock)
                {
                    _reported.Remove(name);
                }
            }
            catch (Exception e)
            {
                complete = false;
                lock (_lock)
                {
                    if (_reported.Add(name)) // once, not every few seconds
                    {
                        _logger.LogError(e, "{Source} could not say what its background tasks are", name);
                    }
                }
            }
        }

        return tasks.DistinctBy(task => task.Id).ToList();
    }

    private State StateOf(string id)
    {
        if (!_states.TryGetValue(id, out State? state))
        {
            _states[id] = state = new State { Since = Now };
        }

        return state;
    }

    private static bool IsOn(BackgroundTask task, State state) => task.SetEnabled != null ? task.Enabled : !state.SwitchedOff;

    /// <summary>What was changed since the last look counts from now on: nothing is "missed" because of it.</summary>
    private bool Observe(BackgroundTask task, State state, DateTime now)
    {
        bool isOn = IsOn(task, state), isNew = _seen.Add(task.Id), changed = false;
        string schedule = JsonSerializer.Serialize(task.Schedule, AppJson.Options);
        if (isOn && (isNew || !state.WasOn) && task.RunAtStart)
        {
            changed = state.IsDue = true;
        }

        // Also a clock that was wrong: a time in the future would hold the task back.
        if (schedule != state.Schedule || isOn != state.WasOn || state.Since > now)
        {
            (state.Schedule, state.WasOn, state.Since) = (schedule, isOn, now);
            state.IsDue &= isOn;
            changed = true;
        }

        return changed;
    }

    private DateTime? NextRun(BackgroundTask task, State state) =>
        !IsOn(task, state) ? null : state.IsDue ? state.Since : ScheduleTimes.Next(task.Schedule, state.Since, _time.LocalTimeZone);

    private BackgroundTaskInfo Describe(BackgroundTask task)
    {
        State state = _states.GetValueOrDefault(task.Id) ?? new State { Since = Now };
        DateTime now = Now;
        DateTime? next = IsOff ? null : NextRun(task, state);
        return new BackgroundTaskInfo(task.Id, task.Title, task.Description, task.Project, task.Page, task.Schedule, ScheduleTimes.Describe(task.Schedule), IsOn(task, state),
            _running.TryGetValue(task.Id, out (DateTime Since, Task) run) ? run.Since : null, next < now ? now : next, state.LastRun);
    }

    // ---- one run

    private void Start(BackgroundTask task, State state)
    {
        DateTime started = Now;
        // The entry must be there before the run can end, which takes the same lock.
        _running[task.Id] = (started, Task.Run(() => RunAsync(task, state, started)));
    }

    private async Task RunAsync(BackgroundTask task, State state, DateTime started)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(task.Timeout);
        CancellationToken token = timeout.Token;
        // On its own, so that one that blocks its thread or ignores the token can be given up.
        Task<string?> work = Task.Run(() => task.Run(token), CancellationToken.None);
        (ETaskResult result, string? message) = await WatchAsync(work, task, token);
        lock (_lock)
        {
            state.LastRun = new TaskRun(started, Now, result, message);
            if (result != ETaskResult.Interrupted)
            {
                state.Since = started;
                state.IsDue = false;
            }

            Save();
        }

        if (result is ETaskResult.Failed or ETaskResult.TimedOut)
        {
            _logger.LogWarning("Background task {Task}: {Result}", task.Id, result);
        }

        try
        {
            // One that hangs is still there. It is not started a second time next to itself.
            await work.WaitAsync(_stop.Token);
        }
        catch (Exception)
        {
            // Said already.
        }

        lock (_lock)
        {
            _running.Remove(task.Id);
        }
    }

    private async Task<(ETaskResult, string?)> WatchAsync(Task<string?> work, BackgroundTask task, CancellationToken token)
    {
        string limit = task.Timeout.TotalMinutes >= 1 ? $"{task.Timeout.TotalMinutes:0.#} minutes" : $"{task.Timeout.TotalSeconds:0.#} seconds";
        try
        {
            try
            {
                return (ETaskResult.Succeeded, await work.WaitAsync(token));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                await Task.WhenAny(work, Task.Delay(StopTime, CancellationToken.None));
                return work.IsCompleted ? (ETaskResult.Succeeded, await work)
                    : _stop.IsCancellationRequested ? (ETaskResult.Interrupted, "DCX Ops was stopped.")
                    : (ETaskResult.TimedOut, $"Not finished within {limit}, and it does not stop. It is not started again before it does.");
            }
        }
        catch (Exception) when (_stop.IsCancellationRequested)
        {
            return (ETaskResult.Interrupted, "DCX Ops was stopped.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return (ETaskResult.TimedOut, $"Not finished within {limit}.");
        }
        catch (Exception e)
        {
            return (ETaskResult.Failed, e.Message);
        }
    }

    private void Save()
    {
        try
        {
            DataFile.Write(_file, _states);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("The state of the background tasks cannot be written: {Message}", e.Message);
        }
    }
}
