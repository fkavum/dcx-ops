using Main.Core.Common;

namespace Main.Core.Config;

/// <summary>
/// The only place where a path of the config becomes a path on a machine, so that moving the projects folder means changing
/// one value. On this PC: projectsRoot, then the project's rootPath, then the path. On another host: the host's own
/// projectsRoot, then the path. An absolute path, or one that starts with "~", is used as it is everywhere.
/// </summary>
/// <param name="ProjectsRoot">Null for a host without one.</param>
/// <param name="Root">What the relative paths of scripts and logs start from.</param>
public sealed record ConfigPaths(string? ProjectsRoot, string? Root, bool IsRemote)
{
    /// <summary>Stands for the projects root inside a script's argument or environment value.</summary>
    public const string RootToken = "{projectsRoot}";

    /// <param name="project">Null for the scripts of General.</param>
    /// <param name="host">Null or empty for this PC.</param>
    public static ConfigPaths For(AppConfig config, ProjectConfig? project, string? host)
    {
        if (!config.IsLocalHost(host))
        {
            string? remote = config.FindHost(host)?.ProjectsRoot?.TrimEnd('/');
            return string.IsNullOrEmpty(remote) ? new ConfigPaths(null, null, true) : new ConfigPaths(remote, remote, true);
        }

        string projects = LocalRoot(config);
        return new ConfigPaths(projects, AppPaths.Expand((project == null ? config.General.RootPath : project.RootPath).Trim(), projects), false);
    }

    /// <summary>The projects folder of this PC. Without one in the config: the home folder.</summary>
    public static string LocalRoot(AppConfig config) =>
        Path.TrimEndingDirectorySeparator(AppPaths.Expand(string.IsNullOrWhiteSpace(config.ProjectsRoot) ? "~" : config.ProjectsRoot.Trim()));

    /// <summary>On another host the result may start with "~/", which is the home folder there.</summary>
    /// <exception cref="ApiException">A relative path for a host that has no projectsRoot.</exception>
    public string Resolve(string path)
    {
        if (!IsRemote)
        {
            return AppPaths.Expand(path, Root);
        }

        if (IsAbsoluteOnHost(path))
        {
            return path;
        }

        return Root == null
            ? throw ApiException.BadRequest($"\"{path}\" is a relative path, and its host has no \"projectsRoot\" in the config. Set it on General / Hosts / SSH, or start the path with / or ~/.")
            : $"{Root}/{(path.StartsWith("./") ? path[2..] : path)}";
    }

    /// <summary>Fills in <see cref="RootToken"/>.</summary>
    public string ExpandToken(string text)
    {
        if (!text.Contains(RootToken))
        {
            return text;
        }

        // An argument is passed literally, so nothing on the host would expand the "~".
        return ProjectsRoot == null || ProjectsRoot.StartsWith('~')
            ? throw ApiException.BadRequest($"{RootToken} in \"{text}\" needs a \"projectsRoot\" of the host that starts with /.")
            : text.Replace(RootToken, ProjectsRoot);
    }

    public static bool IsAbsoluteOnHost(string path) => path.StartsWith('/') || path == "~" || path.StartsWith("~/");
}
