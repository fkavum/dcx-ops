using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Main.Core.Common;
using Main.Core.Config;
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
    /// <remarks>2: the projects have files of their own. 3: parts may be left out; an older app would take that for "there is none".</remarks>
    public const int CurrentVersion = 3;

    /// <summary>What a file with nothing left out gets, so that an app from before version 3 can read it.</summary>
    public const int CompleteVersion = 2;

    public string Format { get; init; } = "";
    public int Version { get; init; }
    public DateTime ExportedAt { get; init; }
    public string AppVersion { get; init; } = "";
    public ExportSource Source { get; init; } = new(EOs.MacOs, "", "", "");

    /// <summary>
    /// The main config file as it is, with fields this version does not know; only comments are lost. In version 1 the definitions of the
    /// projects were in it, too; <see cref="Parse"/> takes them out.
    /// </summary>
    public JsonObject Config { get; init; } = [];

    /// <summary>Every definition that was on that PC, wherever it is kept.</summary>
    public IReadOnlyList<ExportedProject> Projects { get; init; } = [];

    public ExportedSsh Ssh { get; init; } = new(null, null, null, null);

    /// <summary>The <see cref="ExportPart"/>s that the user left out. A part can be missing without being in it, in a file that was edited.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Omitted { get; init; }

    /// <summary>Parts that the other PC did not have. For keys the empty list says the same.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Empty { get; init; }

    /// <summary>Other values of the config that were blanked, because they held something that was left out. Only known while exporting.</summary>
    [JsonIgnore]
    public IReadOnlyList<ReviewItem> Blanked { get; init; } = [];

    /// <summary>False: the file says nothing about keys, so the ones of this PC stay.</summary>
    [JsonIgnore]
    public bool HasKeys => Ssh.Keys != null;

    /// <summary>False: the file says nothing about S3, so the settings of this PC stay.</summary>
    [JsonIgnore]
    public bool HasS3 => Config["s3"] != null || Empty?.Contains(ExportPart.S3) == true;

    /// <summary>False: the file says nothing about notification channels, so the ones of this PC stay.</summary>
    [JsonIgnore]
    public bool HasNotifications => Config["notifications"] != null || Empty?.Contains(ExportPart.Notifications) == true;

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

        file = file with { Ssh = file.Ssh ?? new ExportedSsh(null, null, null, null) };
        return file.Version is > 0 and <= CurrentVersion && file.Config != null && file.Source != null
                                                         && file.Projects?.All(project => project is { Id.Length: > 0, Definition: not null }) == true
            ? WithoutOldParts(file)
            : throw ApiException.BadRequest(file.Version > CurrentVersion
                ? $"This export was made by a newer DCX Ops (file version {file.Version}, this one reads up to {CurrentVersion}). Update DCX Ops on this PC."
                : "This DCX Ops export is damaged: parts of it are missing.");
    }

    /// <summary>The config of an earlier version becomes one of this version, as when such a file is read from disk.</summary>
    private static ExportFile WithoutOldParts(ExportFile file)
    {
        string main = file.Config.ToJsonString();
        try
        {
            HashSet<string> own = file.Projects.Select(project => project.Id).ToHashSet();
            if (file.Version > 1 && !ConfigConversion.IsNeeded(main, own.Contains))
            {
                return file;
            }

            ConfigConversion.Result result = ConfigConversion.Convert(main, own.Contains, DateTime.UtcNow);
            return file with
            {
                Config = ExportService.ParseConfig(result.Main),
                Projects = [..file.Projects, ..result.Projects.Select(project => new ExportedProject(project.Key, project.Value))],
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw ApiException.BadRequest($"The config in this export cannot be read: {e.Message}");
        }
    }

    /// <summary>The config with the definitions in the list of projects, as it was in one file once: for comparing, and for adapting all of it.</summary>
    public static JsonObject Assemble(JsonObject main, IEnumerable<ExportedProject> projects)
    {
        var config = (JsonObject)main.DeepClone();
        if (config["projects"] is JsonArray entries)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                string? id = entries[i]?["id"]?.ToString(), file = entries[i]?["file"]?.ToString();
                if (projects.FirstOrDefault(project => project.Id == id) is { } project)
                {
                    var definition = (JsonObject)project.Definition.DeepClone();
                    definition["id"] = id;
                    if (file != null)
                    {
                        definition["file"] = file;
                    }

                    entries[i] = definition;
                }
            }
        }

        return config;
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

/// <summary>Names in <see cref="ExportFile.Omitted"/> and <see cref="ExportFile.Empty"/>.</summary>
public static class ExportPart
{
    public const string SshKeys = "sshKeys";
    public const string S3 = "s3";
    public const string Notifications = "notifications";
}

/// <summary>For information: nothing of it is used as a path on the other PC, except to suggest one.</summary>
public sealed record ExportSource(EOs Os, string OsDescription, string Computer, string ProjectsRoot);

/// <summary>Where it is kept is in the list of projects of the config.</summary>
public sealed record ExportedProject(string Id, JsonObject Definition);

/// <param name="DefaultKey">The one in effect, also when the config does not name it.</param>
/// <param name="Keys">Null: not in the file. Empty: there was none.</param>
/// <param name="KnownHosts">Null: not in the file.</param>
/// <param name="Alias">Null when there is no terminal alias.</param>
public sealed record ExportedSsh(
    string? DefaultKey, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ExportedKey>? Keys, string? KnownHosts, ExportedAlias? Alias);

public sealed record ExportedKey(string Name, string PrivateKey, string PublicKey);

/// <param name="WithCopy">The ones for scp and sftp too.</param>
/// <param name="Shells">Where it was; on another system others may be used.</param>
public sealed record ExportedAlias(string Name, bool WithCopy, IReadOnlyList<EAliasShell> Shells);
