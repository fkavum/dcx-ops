using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Scheduling;
using Main.Core.Streams;

namespace Main.Features.Jobs;

// Twin: dcx-ops-client/src/features/settings/jobHistory.ts

/// <param name="Jobs">How many there are.</param>
/// <param name="Bytes">Of all their files.</param>
/// <param name="RemoveJobs">What the limits would remove now.</param>
/// <param name="Kept">Over a limit, but kept all the same: young, or the last one of its kind.</param>
public sealed record JobHistory(JobHistoryConfig Limits, int Jobs, long Bytes, int RemoveJobs, long RemoveBytes, int Kept);

public sealed record CleanupResult(int Jobs, long Bytes)
{
    public override string ToString() => Jobs == 0 ? "Nothing to remove" : $"Removed {Jobs} {(Jobs == 1 ? "job" : "jobs")}, {Bytes / 1024.0 / 1024:0.0} MB";
}

/// <summary>Removes old jobs: every run of anything is one, and scheduled ones add to them all the time.</summary>
public sealed partial class JobCleanup(JobService jobs, IConfigStore configStore, AppPaths paths, TimeProvider time)
{
    private const string Section = "jobHistory";
    private const long Megabyte = 1024 * 1024;

    /// <summary>Whatever the limits say: somebody may still be looking for what went wrong.</summary>
    internal static readonly TimeSpan Young = TimeSpan.FromDays(1);

    private readonly object _lock = new();

    /// <summary>What <see cref="JobService"/> calls its folders; anything else in there is not ours to delete.</summary>
    [GeneratedRegex(@"^\d{8}-\d{6}-[0-9a-f]{6}(\.removed)?$")]
    private static partial Regex FolderPattern();

    internal sealed record Item(JobInfo Job, long Bytes)
    {
        /// <summary>A service may have run for weeks before it ended.</summary>
        public DateTime Time => Job.EndedAt ?? Job.CreatedAt;
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private JobHistoryConfig Limits => configStore.Config.JobHistory is { } own && own.FindProblem() == null ? own : new JobHistoryConfig();

    /// <param name="limits">Need not be saved. Null: those of the config.</param>
    public JobHistory Preview(JobHistoryConfig? limits = null)
    {
        limits ??= Limits;
        Check(limits);
        List<Item> all = Read();
        IReadOnlyList<Item> old = Choose(all, limits, Now, out int kept);
        return new JobHistory(limits, all.Count, all.Sum(item => item.Bytes), old.Count, old.Sum(item => item.Bytes), kept);
    }

    public void Save(JobHistoryConfig limits)
    {
        Check(limits);
        configStore.Update(text =>
        {
            JsonObject section = ConfigText.GetSection(text, Section) as JsonObject ?? new JsonObject();
            ConfigText.Merge(section, limits);
            return ConfigText.SetSection(text, Section, section);
        });
    }

    public CleanupResult CleanUp(CancellationToken cancellationToken = default)
    {
        if (configStore.Current.Error != null)
        {
            // Its limits are not known, and the defaults may be less than what was asked for.
            throw ApiException.Conflict("The config cannot be read, so nothing was removed.");
        }

        lock (_lock)
        {
            int count = 0;
            long bytes = 0;
            foreach (Item item in Choose(Read(), Limits, Now, out _))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (jobs.Remove(item.Job.Id))
                {
                    (count, bytes) = (count + 1, bytes + item.Bytes);
                }
            }

            RemoveLeftovers();
            return new CleanupResult(count, bytes);
        }
    }

    /// <summary>What goes, the oldest first.</summary>
    /// <param name="kept">How many are over a limit and stay, because nothing else could be removed.</param>
    internal static IReadOnlyList<Item> Choose(IReadOnlyList<Item> all, JobHistoryConfig limits, DateTime now, out int kept)
    {
        // What still runs neither goes nor counts: a service that writes much would push out everything else.
        List<Item> ended = all.Where(item => item.Job.State.IsFinished()).OrderBy(item => item.Time).ThenBy(item => item.Job.Id, StringComparer.Ordinal).ToList();
        HashSet<string> needed = FindNeeded(ended.Select(item => item.Job));
        bool Stays(Item item) => now - item.Time < Young || needed.Contains(item.Job.Id);
        int count = ended.Count;
        long bytes = ended.Sum(item => item.Bytes), most = limits.MaxMegabytes * Megabyte, staying = ended.Where(Stays).Sum(item => item.Bytes);
        if (staying > most)
        {
            // One huge output of today: the limit cannot be met, so all the others would go for nothing.
            bytes -= staying;
        }

        List<Item> old = [];
        kept = 0;
        foreach (Item item in ended)
        {
            if (now - item.Time <= TimeSpan.FromDays(limits.Days) && count <= limits.MaxJobs && bytes <= most)
            {
                break; // the others are younger
            }

            if (Stays(item))
            {
                kept++;
                continue;
            }

            old.Add(item);
            count--;
            bytes -= item.Bytes;
        }

        return old;
    }

    /// <summary>
    /// The last of each kind, and of each database that is backed up on a schedule, there also the last that went well: pages link to them as the
    /// last run, however long ago that is.
    /// </summary>
    private static HashSet<string> FindNeeded(IEnumerable<JobInfo> ended)
    {
        HashSet<string> needed = [], seen = [];
        foreach (JobInfo job in ended.Reverse())
        {
            Keep(job.Kind);
            if (job.Meta.GetValueOrDefault("scheduled") == "true")
            {
                string about = $"{job.Kind}\n{job.Meta.GetValueOrDefault("target")}\n{job.Meta.GetValueOrDefault("database")}";
                Keep(about);
                if (job.State == ERunState.Succeeded)
                {
                    Keep($"{about}\ngood");
                }
            }

            void Keep(string what)
            {
                if (seen.Add(what))
                {
                    needed.Add(job.Id);
                }
            }
        }

        return needed;
    }

    private List<Item> Read() => jobs.List(new JobQuery(Limit: int.MaxValue)).Select(job => new Item(job, SizeOf(Path.Combine(paths.JobsDir, job.Id)))).ToList();

    private static long SizeOf(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0; // gone meanwhile
        }
    }

    /// <summary>Folders that are no job any more: half deleted, or with a job.json that cannot be read. They are in no list and no number.</summary>
    private void RemoveLeftovers()
    {
        if (!Directory.Exists(paths.JobsDir))
        {
            return;
        }

        foreach (DirectoryInfo folder in new DirectoryInfo(paths.JobsDir).EnumerateDirectories().Where(folder => FolderPattern().IsMatch(folder.Name)).ToList())
        {
            bool isRemoved = folder.Name.EndsWith(JobService.RemovedEnding, StringComparison.Ordinal);
            if (isRemoved || (jobs.Get(folder.Name) == null && Now - folder.LastWriteTimeUtc > TimeSpan.FromDays(Limits.Days) + Young))
            {
                try
                {
                    folder.Delete(recursive: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Next time.
                }
            }
        }
    }

    private static void Check(JobHistoryConfig limits)
    {
        if (limits.FindProblem() is { } problem)
        {
            throw ApiException.BadRequest(problem);
        }
    }
}

public sealed class JobCleanupTask(JobCleanup cleanup) : IBackgroundTaskSource
{
    public const string Id = "job-cleanup";

    public IEnumerable<BackgroundTask> GetTasks() =>
    [
        new BackgroundTask(Id, "Job history cleanup", ScheduleConfig.DailyAt("04:40"), token => Task.FromResult<string?>(cleanup.CleanUp(token).ToString()))
        {
            Description = "Removes old jobs and their output",
            Page = "/general/settings#job-history",
        },
    ];
}
