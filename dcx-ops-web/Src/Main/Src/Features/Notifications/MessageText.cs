using System.Text;
using System.Text.RegularExpressions;
using Main.Core.Config;

namespace Main.Features.Notifications;

/// <summary>One message as a provider gets it. A long notification is several.</summary>
/// <param name="Title">Escaped for the provider, like <paramref name="Body"/>.</param>
/// <param name="Footer">Plain.</param>
public sealed record MessagePart(string Title, string Body, string? Footer);

/// <summary>Turns a notification into messages: escaped for each provider, and within the length it takes.</summary>
public static partial class MessageText
{
    /// <summary>More than this is of no use on a phone; the page has the rest.</summary>
    public const int MaxText = 6000;

    public const int MaxTitle = 200;

    /// <summary>Telegram takes 4096 characters, counted without the markup. Title and address need some.</summary>
    private const int TelegramBody = 3500;

    /// <summary>Discord takes 4096 in this place, counted with the escapes: twice as many at worst.</summary>
    private const int DiscordBody = 2000;

    private const int DiscordTitle = 256;

    /// <summary>What means something anywhere, and what does at the beginning of a line.</summary>
    [GeneratedRegex(@"[\\*_~`|<\[]|(?<=^[ \t]*)[#>-]", RegexOptions.Multiline)]
    private static partial Regex DiscordMarkup();

    [GeneratedRegex(@"https?://[^\s<>]+")]
    private static partial Regex Address();

    /// <summary>One line, without what a terminal or a phone would not show.</summary>
    public static string CleanTitle(string title)
    {
        title = string.Join(' ', Clean(title).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return title.Length == 0 ? "(no title)" : title.Length <= MaxTitle ? title : Cut(title, MaxTitle - 1) + "…";
    }

    /// <summary>At most <see cref="MaxText"/> characters; a last line says what is missing.</summary>
    public static IReadOnlyList<string> CleanLines(IReadOnlyList<string> lines)
    {
        List<string> result = [];
        List<string> all = lines.SelectMany(line => Clean(line).Split('\n')).Select(line => line.TrimEnd()).ToList();
        int left = MaxText;
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].Length + 1 > left)
            {
                if (left > 100)
                {
                    result.Add(Cut(all[i], left - 1) + "…");
                    i++;
                }

                if (i < all.Count)
                {
                    result.Add($"… {all.Count - i} more {(all.Count - i == 1 ? "line" : "lines")} left out");
                }

                break;
            }

            result.Add(all[i]);
            left -= all[i].Length + 1;
        }

        return result;
    }

    public static IReadOnlyList<MessagePart> ForTelegram(NotificationEntry entry, AppConfig config, string appUrl) =>
        Build(entry, config, appUrl, TelegramBody, EscapeHtml);

    public static IReadOnlyList<MessagePart> ForDiscord(NotificationEntry entry, AppConfig config, string appUrl) =>
        Build(entry, config, appUrl, DiscordBody, EscapeDiscord).Select(part => part with { Title = part.Title.Length <= DiscordTitle ? part.Title : Cut(part.Title, DiscordTitle - 1).TrimEnd('\\') + "…" }).ToList();

    /// <summary>All that Telegram wants escaped.</summary>
    public static string EscapeHtml(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static IReadOnlyList<MessagePart> Build(NotificationEntry entry, AppConfig config, string appUrl, int maxBody, Func<string, string> escape)
    {
        string mark = entry.Severity switch { ENotificationSeverity.Problem => "🔴", ENotificationSeverity.Recovered => "🟢", _ => "🔵" };
        string about = string.Join(" · ", new[] { config.FindProject(entry.Project)?.Name ?? entry.Project, entry.Environment, entry.Item }.Where(text => !string.IsNullOrWhiteSpace(text)));
        List<string> bodies = Split([..about.Length == 0 ? Array.Empty<string>() : [about], ..entry.Lines], maxBody);
        string? footer = entry.Page == null ? null : appUrl + entry.Page;
        return bodies.Select((body, i) => new MessagePart(
            $"{mark} {escape(entry.Title)}{(bodies.Count == 1 ? "" : escape($" ({i + 1}/{bodies.Count})"))}", escape(body), i == bodies.Count - 1 ? footer : null)).ToList();
    }

    /// <summary>Between lines where that is possible. At least one, which may be empty.</summary>
    internal static List<string> Split(IReadOnlyList<string> lines, int max)
    {
        List<string> parts = [];
        var part = new StringBuilder();
        foreach (string line in lines)
        {
            string rest = line;
            while (true)
            {
                int room = max - part.Length - (part.Length == 0 ? 0 : 1);
                if (rest.Length <= room)
                {
                    part.Append(part.Length == 0 ? "" : "\n").Append(rest);
                    break;
                }

                if (part.Length > 0)
                {
                    parts.Add(part.ToString());
                    part.Clear();
                    continue;
                }

                string piece = Cut(rest, max);
                parts.Add(piece);
                rest = rest[piece.Length..];
            }
        }

        if (part.Length > 0 || parts.Count == 0)
        {
            parts.Add(part.ToString());
        }

        return parts;
    }

    /// <summary>Not within a pair of characters that are one sign.</summary>
    private static string Cut(string text, int length) => text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];

    private static string Clean(string text) => new(text.ReplaceLineEndings("\n").Where(c => c is '\n' or '\t' || !char.IsControl(c)).ToArray());

    /// <summary>A backslash in an address would become part of it.</summary>
    private static string EscapeDiscord(string text)
    {
        var result = new StringBuilder();
        int position = 0;
        foreach (Match address in Address().Matches(text))
        {
            result.Append(DiscordMarkup().Replace(text[position..address.Index], "\\$0")).Append(address.Value);
            position = address.Index + address.Length;
        }

        return result.Append(DiscordMarkup().Replace(text[position..], "\\$0")).ToString();
    }
}
