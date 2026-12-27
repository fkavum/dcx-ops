using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Transfer;

public enum EOs
{
    MacOs,
    Windows,
    Linux,
}

/// <summary>One file with everything another PC needs. It is plain JSON, with the real passwords and keys.</summary>
public sealed record ExportFile
{
    public const string FormatName = "dcx-ops-export";

    /// <summary>Raised when an older app could not read the file correctly. New optional fields do not need it.</summary>
    public const int CurrentVersion = 1;

    public string Format { get; init; } = "";
    public int Version { get; init; }
    public DateTime ExportedAt { get; init; }
    public string AppVersion { get; init; } = "";
    public ExportSource Source { get; init; } = new(EOs.MacOs, "", "", "");

    /// <summary>The config file as it is, with fields this version does not know; only comments are lost.</summary>
    public JsonObject Config { get; init; } = [];

    public ExportedSsh Ssh { get; init; } = new(null, [], "", null);

    public static EOs ThisOs => OperatingSystem.IsWindows() ? EOs.Windows : OperatingSystem.IsMacOS() ? EOs.MacOs : EOs.Linux;
    public static string ThisAppVersion => typeof(ExportFile).Assembly.GetName().Version?.ToString(3) ?? "";
    public static string OsDescription => RuntimeInformation.OSDescription;

    public string ToJson() => JsonSerializer.Serialize(this, AppJson.Indented) + "\n";

    /// <exception cref="ApiException">It is something else, or from a newer version.</exception>
    public static ExportFile Parse(string text)
    {
        text = WithoutForeignEnds(text);
        RequireJson(text);
        ExportFile? file;
        try
        {
            file = JsonSerializer.Deserialize<ExportFile>(text, AppJson.Options);
        }
        catch (JsonException e)
        {
            throw ApiException.BadRequest($"This is not a DCX Ops export: the value{PositionOf(e, text)} is of another kind than expected.");
        }

        if (file?.Format != FormatName)
        {
            throw ApiException.BadRequest("This is not a DCX Ops export. It is made on General / Settings, Export.");
        }

        return file.Version is > 0 and <= CurrentVersion && file.Config != null && file.Ssh is { Keys: not null } && file.Source != null
            ? file
            : throw ApiException.BadRequest(file.Version > CurrentVersion
                ? $"This export was made by a newer DCX Ops (file version {file.Version}, this one reads up to {CurrentVersion}). Update DCX Ops on this PC."
                : "This DCX Ops export is damaged: parts of it are missing.");
    }

    /// <summary>
    /// A byte order mark, or the special spaces that come along when text is copied from a page. Those in front become ordinary
    /// spaces, so that a line and column in a message are right for the text the user sees.
    /// </summary>
    private static string WithoutForeignEnds(string text)
    {
        text = text.TrimEnd().TrimEnd('\uFEFF', '\u200B').TrimEnd();
        int start = 0;
        while (start < text.Length && (char.IsWhiteSpace(text[start]) || text[start] is '\uFEFF' or '\u200B'))
        {
            start++;
        }

        return string.Concat(text[..start].Select(c => c is '\r' or '\n' ? c : ' ')) + text[start..];
    }

    /// <summary>Says where the text is damaged. Never what is there: it could be part of a key or a password.</summary>
    private static void RequireJson(string text)
    {
        if (text.Length == 0)
        {
            throw ApiException.BadRequest("There is no text. Paste the whole export.");
        }

        try
        {
            using JsonDocument _ = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException e)
        {
            throw ApiException.BadRequest(IsCutOff(text)
                ? $"The JSON is not complete: it ends too early, at line {text.Count(c => c == '\n') + 1}. Copy the export again, from the first {{ to the last }}."
                : $"The JSON is damaged{PositionOf(e, text)}. Copy the export again, without changing it.");
        }
    }

    /// <summary>Everything that is there is right, only the rest is missing.</summary>
    private static bool IsCutOff(string text)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), isFinalBlock: false,
            new JsonReaderState(new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }));
        try
        {
            while (reader.Read())
            {
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string PositionOf(JsonException e, string text)
    {
        if (e.LineNumber is not { } line || e.BytePositionInLine is not { } position)
        {
            return "";
        }

        // Counted from 1, and in characters, as editors do.
        byte[] bytes = Encoding.UTF8.GetBytes(text.Split('\n').ElementAtOrDefault((int)line) ?? "");
        return $" at line {line + 1}, column {Encoding.UTF8.GetCharCount(bytes, 0, (int)Math.Min(position, bytes.Length)) + 1}";
    }

    public static string FingerprintOf(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

/// <summary>For information: nothing of it is used as a path on the other PC, except to suggest one.</summary>
public sealed record ExportSource(EOs Os, string OsDescription, string Computer, string ProjectsRoot);

/// <param name="DefaultKey">The one in effect, also when the config does not name it.</param>
/// <param name="Alias">Null when there is no terminal alias.</param>
public sealed record ExportedSsh(string? DefaultKey, IReadOnlyList<ExportedKey> Keys, string KnownHosts, ExportedAlias? Alias);

public sealed record ExportedKey(string Name, string PrivateKey, string PublicKey);

/// <param name="WithCopy">The ones for scp and sftp too.</param>
/// <param name="Shells">Where it was; on another system others may be used.</param>
public sealed record ExportedAlias(string Name, bool WithCopy, IReadOnlyList<EAliasShell> Shells);
