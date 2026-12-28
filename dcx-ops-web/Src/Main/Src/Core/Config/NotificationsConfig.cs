using System.Text.Json.Serialization;

namespace Main.Core.Config;

/// <summary>Where messages of the app go to. Belongs to this PC.</summary>
public sealed class NotificationsConfig
{
    public List<NotificationChannelConfig> Channels { get; set; } = [];

    /// <summary>When the status checks lead to a message.</summary>
    public StatusRulesConfig Status { get; set; } = new();

    public NotificationChannelConfig? FindChannel(string? name) => Channels.FirstOrDefault(channel => channel.Name == name);
}

/// <summary>For every item with "notify": what has to happen before a message is sent.</summary>
public sealed class StatusRulesConfig
{
    /// <summary>Checks in a row that must fail before something counts as down.</summary>
    public int Failures { get; set; } = 2;

    /// <summary>Hours between the reminders while it is still down. 0: none.</summary>
    public int ReminderHours { get; set; } = 6;

    /// <summary>A message when a certificate has this many days left; one for each number.</summary>
    public List<int> CertificateDays { get; set; } = [14, 7, 1];

    /// <summary>Null when it can be used.</summary>
    public string? FindProblem() =>
        Failures is < 1 or > 20 ? "The number of failed checks must be between 1 and 20."
        : ReminderHours is < 0 or > 24 * 30 ? "The hours between reminders must be between 0, for none, and 720."
        : CertificateDays.Count > 10 || CertificateDays.Any(days => days is < 0 or > 365) ? "Give at most 10 numbers of days for certificates, each between 0 and 365."
        : null;
}

public enum EChannelType
{
    /// <summary>A bot writes into a chat: <see cref="NotificationChannelConfig.BotToken"/> and <see cref="NotificationChannelConfig.ChatId"/>.</summary>
    Telegram,

    /// <summary>A webhook of a channel: <see cref="NotificationChannelConfig.WebhookUrl"/>.</summary>
    Discord,
}

public sealed class NotificationChannelConfig
{
    /// <summary>Unique. <see cref="NotifyConfig.Channels"/> refers to it.</summary>
    public string Name { get; set; } = "";

    public EChannelType Type { get; set; }

    /// <summary>False: nothing is sent there.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>For telegram, from @BotFather.</summary>
    [Secret] public string? BotToken { get; set; }

    /// <summary>For telegram: a number, negative for a group, or "@name" of a public channel.</summary>
    public string? ChatId { get; set; }

    /// <summary>For discord. Whoever has it can write there, so it is a secret.</summary>
    [Secret] public string? WebhookUrl { get; set; }
}

/// <summary>
/// "notify" of anything that can send messages; the same everywhere in the config: { "enabled": true } or { "enabled": true, "channels": ["Phone"] }.
/// Not there: off.
/// </summary>
public sealed class NotifyConfig
{
    public bool Enabled { get; set; }

    /// <summary>Names of <see cref="NotificationsConfig.Channels"/>. None: all that are on, also those added later.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Channels { get; set; }

    /// <summary>As it goes into a file: null when it is off and names no channel.</summary>
    public static NotifyConfig? Clean(NotifyConfig? notify)
    {
        List<string> channels = (notify?.Channels ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToList();
        return notify == null || (!notify.Enabled && channels.Count == 0) ? null : new NotifyConfig { Enabled = notify.Enabled, Channels = channels.Count == 0 ? null : channels };
    }
}

/// <summary>The checks of the status pages, which run whether or not a page is open.</summary>
public sealed class StatusChecksConfig
{
    public ScheduleConfig Schedule { get; set; } = ScheduleConfig.EveryMinutes(5);
}
