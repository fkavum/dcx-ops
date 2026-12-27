namespace Main.Core.Processes;

/// <summary>
/// An external program the app depends on; listed on General / Settings. A feature that needs another one registers it
/// in its module: services.AddSingleton(new ToolDefinition(...)).
/// </summary>
/// <param name="VersionArgs">Arguments that print the version and exit.</param>
/// <param name="ExtraDirs">Folders to look in after PATH. May start with "~" and end in a "*" wildcard segment ("C:\X\MySQL Server *\bin").</param>
public sealed record ToolDefinition(string Name, string Purpose, string InstallHint, string[] VersionArgs, string[] ExtraDirs);

public sealed record ToolInfo(string Name, bool Found, string? Path, string? Version, string Purpose, string InstallHint);

public sealed class ToolMissingException(string name, string? hint)
    : Common.ApiException(StatusCodes.Status424FailedDependency, $"\"{name}\" was not found on this PC.{(hint == null ? "" : " " + hint)}");

public interface IToolResolver
{
    /// <summary>
    /// Absolute path of a program: config "tools" override, then PATH, then the tool's usual install folders.
    /// Works for names without a <see cref="ToolDefinition"/> too (PATH only). Null when not found.
    /// </summary>
    string? Find(string name);

    /// <summary>Like <see cref="Find"/>, but throws <see cref="ToolMissingException"/> (HTTP 424 when it reaches a controller).</summary>
    string Require(string name);

    /// <summary>Every defined tool with its path and version. Runs each tool once, so not for hot paths.</summary>
    Task<IReadOnlyList<ToolInfo>> DescribeAllAsync(CancellationToken cancellationToken = default);
}
