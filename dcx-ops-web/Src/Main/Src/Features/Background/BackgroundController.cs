using Main.Core.Config;
using Main.Core.Scheduling;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Background;

// Twin: dcx-ops-client/src/api/background.ts

/// <param name="IsOff">Nothing runs by itself in this instance.</param>
public sealed record BackgroundTaskList(bool IsOff, IReadOnlyList<BackgroundTaskInfo> Tasks);

/// <summary>In the body, because an id may hold slashes.</summary>
public sealed record TaskRequest(string Id, bool Enabled = true);

/// <param name="Problem">Why it cannot be used; null when it can.</param>
/// <param name="Next">The next three times.</param>
public sealed record SchedulePreview(string? Problem, string Text, IReadOnlyList<DateTime> Next);

/// <summary>The list of everything the app does by itself. The scheduler is Core/Scheduling.</summary>
[ApiController]
[Route("api/background")]
public sealed class BackgroundController(IBackgroundScheduler scheduler, TimeProvider time) : ControllerBase
{
    [HttpGet]
    public BackgroundTaskList Get() => new(scheduler.IsOff, scheduler.List());

    [HttpPost("run")]
    public BackgroundTaskInfo Run(TaskRequest request) => scheduler.RunNow(request.Id);

    [HttpPut("enabled")]
    public BackgroundTaskInfo SetEnabled(TaskRequest request) => scheduler.SetEnabled(request.Id, request.Enabled);

    /// <summary>For the schedule editor. Changes nothing.</summary>
    [HttpPost("preview")]
    public SchedulePreview Preview(ScheduleConfig schedule)
    {
        List<DateTime> next = [];
        DateTime after = time.GetUtcNow().UtcDateTime;
        while (next.Count < 3 && ScheduleTimes.Next(schedule, after, time.LocalTimeZone) is { } following)
        {
            next.Add(after = following);
        }

        return new SchedulePreview(ScheduleTimes.FindProblem(schedule), ScheduleTimes.Describe(schedule), next);
    }
}
