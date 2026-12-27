namespace Main.Core.Common;

/// <summary>
/// Where things live. Defaults hang off the repo root; DCX_OPS_CONFIG and DCX_OPS_DATA move the config file and the
/// data folder (used by the tests and to run a second instance next to a normal one, together with DCX_OPS_PORT).
/// </summary>
public sealed class AppPaths
{
    public const int DefaultPort = 20700;
    private const string RootMarker = "config/example.config.json";

    public AppPaths(IConfiguration configuration)
    {
        RepoRoot = FindRepoRoot();
        ConfigFile = Expand(configuration["DCX_OPS_CONFIG"] ?? Path.Combine(RepoRoot, "config", "local.config.json"));
        DataDir = Expand(configuration["DCX_OPS_DATA"] ?? Path.Combine(RepoRoot, ".data"));
        WebRoot = Path.Combine(RepoRoot, "dcx-ops-web", "Src", "Main", "wwwroot");
    }

    public string RepoRoot { get; }
    public string ConfigFile { get; }
    public string ExampleConfigFile => Path.Combine(RepoRoot, "config", "example.config.json");

    /// <summary>Runtime files of the app. A feature that stores something uses its own sub folder.</summary>
    public string DataDir { get; }

    public string JobsDir => Path.Combine(DataDir, "jobs");
    public string WebRoot { get; }

    /// <summary>Expands a leading "~" and makes the path absolute. A relative path is taken from <paramref name="basePath"/>.</summary>
    public static string Expand(string path, string? basePath = null)
    {
        if (path == "~" || path.StartsWith("~/") || path.StartsWith("~\\"))
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.GetFullPath(Path.Combine(home, path[1..].TrimStart('/', '\\')));
        }

        return basePath == null ? Path.GetFullPath(path) : Path.GetFullPath(path, Expand(basePath));
    }

    private static string FindRepoRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (DirectoryInfo? dir = new(start); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, RootMarker)))
                {
                    return dir.FullName;
                }
            }
        }

        throw new InvalidOperationException($"DCX Ops must run from inside its repo ({RootMarker} was not found in any parent folder).");
    }
}
