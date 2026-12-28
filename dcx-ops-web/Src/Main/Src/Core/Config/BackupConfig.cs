using System.Text.Json.Serialization;

namespace Main.Core.Config;

/// <summary>
/// "backup" of a MySQL target: dumps that the app makes by itself, and how long they are kept. Everything about its meaning, and the checks, is in
/// Features/Mysql/Backups.
/// </summary>
public sealed class BackupConfig
{
    private ScheduleConfig _schedule = ScheduleConfig.DailyAt("03:30");

    public bool Enabled { get; set; }

    public ScheduleConfig Schedule
    {
        get => _schedule;
        set => _schedule = value ?? ScheduleConfig.DailyAt("03:30"); // a null written by hand
    }

    /// <summary>Which databases; each is a dump of its own. Empty: the target's own one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Databases { get; set; }

    /// <summary>All on the server but MySQL's own, also those that are added later. <see cref="Databases"/> does not count then.</summary>
    public bool AllDatabases { get; set; }

    /// <summary>To the bucket of the "s3" section.</summary>
    public bool Upload { get; set; }

    /// <summary>Also keep the file on this PC when it is in the bucket. Without <see cref="Upload"/> it always stays.</summary>
    public bool KeepLocal { get; set; }

    // ---- What is removed after a run that went well. A backup stays when any of the rules keeps it; without any rule all stay.

    /// <summary>The newest ones.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? KeepLast { get; set; }

    /// <summary>Those that are not older than this.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? KeepDays { get; set; }

    /// <summary>The last one of each week, for this many weeks; this week is the first.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? KeepWeeks { get; set; }

    /// <summary>The last one of each month, for this many months; this month is the first.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? KeepMonths { get; set; }

    /// <summary>Dumps made by hand follow the rules too. Otherwise they are neither counted nor removed.</summary>
    public bool IncludeManual { get; set; }

    // ----

    /// <summary>Messages when it fails, is skipped again and again, or is overdue, and when it works again. Null: off.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NotifyConfig? Notify { get; set; }

    /// <summary>Also a message for each run that went well.</summary>
    public bool NotifySuccess { get; set; }

    /// <summary>Runs in a row that are skipped because the host is offline, before there is a message. Null: 3.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? NotifyAfterSkips { get; set; }

    /// <summary>Hours without a good backup, after which it is overdue. Null: twice the time between two runs.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? OverdueHours { get; set; }

    /// <summary>Written when the target is renamed: its backups from before stay its own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? FormerNames { get; set; }

    /// <summary>What a rule may say at most.</summary>
    public const int MaxKeep = 10_000;

    /// <summary>Null when it can be used.</summary>
    public string? FindProblem() => Scheduling.ScheduleTimes.FindProblem(Schedule)
        ?? (new[] { KeepLast, KeepDays, KeepWeeks, KeepMonths }.Any(number => number is < 1 or > MaxKeep) ? $"What is kept must be a number from 1 to {MaxKeep}, or left empty." : null)
        ?? (NotifyAfterSkips is < 1 or > 1000 ? "The number of skipped runs must be from 1 to 1000." : null)
        ?? (OverdueHours is < 1 or > MaxKeep ? $"The hours until it is overdue must be from 1 to {MaxKeep}." : null);
}
