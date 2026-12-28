namespace Main.Core.Config;

public enum EConfigStatus
{
    Ok,

    /// <summary>There is no local.config.json yet.</summary>
    Missing,

    /// <summary>The file exists but cannot be read; see Error.</summary>
    Invalid,
}

public enum EProjectLocation
{
    /// <summary>projects/&lt;id&gt;.json next to the config file: only on this PC.</summary>
    Config,

    /// <summary>A file of its own below the projects root, normally in a repository of the project: it travels with it.</summary>
    Repository,
}

public enum EProjectFileState
{
    Ok,

    /// <summary>Not where it should be, usually because its repository is not on this PC yet; the copy in the config folder is used.</summary>
    Copy,

    /// <summary>Not there, and there is no copy either. The project is not shown.</summary>
    Missing,

    /// <summary>It cannot be read; see Error. The project is not shown.</summary>
    Invalid,
}

/// <summary>Where the definition of a project is.</summary>
/// <param name="File">As in the main config file: relative to the projects root. Null for the config folder.</param>
/// <param name="Path">The file that is in use now.</param>
public sealed record ProjectFile(string Id, EProjectLocation Location, string? File, string Path, EProjectFileState State, string? Error);

/// <param name="Config">Never null: an empty config when the status is not Ok.</param>
/// <param name="Warnings">Things that load but will not work: broken references, duplicates, left-over placeholders.</param>
public sealed record ConfigSnapshot(EConfigStatus Status, AppConfig Config, string? Error, IReadOnlyList<string> Warnings)
{
    /// <summary>Every project of the main file, in its order, also those that could not be read.</summary>
    public IReadOnlyList<ProjectFile> ProjectFiles { get; init; } = [];

    /// <summary>By project id. The warnings hold them too, as text.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ConfigIssue>> Issues { get; init; } = new Dictionary<string, IReadOnlyList<ConfigIssue>>();
}

public interface IConfigStore
{
    /// <summary>
    /// The config as it is on disk now: re-read when one of its files changed, so do not keep it across requests.
    /// It holds the real secrets; never return it from a controller.
    /// </summary>
    ConfigSnapshot Current { get; }

    AppConfig Config => Current.Config;

    /// <summary>
    /// Changes the main config file: <paramref name="edit"/> gets its text ("{}" without a file) and returns the new one, see
    /// <see cref="ConfigText"/>. Written only when the result loads and <paramref name="check"/> does not throw; a backup of
    /// the old file is kept. The new config is in use at once.
    /// </summary>
    /// <exception cref="Main.Core.Common.ApiException">The file on disk, or the result, is not a usable config.</exception>
    AppConfig Update(Func<string, string> edit, Action<AppConfig>? check = null) => Edit(files => files.Main = edit(files.Main), check == null ? null : result => check(result.Config)).Config;

    /// <summary>
    /// The same for the main file and the definitions of the projects together: all of it is written, or nothing. One change at a time, and
    /// each begins with what is on disk, so two changes of different parts do not undo each other.
    /// </summary>
    /// <param name="dryRun">Everything but the writing.</param>
    ConfigSnapshot Edit(Action<ConfigDocuments> edit, Action<ConfigSnapshot>? check = null, bool dryRun = false);

    /// <summary>What was made of a config of an earlier version, the last time that happened. Null: never.</summary>
    ConversionReport? LastConversion { get; }
}
