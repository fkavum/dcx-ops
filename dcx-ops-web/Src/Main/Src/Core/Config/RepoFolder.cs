namespace Main.Core.Config;

/// <summary>The "folder" of a <see cref="RepoConfig"/>: a place inside the projects root, and nowhere else.</summary>
public static class RepoFolder
{
    /// <summary>With "/" on every system, so that two ways to write a folder are equal.</summary>
    public static string Normalize(string folder) =>
        string.Join('/', folder.Trim().Split('/', '\\').Where(part => part.Length > 0 && part != "."));

    /// <summary>Null when it can be used.</summary>
    public static string? FindProblem(string folder)
    {
        string trimmed = folder.Trim();
        if (Normalize(trimmed).Length == 0)
        {
            return "a repository has no folder";
        }

        return trimmed[0] is '/' or '\\' or '~' || trimmed.Contains(':') || Normalize(trimmed).Split('/').Contains("..")
            ? $"\"{folder}\" must be a folder inside the projects root"
            : null;
    }
}
