using System.Collections.Concurrent;
using Main.Core.Common;
using Main.Core.Streams;
using Main.Features.Notifications;

namespace Main.Features.Jobs;

public sealed record JobNotice(bool Enabled);

/// <summary>"Tell me when it ends", for one run. Only in memory: a job ends with the app too. For runs in screen see RunWatcher.</summary>
public sealed class JobEndNotices(IJobService jobs, INotifier notifier)
{
    /// <summary>The value: whether a message is still wanted. An entry stays until the job ends, so there is one watcher for each.</summary>
    private readonly ConcurrentDictionary<string, bool> _wanted = new();

    public JobNotice Get(string id) => new(_wanted.GetValueOrDefault(id));

    public JobNotice Set(string id, bool enabled)
    {
        JobInfo job = jobs.Get(id) ?? throw ApiException.NotFound($"No job {id}");
        if (enabled && job.State.IsFinished())
        {
            throw ApiException.Conflict("It has ended already.");
        }

        if (_wanted.TryAdd(id, enabled))
        {
            _ = WatchAsync(id);
        }
        else
        {
            _wanted[id] = enabled;
        }

        return new JobNotice(enabled);
    }

    /// <summary>"12m 05s", as the pages show it.</summary>
    public static string TimeText(TimeSpan time) =>
        time.TotalHours >= 1 ? $"{(int)time.TotalHours}h {time.Minutes:00}m" : time.TotalMinutes >= 1 ? $"{time.Minutes}m {time.Seconds:00}s" : $"{Math.Max(0, time.TotalSeconds):0} s";

    private async Task WatchAsync(string id)
    {
        JobInfo job = await jobs.WaitAsync(id);
        // Who cancels a run knows that it ended; when the app stops, nothing can be sent any more.
        if (!_wanted.TryRemove(id, out bool wanted) || !wanted || job.State is not (ERunState.Succeeded or ERunState.Failed))
        {
            return;
        }

        bool ok = job.State == ERunState.Succeeded;
        string took = TimeText((job.EndedAt ?? DateTime.UtcNow) - (job.StartedAt ?? job.CreatedAt));
        notifier.Notify(new NotificationEvent(ok ? ENotificationSeverity.Info : ENotificationSeverity.Problem, $"{job.Title} {(ok ? "is done" : "failed")} after {took}")
        {
            Lines = ok ? [] : [job.Error ?? $"It ended with exit code {job.ExitCode}."],
            Project = job.Project,
            Page = $"/general/jobs/{id}",
        });
    }
}
