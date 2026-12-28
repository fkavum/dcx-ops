using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.Notifications;

/// <summary>Adds, changes and removes entries of "notifications/channels".</summary>
public sealed class NotificationSettings(IConfigStore configStore, Notifier notifier)
{
    private const string Section = "notifications";

    /// <param name="original">The channel to change; null for a new one.</param>
    public void Save(string? original, ChannelForm form) => configStore.Edit(files =>
    {
        (JsonObject section, JsonArray channels) = Read(files);
        string name = (form.Name ?? "").Trim();
        if (name.Length == 0 || name.Any(char.IsControl))
        {
            throw ApiException.BadRequest("Give the channel a name, on one line.");
        }

        if (name != original && Find(channels, name) != null)
        {
            throw ApiException.Conflict($"There is already a channel \"{name}\".");
        }

        JsonObject? stored = original == null ? null : Require(channels, original);
        NotificationChannelConfig channel = Complete(name, form, original);
        if (ChannelSender.FindProblem(channel) is { } problem)
        {
            throw ApiException.BadRequest(problem);
        }

        if (stored == null)
        {
            channels.Add(stored = []);
        }

        ConfigText.Merge(stored, channel);
        files.Main = ConfigText.SetSection(files.Main, Section, section);
        if (original != null && original != name)
        {
            files.Main = ConfigText.ReplaceItems(files.Main, "channels", original, name);
            files.ChangeProjects((_, project) => ConfigText.ReplaceItems(project, "channels", original, name));
        }
    });

    public void Remove(string name) => configStore.Edit(files =>
    {
        (JsonObject section, JsonArray channels) = Read(files);
        JsonObject entry = Require(channels, name);
        // Not just taken out: a list without names means all channels.
        List<string> users = [..ConfigText.FindItems(files.Main, "channels", name)];
        files.ChangeProjects((id, project) =>
        {
            users.AddRange(ConfigText.FindItems(project, "channels", name).Select(where => $"projects/{id}/{where}"));
            return project;
        });
        if (users.Count > 0)
        {
            throw new ApiException(StatusCodes.Status409Conflict, $"The channel \"{name}\" is chosen in {string.Join(", ", users)}. Change these first, or switch the channel off.") { UsedBy = users };
        }

        channels.Remove(entry);
        files.Main = ConfigText.SetSection(files.Main, Section, section);
    });

    public void SaveRules(StatusRulesConfig rules)
    {
        rules.CertificateDays = (rules.CertificateDays ?? []).Distinct().OrderDescending().ToList();
        if (rules.FindProblem() is { } problem)
        {
            throw ApiException.BadRequest(problem);
        }

        configStore.Edit(files =>
        {
            (JsonObject section, _) = Read(files);
            JsonObject status = section["status"] as JsonObject ?? [];
            ConfigText.Merge(status, rules);
            section["status"] = status.DeepClone();
            files.Main = ConfigText.SetSection(files.Main, Section, section);
        });
    }

    public Task<ChannelTestResult> TestAsync(ChannelRequest request, CancellationToken cancellationToken) =>
        notifier.TestAsync(Complete((request.Form.Name ?? "").Trim(), request.Form, request.Original), cancellationToken);

    /// <summary>What the other type needs is not kept.</summary>
    private NotificationChannelConfig Complete(string name, ChannelForm form, string? original)
    {
        NotificationChannelConfig? stored = configStore.Config.Notifications?.FindChannel(original);
        bool isTelegram = form.Type == EChannelType.Telegram;
        return new NotificationChannelConfig
        {
            Name = name,
            Type = form.Type,
            Enabled = form.Enabled,
            BotToken = isTelegram ? SecretMask.Restore(form.BotToken, stored?.BotToken) : null,
            ChatId = isTelegram && !string.IsNullOrWhiteSpace(form.ChatId) ? form.ChatId.Trim() : null,
            WebhookUrl = isTelegram ? null : SecretMask.Restore(form.WebhookUrl, stored?.WebhookUrl),
        };
    }

    private static (JsonObject Section, JsonArray Channels) Read(ConfigDocuments files)
    {
        JsonObject section = ConfigText.GetSection(files.Main, Section) as JsonObject ?? new JsonObject();
        if (section["channels"] is not JsonArray channels)
        {
            section["channels"] = channels = [];
        }

        return (section, channels);
    }

    private static JsonObject? Find(JsonArray channels, string name) => channels.OfType<JsonObject>().FirstOrDefault(channel => channel["name"]?.GetValue<string>() == name);
    private static JsonObject Require(JsonArray channels, string name) => Find(channels, name) ?? throw ApiException.NotFound($"There is no channel \"{name}\".");
}
