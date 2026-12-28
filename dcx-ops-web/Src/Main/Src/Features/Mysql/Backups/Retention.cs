using System.Globalization;
using Main.Core.Config;

namespace Main.Features.Mysql.Backups;

/// <summary>
/// Which backups of one database, in one place, are too many. Only arithmetic on a list; what may be in that list is up to <see cref="BackupOwner"/>.
/// A backup stays when any rule keeps it, the newest one stays always, and without a rule all do.
/// </summary>
public static class Retention
{
    /// <summary>Later than now by more than this: a clock was wrong. Such a backup is left alone, and does not count, or it would push out the real ones.</summary>
    public static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    public static bool HasRules(BackupConfig rules) => (rules.KeepLast ?? rules.KeepDays ?? rules.KeepWeeks ?? rules.KeepMonths) != null;

    /// <param name="zone">For what a week and a month is; a week begins on Monday.</param>
    /// <returns>Oldest first.</returns>
    public static IReadOnlyList<StoredDump> FindOld(BackupConfig rules, IEnumerable<StoredDump> backups, DateTime nowUtc, TimeZoneInfo zone)
    {
        if (!HasRules(rules) || rules.FindProblem() != null)
        {
            return [];
        }

        List<StoredDump> sorted = backups.Where(backup => backup.TakenAt <= nowUtc + ClockTolerance).OrderByDescending(backup => backup.TakenAt).ThenByDescending(backup => backup.File, StringComparer.Ordinal).ToList();
        HashSet<string> kept = [..sorted.Take(Math.Max(1, rules.KeepLast ?? 1)).Select(backup => backup.File)];
        if (rules.KeepDays is { } days)
        {
            kept.UnionWith(sorted.Where(backup => backup.TakenAt >= nowUtc.AddDays(-days)).Select(backup => backup.File));
        }

        DateOnly today = DayOf(nowUtc);
        KeepLastOfEach(MondayOf, rules.KeepWeeks, count => MondayOf(today).AddDays(-7 * (count - 1)));
        KeepLastOfEach(FirstOf, rules.KeepMonths, count => FirstOf(today).AddMonths(-(count - 1)));
        return sorted.Where(backup => !kept.Contains(backup.File)).Reverse().ToList();

        DateOnly DayOf(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone));

        void KeepLastOfEach(Func<DateOnly, DateOnly> periodOf, int? count, Func<int, DateOnly> firstOf)
        {
            if (count is { } number)
            {
                DateOnly first = firstOf(number);
                kept.UnionWith(sorted.GroupBy(backup => periodOf(DayOf(backup.TakenAt))).Where(period => period.Key >= first).Select(period => period.First().File));
            }
        }
    }

    /// <summary>"Keeps the last 14 backups, those of the last 30 days, and the last one of each week for 8 weeks."</summary>
    public static string Describe(BackupConfig rules)
    {
        if (rules.FindProblem() is { } problem)
        {
            return problem;
        }

        List<string> parts = [];
        if (rules.KeepLast is { } last)
        {
            parts.Add(last == 1 ? "the last backup" : $"the last {Text(last)} backups");
        }

        if (rules.KeepDays is { } days)
        {
            parts.Add(days == 1 ? "those of the last 24 hours" : $"those of the last {Text(days)} days");
        }

        if (rules.KeepWeeks is { } weeks)
        {
            parts.Add($"the last one of each week for {(weeks == 1 ? "this week" : $"{Text(weeks)} weeks")}");
        }

        if (rules.KeepMonths is { } months)
        {
            parts.Add($"the last one of each month for {(months == 1 ? "this month" : $"{Text(months)} months")}");
        }

        return parts.Count switch
        {
            0 => "Keeps every backup: nothing is removed.",
            1 => $"Keeps {parts[0]}. Older ones are removed, but never the newest.",
            _ => $"Keeps {string.Join(", ", parts.Take(parts.Count - 1))} and {parts[^1]}. What none of these rules keeps is removed, but never the newest.",
        };

        static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);
    }

    private static DateOnly MondayOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
    private static DateOnly FirstOf(DateOnly day) => new(day.Year, day.Month, 1);
}
