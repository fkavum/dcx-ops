using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Main.Core.Config;

namespace Main.Features.Notifications;

/// <param name="Error">Null: it was sent.</param>
/// <param name="MayRetry">Another try later may work.</param>
/// <param name="RetryAfter">How long the provider asks to wait.</param>
public sealed record SendResult(string? Error, bool MayRetry = false, TimeSpan? RetryAfter = null)
{
    public static readonly SendResult Ok = new((string?)null);
}

/// <summary>One request to a provider, and what its answer means. Tokens are part of the addresses, so no address gets into a message or a log.</summary>
public sealed partial class ChannelSender(HttpClient http, string telegramUrl = ChannelSender.TelegramUrl)
{
    public const string TelegramUrl = "https://api.telegram.org";

    [GeneratedRegex(@"^https?://[^/\s]+/api/(v\d+/)?webhooks/\d+/[\w-]+/?\z")]
    private static partial Regex WebhookAddress();

    [GeneratedRegex(@"^(-?\d+|@\w+)\z")]
    private static partial Regex ChatIdPattern();

    [GeneratedRegex(@"^\d+:[\w-]+\z")]
    private static partial Regex TokenPattern();

    /// <summary>What is missing before anything can be sent there; null when nothing is.</summary>
    public static string? FindProblem(NotificationChannelConfig channel) => channel.Type switch
    {
        EChannelType.Telegram when string.IsNullOrWhiteSpace(channel.BotToken) => "The bot token is not set.",
        EChannelType.Telegram when !TokenPattern().IsMatch(channel.BotToken) => "This is not a bot token. It looks like 1234567890:ABC-def, and @BotFather shows it.",
        EChannelType.Telegram when string.IsNullOrWhiteSpace(channel.ChatId) => "The chat id is not set.",
        EChannelType.Telegram when !ChatIdPattern().IsMatch(channel.ChatId) => "A chat id is a number, negative for a group, or @name for a public channel.",
        EChannelType.Discord when string.IsNullOrWhiteSpace(channel.WebhookUrl) => "The webhook address is not set.",
        EChannelType.Discord when !WebhookAddress().IsMatch(channel.WebhookUrl) => "This is not a webhook address. It looks like https://discord.com/api/webhooks/<number>/<token>.",
        _ => null,
    };

    public static IReadOnlyList<MessagePart> Format(NotificationChannelConfig channel, NotificationEntry entry, AppConfig config, string appUrl) =>
        channel.Type == EChannelType.Telegram ? MessageText.ForTelegram(entry, config, appUrl) : MessageText.ForDiscord(entry, config, appUrl);

    public async Task<SendResult> SendAsync(NotificationChannelConfig channel, MessagePart part, ENotificationSeverity severity, CancellationToken cancellationToken)
    {
        if (FindProblem(channel) is { } problem)
        {
            return new SendResult(problem);
        }

        string provider = channel.Type.ToString();
        try
        {
            return channel.Type == EChannelType.Telegram ? await SendTelegramAsync(channel, part, cancellationToken) : await SendDiscordAsync(channel, part, severity, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new SendResult($"{provider} did not answer in time.", MayRetry: true);
        }
        catch (HttpRequestException e)
        {
            return new SendResult($"{provider} cannot be reached: {(e.InnerException ?? e).Message}. Check the network.", MayRetry: true);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or UriFormatException)
        {
            return new SendResult($"{provider} gave an answer that cannot be read.", MayRetry: true);
        }
    }

    private async Task<SendResult> SendTelegramAsync(NotificationChannelConfig channel, MessagePart part, CancellationToken cancellationToken)
    {
        string text = string.Join("\n", new[] { $"<b>{part.Title}</b>", part.Body, part.Footer == null ? "" : MessageText.EscapeHtml(part.Footer) }.Where(line => line.Length > 0));
        using HttpResponseMessage response = await PostAsync($"{telegramUrl}/bot{channel.BotToken}/sendMessage", new JsonObject
        {
            ["chat_id"] = channel.ChatId,
            ["text"] = text,
            ["parse_mode"] = "HTML",
            ["link_preview_options"] = new JsonObject { ["is_disabled"] = true },
        }, cancellationToken);
        JsonObject? answer = await ReadAsync(response, cancellationToken);
        if (response.IsSuccessStatusCode && answer?["ok"]?.GetValue<bool>() == true)
        {
            return SendResult.Ok;
        }

        string said = answer?["description"]?.GetValue<string>() ?? $"HTTP {(int)response.StatusCode}";
        return (int)response.StatusCode switch
        {
            // A token of the right shape that does not exist is 401, any other 404.
            401 or 404 => new SendResult($"Telegram does not know this bot token ({said}). Copy it again from @BotFather."),
            403 => new SendResult($"The bot may not write to this chat ({said}). Open the chat with the bot and press Start, or add the bot to the group."),
            400 when said.Contains("chat not found") => new SendResult(
                $"Telegram finds no chat {channel.ChatId} for this bot ({said}). Check the chat id. A bot cannot begin a conversation: write any message to it first, or add it to the group."),
            400 when answer?["parameters"]?["migrate_to_chat_id"] is { } moved => new SendResult($"The group has a new chat id: {moved}. Enter that one."),
            429 => TooMany("Telegram", answer?["parameters"]?["retry_after"]?.GetValue<double>(), response),
            >= 500 => new SendResult($"Telegram has a problem of its own ({said}).", MayRetry: true),
            _ => new SendResult($"Telegram refuses the message: {said}"),
        };
    }

    private async Task<SendResult> SendDiscordAsync(NotificationChannelConfig channel, MessagePart part, ENotificationSeverity severity, CancellationToken cancellationToken)
    {
        var embed = new JsonObject
        {
            ["title"] = part.Title,
            ["color"] = severity switch { ENotificationSeverity.Problem => 0xE03131, ENotificationSeverity.Recovered => 0x2F9E44, _ => 0x1C7ED6 },
        };
        if (part.Body.Length > 0)
        {
            embed["description"] = part.Body;
        }

        if (part.Footer != null)
        {
            embed["footer"] = new JsonObject { ["text"] = part.Footer };
        }

        // "wait": otherwise the answer comes before Discord has looked at the message.
        using HttpResponseMessage response = await PostAsync($"{channel.WebhookUrl!.TrimEnd('/')}?wait=true", new JsonObject
        {
            ["embeds"] = new JsonArray(embed),
            ["allowed_mentions"] = new JsonObject { ["parse"] = new JsonArray() },
        }, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return SendResult.Ok;
        }

        JsonObject? answer = await ReadAsync(response, cancellationToken);
        string said = answer?["message"]?.GetValue<string>() ?? $"HTTP {(int)response.StatusCode}";
        return (int)response.StatusCode switch
        {
            401 or 403 or 404 => new SendResult($"Discord does not know this webhook ({said}). It was deleted, or the address is not complete. Copy it again from the settings of the channel."),
            429 => TooMany("Discord", answer?["retry_after"]?.GetValue<double>(), response),
            >= 500 => new SendResult($"Discord has a problem of its own ({said}).", MayRetry: true),
            _ => new SendResult($"Discord refuses the message: {said}"),
        };
    }

    private static SendResult TooMany(string provider, double? seconds, HttpResponseMessage response)
    {
        TimeSpan wait = seconds is { } known ? TimeSpan.FromSeconds(known) : response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5);
        return new SendResult($"Too many messages: {provider} asks to wait {Math.Ceiling(wait.TotalSeconds):0} seconds.", MayRetry: true, wait);
    }

    private Task<HttpResponseMessage> PostAsync(string address, JsonObject body, CancellationToken cancellationToken) =>
        http.PostAsync(address, new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), cancellationToken);

    /// <summary>Null for an answer that is not JSON, e.g. of a proxy in between.</summary>
    private static async Task<JsonObject?> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string text = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
