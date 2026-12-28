using System.Globalization;
using Main.Core.Config;

namespace Main.Core.Scheduling;

/// <summary>What a <see cref="ScheduleConfig"/> means: when it is next, in words, and what is wrong with it.</summary>
public static class ScheduleTimes
{
    /// <summary>The longest jump of a clock that is looked for; the usual one is an hour.</summary>
    private const int MaxGapMinutes = 180;

    /// <summary>Null when it can be used.</summary>
    public static string? FindProblem(ScheduleConfig schedule) => schedule.Kind switch
    {
        EScheduleKind.Interval when schedule.Hours < 0 || schedule.Minutes < 0 || Every(schedule) < TimeSpan.FromMinutes(1) => "The interval must be at least one minute.",
        EScheduleKind.Interval when Every(schedule) > TimeSpan.FromDays(366) => "The interval must not be longer than a year.",
        EScheduleKind.Interval => null,
        _ when !TryParseTime(schedule.Time, out _) => "Enter a time as HH:mm, from 00:00 to 23:59.",
        EScheduleKind.Weekly when schedule.Days is not { Count: > 0 } => "Choose at least one day.",
        _ => null,
    };

    /// <summary>
    /// The first time after <paramref name="afterUtc"/>, in UTC; null for a schedule that cannot be used. A time that a clock change leaves out
    /// is the first minute after the gap, and one that comes twice is the first of the two: a day has it exactly once.
    /// </summary>
    public static DateTime? Next(ScheduleConfig schedule, DateTime afterUtc, TimeZoneInfo zone)
    {
        if (FindProblem(schedule) != null)
        {
            return null;
        }

        if (schedule.Kind == EScheduleKind.Interval)
        {
            return afterUtc + Every(schedule);
        }

        TryParseTime(schedule.Time, out TimeOnly time);
        // From the day before: with a gap at midnight, the time of that day may be on this one.
        DateOnly first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(afterUtc, zone)).AddDays(-1);
        for (int i = 0; i <= 8; i++)
        {
            DateOnly day = first.AddDays(i);
            if ((schedule.Kind == EScheduleKind.Daily || schedule.Days!.Contains(day.DayOfWeek)) && ToUtc(day.ToDateTime(time), zone) is var next && next > afterUtc)
            {
                return next;
            }
        }

        return null;
    }

    /// <summary>"Every 6 hours", "Daily at 03:30", "Every Monday and Friday at 03:30".</summary>
    public static string Describe(ScheduleConfig schedule)
    {
        if (FindProblem(schedule) is { } problem)
        {
            return problem;
        }

        if (schedule.Kind == EScheduleKind.Interval)
        {
            int minutes = (int)Every(schedule).TotalMinutes;
            string[] parts = [..Count(minutes / 60, "hour"), ..Count(minutes % 60, "minute")];
            return $"Every {(parts.Length == 1 && parts[0].StartsWith("1 ") ? parts[0][2..] : string.Join(" and ", parts))}";
        }

        TryParseTime(schedule.Time, out TimeOnly time);
        string at = time.ToString("HH:mm", CultureInfo.InvariantCulture);
        // Monday first.
        List<string> days = (schedule.Days ?? []).Distinct().OrderBy(day => ((int)day + 6) % 7).Select(day => day.ToString()).ToList();
        return schedule.Kind == EScheduleKind.Daily || days.Count == 7 ? $"Daily at {at}"
            : $"Every {(days.Count == 1 ? days[0] : $"{string.Join(", ", days.Take(days.Count - 1))} and {days[^1]}")} at {at}";

        static string[] Count(int number, string unit) => number == 0 ? [] : [$"{number} {unit}{(number == 1 ? "" : "s")}"];
    }

    /// <summary>Only the fields its kind uses, for the config file.</summary>
    /// <exception cref="Main.Core.Common.ApiException">It cannot be used.</exception>
    public static ScheduleConfig Clean(ScheduleConfig? schedule)
    {
        if ((schedule == null ? "Choose when." : FindProblem(schedule)) is { } problem)
        {
            throw Common.ApiException.BadRequest(problem);
        }

        if (schedule!.Kind == EScheduleKind.Interval)
        {
            return new ScheduleConfig { Kind = schedule.Kind, Hours = schedule.Hours is > 0 ? schedule.Hours : null, Minutes = schedule.Minutes is > 0 ? schedule.Minutes : null };
        }

        TryParseTime(schedule.Time, out TimeOnly time);
        return new ScheduleConfig
        {
            Kind = schedule.Kind,
            Time = time.ToString("HH:mm", CultureInfo.InvariantCulture),
            Days = schedule.Kind == EScheduleKind.Weekly ? schedule.Days!.Distinct().OrderBy(day => ((int)day + 6) % 7).ToList() : null,
        };
    }

    private static TimeSpan Every(ScheduleConfig schedule) => TimeSpan.FromMinutes((schedule.Hours ?? 0) * 60.0 + (schedule.Minutes ?? 0));

    private static bool TryParseTime(string? text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text?.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    private static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        for (int i = 0; i < MaxGapMinutes && zone.IsInvalidTime(local); i++)
        {
            local = local.AddMinutes(1);
        }

        TimeSpan offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return DateTime.SpecifyKind(local - offset, DateTimeKind.Utc);
    }
}
