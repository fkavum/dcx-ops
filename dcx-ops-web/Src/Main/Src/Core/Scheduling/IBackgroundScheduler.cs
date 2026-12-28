using Main.Core.Config;

namespace Main.Core.Scheduling;

/// <summary>
/// Something the app does by itself. A feature does not keep these: its <see cref="IBackgroundTaskSource"/> makes them from the config each
/// time it is asked, so a changed config is in effect at once.
/// </summary>
/// <param name="Id">Stable, for what is remembered about it: "status-checks", "backup/shop-db".</param>
/// <param name="Run">Returns what the page shows as the result, in a few words. An exception is a failed run. Must follow the token: it is cancelled when the time is up and when the app stops.</param>
public sealed record BackgroundTask(string Id, string Title, ScheduleConfig Schedule, Func<CancellationToken, Task<string?>> Run)
{
    /// <summary>One sentence for the list of tasks.</summary>
    public string? Description { get; init; }

    public string? Project { get; init; }

    /// <summary>The page of the app where it is set up: "/general/status".</summary>
    public string? Page { get; init; }

    /// <summary>The feature's own switch, from the config. Only for a task with <see cref="SetEnabled"/>; the others are switched on the list, which the scheduler remembers.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Changes the feature's own switch.</summary>
    public Action<bool>? SetEnabled { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Also when the app starts and when it is switched on, whatever the schedule says.</summary>
    public bool RunAtStart { get; init; }
}

/// <summary>Register with services.AddSingleton&lt;IBackgroundTaskSource, MySource&gt;(). Asked every few seconds, so it must be quick.</summary>
public interface IBackgroundTaskSource
{
    IEnumerable<BackgroundTask> GetTasks();
}

public enum ETaskResult
{
    Succeeded,
    Failed,
    TimedOut,

    /// <summary>The app was stopped meanwhile. It runs again at the next start.</summary>
    Interrupted,
}

/// <param name="Message">What it did, or why it failed.</param>
public sealed record TaskRun(DateTime StartedAt, DateTime EndedAt, ETaskResult Result, string? Message);

/// <param name="ScheduleText">In words.</param>
/// <param name="RunningSince">Null when it is not running.</param>
/// <param name="NextRun">Null when it is off, or its schedule cannot be used.</param>
/// <param name="LastRun">Null: never.</param>
public sealed record BackgroundTaskInfo(
    string Id, string Title, string? Description, string? Project, string? Page, ScheduleConfig Schedule, string ScheduleText, bool Enabled,
    DateTime? RunningSince, DateTime? NextRun, TaskRun? LastRun);

/// <summary>
/// Runs the tasks of all features on their schedules, whether or not a page is open. A task never overlaps itself and never holds up another one.
/// A run that was missed while the app was off or the PC asleep is made up for once.
/// </summary>
public interface IBackgroundScheduler
{
    /// <summary>Nothing runs by itself in this instance: DCX_OPS_BACKGROUND=off.</summary>
    bool IsOff { get; }

    /// <summary>When this PC last came back from sleep, as far as this process saw it. What was checked in the first moments after that says little.</summary>
    DateTime? WokeAt { get; }

    IReadOnlyList<BackgroundTaskInfo> List();
    BackgroundTaskInfo? Get(string id);

    /// <summary>Starts it and returns at once, also when it is switched off. 404 without such a task, 409 while it runs.</summary>
    BackgroundTaskInfo RunNow(string id);

    BackgroundTaskInfo SetEnabled(string id, bool enabled);
}
