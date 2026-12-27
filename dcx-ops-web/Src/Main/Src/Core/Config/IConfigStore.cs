namespace Main.Core.Config;

public enum EConfigStatus
{
    Ok,

    /// <summary>There is no local.config.json yet.</summary>
    Missing,

    /// <summary>The file exists but cannot be read; see Error.</summary>
    Invalid,
}

/// <param name="Config">Never null: an empty config when the status is not Ok.</param>
/// <param name="Warnings">Things that load but will not work: broken references, duplicates, left-over placeholders.</param>
public sealed record ConfigSnapshot(EConfigStatus Status, AppConfig Config, string? Error, IReadOnlyList<string> Warnings);

public interface IConfigStore
{
    /// <summary>
    /// The config as it is on disk now: re-read when the file changed, so do not keep it across requests.
    /// It holds the real secrets; never return it from a controller.
    /// </summary>
    ConfigSnapshot Current { get; }

    AppConfig Config => Current.Config;

    /// <summary>
    /// Changes the config file: <paramref name="edit"/> gets its text ("{}" without a file) and returns the new one, see
    /// <see cref="ConfigText"/>. Written only when the result loads and <paramref name="check"/> does not throw; a backup of
    /// the old file is kept. The new config is in use at once.
    /// </summary>
    /// <exception cref="Main.Core.Common.ApiException">The file on disk, or the result, is not a usable config.</exception>
    AppConfig Update(Func<string, string> edit, Action<AppConfig>? check = null);
}
