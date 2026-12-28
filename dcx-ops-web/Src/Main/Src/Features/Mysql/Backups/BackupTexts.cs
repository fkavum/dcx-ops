using System.Globalization;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Scheduling;
using Main.Core.Streams;
using Main.Features.Jobs;

namespace Main.Features.Mysql.Backups;

/// <summary>Words, and small helpers around jobs and schedules.</summary>
internal static class BackupTexts
{
    public static string Count(int number, string one) => $"{number.ToString(CultureInfo.InvariantCulture)} {one}{(number == 1 ? "" : "s")}";

    /// <summary>"3 days", "36 hours", "12 minutes".</summary>
    public static string Duration(TimeSpan time) =>
        time.TotalHours >= 48 ? Count((int)time.TotalDays, "day") : time.TotalMinutes >= 90 ? Count((int)Math.Round(time.TotalHours), "hour") : Count(Math.Max(1, (int)time.TotalMinutes), "minute");

    /// <summary>The longest time between two runs.</summary>
    public static TimeSpan PeriodOf(ScheduleConfig schedule)
    {
        TimeSpan longest = TimeSpan.Zero;
        DateTime at = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 9 && ScheduleTimes.Next(schedule, at, TimeZoneInfo.Utc) is { } next; i++)
        {
            longest = i > 0 && next - at > longest ? next - at : longest;
            at = next;
        }

        return longest > TimeSpan.Zero ? longest : TimeSpan.FromDays(1);
    }

    /// <summary>Waits for a job of ours; when the waiting is given up, the job ends too.</summary>
    public static async Task<JobInfo> FinishAsync(this IJobService jobs, string id, CancellationToken cancellationToken)
    {
        try
        {
            return await jobs.WaitAsync(id, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            await jobs.CancelAsync(id);
            throw;
        }
    }

    public static string WhyNot(JobInfo job) => job.Error ?? job.State switch
    {
        ERunState.Cancelled => "Cancelled by hand.",
        ERunState.Interrupted => "DCX Ops was stopped.",
        _ => $"Exit code {job.ExitCode}.",
    };
}
