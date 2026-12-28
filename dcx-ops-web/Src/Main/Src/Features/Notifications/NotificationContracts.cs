using System.Text.Json.Serialization;
using Main.Core.Config;

namespace Main.Features.Notifications;

// Twin: dcx-ops-client/src/api/notifications.ts

public enum ENotificationSeverity
{
    Problem,
    Recovered,
    Info,
}

/// <summary>Something the user should hear about, whoever noticed it. Plain text everywhere: the sender escapes it for each channel.</summary>
/// <param name="Title">One line, understandable without the rest: a phone shows only this.</param>
public sealed record NotificationEvent(ENotificationSeverity Severity, string Title)
{
    public IReadOnlyList<string> Lines { get; init; } = [];

    /// <summary>Id of the project it concerns. Muting that project silences it.</summary>
    public string? Project { get; init; }

    public string? Environment { get; init; }

    /// <summary>The endpoint, host, database, log, …</summary>
    public string? Item { get; init; }

    /// <summary>Ids of the items of the status pages it is about, e.g. "host/box". Silent when all of them are muted; the lists of messages link to them.</summary>
    public IReadOnlyList<string> StatusItems { get; init; } = [];

    /// <summary>
    /// What it is about, e.g. "status/endpoint/shop/prod/api". The same key with the same severity is sent once within <see cref="RepeatAfter"/>;
    /// another severity is always sent. Null: always.
    /// </summary>
    public string? DedupKey { get; init; }

    public TimeSpan RepeatAfter { get; init; } = TimeSpan.FromHours(1);

    /// <summary>The page of the app about it: "/projects/shop/status".</summary>
    public string? Page { get; init; }

    /// <summary>Names of channels. None: all that are on.</summary>
    public IReadOnlyList<string>? Channels { get; init; }
}

public interface INotifier
{
    /// <summary>Returns at once; it is sent in the background. Never throws, whatever goes wrong: the answer and the list of sent messages tell.</summary>
    NotificationEntry Notify(NotificationEvent notification);

    /// <summary>The same with the "notify" of an entry in the config. Null: it is off there, so nothing was done.</summary>
    NotificationEntry? Notify(NotifyConfig? setting, NotificationEvent notification) =>
        setting is { Enabled: true } ? Notify(notification with { Channels = setting.Channels }) : null;

    /// <summary>Without passwords, keys and tokens, see <see cref="SecretText"/>. Title and lines of a notification go through it anyway.</summary>
    string Mask(string text);
}

public enum EDeliveryState
{
    Queued,
    Sent,
    Failed,
}

/// <summary>One notification on its way to one channel.</summary>
public sealed record NotificationDelivery(string Channel, EChannelType Type, EDeliveryState State)
{
    public int Attempts { get; init; }

    /// <summary>Why it failed, or why it is still waiting.</summary>
    public string? Error { get; init; }

    public DateTime? SentAt { get; init; }
}

public enum EMuted
{
    /// <summary>Everything was muted.</summary>
    All,

    /// <summary>Its project was.</summary>
    Project,

    /// <summary>The items it is about were.</summary>
    Item,
}

/// <summary>A line of the list of sent messages.</summary>
public sealed record NotificationEntry(string Id, DateTime Time, ENotificationSeverity Severity, string Title)
{
    public IReadOnlyList<string> Lines { get; init; } = [];
    public string? Project { get; init; }
    public string? Environment { get; init; }
    public string? Item { get; init; }
    public IReadOnlyList<string> StatusItems { get; init; } = [];
    public string? DedupKey { get; init; }
    public string? Page { get; init; }

    /// <summary>Set: nothing was sent.</summary>
    public EMuted? Muted { get; init; }

    /// <summary>Why there is no delivery at all, e.g. because no channel is set up.</summary>
    public string? Note { get; init; }

    /// <summary>How often the same came again shortly after, and was not sent.</summary>
    public int Repeats { get; init; }

    public IReadOnlyList<NotificationDelivery> Deliveries { get; init; } = [];

    [JsonIgnore]
    public bool IsOnItsWay => Deliveries.Any(delivery => delivery.State != EDeliveryState.Failed);
}

/// <param name="Until">Null: until it is ended by hand.</param>
public sealed record Mute(DateTime? Until);

/// <param name="All">Null: not everything is muted.</param>
/// <param name="Projects">By project id.</param>
/// <param name="Items">By id of the item on the status pages.</param>
public sealed record MuteState(Mute? All, IReadOnlyDictionary<string, Mute> Projects, IReadOnlyDictionary<string, Mute> Items);

/// <param name="Project">Null, and no <paramref name="Item"/>: everything.</param>
/// <param name="Minutes">Null: until it is ended.</param>
/// <param name="Item">Id of an item of the status pages; then without a project.</param>
public sealed record MuteRequest(string? Project, bool Muted, int? Minutes = null, string? Item = null);

/// <summary>A channel as the page sends it. A secret that comes back masked, or not at all, means the stored one.</summary>
public sealed record ChannelForm(string? Name, EChannelType Type, bool Enabled = true, string? BotToken = null, string? ChatId = null, string? WebhookUrl = null);

/// <param name="Original">The stored channel it belongs to; null for a new one.</param>
public sealed record ChannelRequest(string? Original, ChannelForm Form);

public sealed record ChannelTestResult(bool Ok, string Message);
