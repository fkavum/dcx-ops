using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.Config;

public enum EPathState
{
    Found,
    Missing,

    /// <summary>On another host; not looked at.</summary>
    Remote,
}

/// <param name="Project">Project id; null for General.</param>
/// <param name="Kind">"root", "script", "workingDirectory" or "log".</param>
/// <param name="Configured">As it is in the config.</param>
/// <param name="Path">Where that is. Empty when it cannot be resolved; then <paramref name="Problem"/> says why.</param>
public sealed record PathEntry(string? Project, string Kind, string Name, string Configured, string Path, EPathState State, string? Problem = null);

/// <param name="Problem">Why the projects root cannot be used; null when it can.</param>
public sealed record PathReport(string ProjectsRoot, string? Problem, IReadOnlyList<PathEntry> Entries);

/// <summary>What the paths of the config lead to, on this PC, with the projects root as it is or as it could be.</summary>
public static class PathReporter
{
    /// <summary>Null when it is an existing folder.</summary>
    public static string? FindRootProblem(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return "Enter the folder that holds your projects.";
        }

        if (root[0] != '~' && !Path.IsPathFullyQualified(root))
        {
            return $"\"{root}\" must be an absolute path, or start with ~";
        }

        string path = AppPaths.Expand(root);
        return Directory.Exists(path) ? null : File.Exists(path) ? $"{path} is a file, not a folder" : $"There is no folder {path}";
    }

    public static PathReport Create(AppConfig config)
    {
        List<PathEntry> entries = [];
        AddRoot(null, "General", config.General.RootPath);
        AddScripts(null, config.General.Scripts);
        foreach (ProjectConfig project in config.Projects)
        {
            AddRoot(project, project.Name, project.RootPath);
            AddScripts(project, project.Scripts);
            foreach (ServiceConfig service in project.Services)
            {
                foreach (ServiceEnvironmentConfig place in service.Environments)
                {
                    foreach (LogSourceConfig source in place.LogSources.Where(source => source.Type == ELogSourceType.File && !string.IsNullOrEmpty(source.Path)))
                    {
                        // The file itself may not be there yet today; its folder is what the config has to get right.
                        Add(project, () => project.FindEnvironment(place.Environment) is { } environment ? config.HostOf(environment)
                                : throw ApiException.BadRequest($"There is no environment \"{place.Environment}\" in this project."),
                            "log", $"{service.Name} / {place.Environment} / {source.Name}", source.Path!, path => Directory.Exists(FolderOfPattern(path)));
                    }
                }
            }
        }

        string root = ConfigPaths.LocalRoot(config);
        return new PathReport(root, string.IsNullOrWhiteSpace(config.ProjectsRoot) ? "Not set: paths start at the home folder." : FindRootProblem(config.ProjectsRoot.Trim()), entries);

        void AddRoot(ProjectConfig? project, string name, string configured)
        {
            string path = ConfigPaths.For(config, project, null).Root!;
            entries.Add(new PathEntry(project?.Id, "root", name, configured, path, Directory.Exists(path) ? EPathState.Found : EPathState.Missing));
        }

        void AddScripts(ProjectConfig? project, List<ScriptConfig> scripts)
        {
            foreach (ScriptConfig script in scripts)
            {
                bool useTwin = OperatingSystem.IsWindows() && string.IsNullOrEmpty(script.Host) && string.IsNullOrEmpty(script.Environment) && !string.IsNullOrEmpty(script.WindowsPath);
                string? Host() => config.HostOf(project, script);
                Add(project, Host, "script", script.Name, useTwin ? script.WindowsPath! : script.Path, File.Exists);
                if (!string.IsNullOrEmpty(script.WorkingDirectory))
                {
                    Add(project, Host, "workingDirectory", script.Name, script.WorkingDirectory, Directory.Exists);
                }
            }
        }

        void Add(ProjectConfig? project, Func<string?> getHost, string kind, string name, string configured, Func<string, bool> exists)
        {
            try
            {
                string? host = getHost();
                ConfigPaths paths = ConfigPaths.For(config, project, host);
                string path = paths.Resolve(configured);
                EPathState state = paths.IsRemote ? EPathState.Remote : exists(path) ? EPathState.Found : EPathState.Missing;
                entries.Add(new PathEntry(project?.Id, kind, name, configured, paths.IsRemote ? $"{host}:{path}" : path, state));
            }
            catch (ApiException e)
            {
                entries.Add(new PathEntry(project?.Id, kind, name, configured, "", EPathState.Missing, e.Message));
            }
        }
    }

    /// <summary>The part before the first segment with a glob or date.</summary>
    private static string FolderOfPattern(string pattern)
    {
        int glob = pattern.IndexOfAny(['*', '?', '%']);
        return Path.GetDirectoryName(glob < 0 ? pattern : pattern[..glob] + "x")!;
    }
}
