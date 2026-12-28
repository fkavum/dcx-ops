using System.Text.Json.Serialization;

namespace Main.Core.Config;

public enum EScheduleKind
{
    /// <summary>Again and again, <see cref="ScheduleConfig.Hours"/> and <see cref="ScheduleConfig.Minutes"/> after the last time.</summary>
    Interval,

    /// <summary>At <see cref="ScheduleConfig.Time"/>.</summary>
    Daily,

    /// <summary>At <see cref="ScheduleConfig.Time"/> on <see cref="ScheduleConfig.Days"/>.</summary>
    Weekly,
}

/// <summary>
/// When something is done by itself; the same everywhere in the config: { "kind": "interval", "hours": 6 }, { "kind": "daily", "time": "03:30" },
/// { "kind": "weekly", "days": ["monday"], "time": "03:30" }. Times are those of this PC. See Core/Scheduling/ScheduleTimes.
/// </summary>
public sealed class ScheduleConfig
{
    public EScheduleKind Kind { get; set; }

    /// <summary>For an interval; added to <see cref="Minutes"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Hours { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Minutes { get; set; }

    /// <summary>"HH:mm", for daily and weekly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Time { get; set; }

    /// <summary>"monday" to "sunday", for weekly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DayOfWeek>? Days { get; set; }

    public static ScheduleConfig EveryMinutes(int minutes) => new() { Kind = EScheduleKind.Interval, Minutes = minutes };
    public static ScheduleConfig EveryHours(int hours) => new() { Kind = EScheduleKind.Interval, Hours = hours };
    public static ScheduleConfig DailyAt(string time) => new() { Kind = EScheduleKind.Daily, Time = time };
    public static ScheduleConfig WeeklyOn(string time, params DayOfWeek[] days) => new() { Kind = EScheduleKind.Weekly, Time = time, Days = [..days] };
}
