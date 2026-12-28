namespace Main.Core.Config;

public enum EIssueSeverity
{
    /// <summary>Wrong in itself. A change that brings one in is refused.</summary>
    Error,

    /// <summary>
    /// Names something that is not there: a host this PC does not have, an environment that was removed. Loads, because a definition can come
    /// from another PC; a change that brings one in is refused.
    /// </summary>
    Reference,

    /// <summary>Works, or is about to: only shown.</summary>
    Warning,
}

/// <summary>Something in the definition of a project.</summary>
/// <param name="Path">The field in its file, as "services[0].environments[1].ports[0]"; empty for the project itself.</param>
/// <param name="Where">The same for people: "services/web/local/ports".</param>
public sealed record ConfigIssue(EIssueSeverity Severity, string Path, string Where, string Message)
{
    public override string ToString() => Where.Length == 0 ? Message : $"{Where}: {Message}";
}
