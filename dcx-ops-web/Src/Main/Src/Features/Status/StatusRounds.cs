using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Scheduling;

namespace Main.Features.Status;

/// <summary>Everything is checked on a schedule by the app itself.</summary>
public sealed class StatusRoundsTask(IConfigStore configStore, StatusBoard board) : IBackgroundTaskSource
{
    public const string Id = "status-checks";

    public IEnumerable<BackgroundTask> GetTasks() =>
    [
        new BackgroundTask(Id, "Status checks", configStore.Config.StatusChecks.Schedule, async cancellationToken => await board.RunRoundAsync(cancellationToken))
        {
            Description = "Deployed endpoints, hosts, databases, S3, and the services and programs on this PC",
            Page = "/general/status",
            Timeout = TimeSpan.FromMinutes(2),
            RunAtStart = true, // nothing is known then
        },
    ];
}

/// <summary>How often, and the switch.</summary>
public sealed class StatusRoundsService(IConfigStore configStore, IBackgroundScheduler scheduler)
{
    public StatusRounds Get()
    {
        BackgroundTaskInfo task = scheduler.Get(StatusRoundsTask.Id)!;
        return new StatusRounds(task.Schedule, task.ScheduleText, !task.Enabled, scheduler.IsOff, task.RunningSince != null, task.NextRun, task.LastRun);
    }

    public StatusRounds Set(RoundsRequest request)
    {
        if (request.Schedule != null)
        {
            ScheduleConfig schedule = ScheduleTimes.Clean(request.Schedule);
            configStore.Update(text =>
            {
                JsonObject section = ConfigText.GetSection(text, "statusChecks") as JsonObject ?? new JsonObject();
                section["schedule"] = JsonSerializer.SerializeToNode(schedule, AppJson.Options);
                return ConfigText.SetSection(text, "statusChecks", section);
            });
        }

        if (request.Paused is { } paused)
        {
            scheduler.SetEnabled(StatusRoundsTask.Id, !paused);
        }

        return Get();
    }
}
