using System.Text.Json;
using System.Text.RegularExpressions;

namespace Main.Core.Config;

/// <summary>The config cannot be used at all (as opposed to a warning).</summary>
public sealed class ConfigException(string message) : Exception(message);

public static partial class ConfigValidator
{
    public const string Placeholder = "CHANGE_ME";

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex ProjectIdPattern();

    public static IReadOnlyList<string> Validate(AppConfig config, string json)
    {
        List<string> warnings = [];

        // Everything is looked up by these names, so an empty or repeated one is an error, not a warning.
        RequireUnique("hosts", config.Hosts.Select(host => host.Name));
        RequireUnique("mysqlTargets", config.MysqlTargets.Select(target => target.Name));
        RequireUnique("projects", config.Projects.Select(project => project.Id));

        // Relative to what? The app's working folder would be a different one per way of starting it.
        if (!string.IsNullOrWhiteSpace(config.ProjectsRoot) && !IsAbsoluteHere(config.ProjectsRoot.Trim()))
        {
            warnings.Add($"projectsRoot: \"{config.ProjectsRoot}\" must be an absolute path, or start with ~");
        }

        foreach (HostConfig host in config.Hosts.Where(host => !string.IsNullOrEmpty(host.ProjectsRoot) && !ConfigPaths.IsAbsoluteOnHost(host.ProjectsRoot)))
        {
            warnings.Add($"hosts/{host.Name}: projectsRoot \"{host.ProjectsRoot}\" must start with / or ~/");
        }

        foreach (MysqlTargetConfig target in config.MysqlTargets)
        {
            CheckHost(target.Host, $"mysqlTargets/{target.Name}");
            if (!string.IsNullOrWhiteSpace(target.Server) && !target.Server.Trim().All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            {
                warnings.Add($"mysqlTargets/{target.Name}: server \"{target.Server}\" may only hold letters, digits, '.', '_' and '-'");
            }

            if (target.Mode == EMysqlMode.Container && string.IsNullOrEmpty(target.Container))
            {
                warnings.Add($"mysqlTargets/{target.Name}: mode is container but no container is set");
            }
        }

        DatabaseViewerConfig viewer = config.DatabaseViewer;
        if (viewer.PageSize < 1 || viewer.MaxRows < viewer.PageSize || viewer.TimeoutSeconds < 1)
        {
            warnings.Add("databaseViewer: pageSize and timeoutSeconds must be at least 1, and maxRows at least pageSize");
        }

        foreach (ProjectConfig project in config.Projects)
        {
            string where = $"projects/{project.Id}";
            if (!ProjectIdPattern().IsMatch(project.Id))
            {
                throw new ConfigException($"{where}: an id may only hold lowercase letters, digits and dashes");
            }

            RequireUnique($"{where}/services", project.Services.Select(service => service.Name));

            foreach (ServiceConfig service in project.Services)
            {
                RequireUnique($"{where}/services/{service.Name}/logSources", service.LogSources.Select(source => source.Name));
                foreach (LogSourceConfig source in service.LogSources)
                {
                    string sourceWhere = $"{where}/services/{service.Name}/{source.Name}";
                    CheckHost(source.Host, sourceWhere);
                    if (string.IsNullOrEmpty(source.Type == ELogSourceType.Docker ? source.Container : source.Path))
                    {
                        warnings.Add($"{sourceWhere}: {(source.Type == ELogSourceType.Docker ? "container" : "path")} is not set");
                    }
                    else if (source.Type == ELogSourceType.File)
                    {
                        CheckRemotePath(source.Host, source.Path, sourceWhere);
                    }
                }
            }

            CheckScripts(where, project.Scripts);

            RequireUnique($"{where}/environments", project.Environments.Select(environment => environment.Name));
            foreach (EnvironmentConfig environment in project.Environments)
            {
                string environmentWhere = $"{where}/environments/{environment.Name}";
                RequireUnique(environmentWhere, environment.Endpoints.Select(endpoint => endpoint.Name));
                warnings.AddRange(environment.Endpoints
                    .Where(endpoint => string.IsNullOrEmpty(endpoint.Kind == EEndpointKind.Http ? endpoint.Url : endpoint.Address))
                    .Select(endpoint => $"{environmentWhere}/{endpoint.Name}: {(endpoint.Kind == EEndpointKind.Http ? "url" : "address")} is not set"));
            }

            foreach (string name in project.Databases.Where(name => config.FindMysqlTarget(name) == null))
            {
                warnings.Add($"{where}: database \"{name}\" is not in mysqlTargets");
            }
        }

        CheckScripts("general", config.General.Scripts);
        CheckRepos();

        using JsonDocument document = JsonDocument.Parse(
            json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        FindPlaceholders(document.RootElement, "");
        return warnings;

        void CheckRepos()
        {
            Dictionary<string, string> folders = new(StringComparer.OrdinalIgnoreCase);
            foreach ((ProjectConfig? project, RepoConfig repo) in config.AllRepos())
            {
                string where = project == null ? "general/repos" : $"projects/{project.Id}/repos";
                if (RepoFolder.FindProblem(repo.Folder) is { } problem)
                {
                    warnings.Add($"{where}: {problem}");
                }
                else if (!folders.TryAdd(RepoFolder.Normalize(repo.Folder), where))
                {
                    warnings.Add($"{where}: \"{repo.Folder}\" is also in {folders[RepoFolder.Normalize(repo.Folder)]}. List a repository once, and name it in \"sharedRepos\" of the others");
                }

                if (string.IsNullOrWhiteSpace(repo.Url))
                {
                    warnings.Add($"{where}/{repo.Folder}: url is not set");
                }
            }

            foreach (ProjectConfig project in config.Projects)
            {
                warnings.AddRange(project.SharedRepos.Where(folder => !folders.ContainsKey(RepoFolder.Normalize(folder)))
                    .Select(folder => $"projects/{project.Id}/sharedRepos: \"{folder}\" is not the folder of any repository in the config"));
            }
        }

        void CheckHost(string? host, string where)
        {
            if (!string.IsNullOrEmpty(host) && config.FindHost(host) == null)
            {
                warnings.Add($"{where}: host \"{host}\" is not in hosts");
            }
        }

        void CheckRemotePath(string? host, string? path, string where)
        {
            if (config.FindHost(host) is { } found && !config.IsLocalHost(host) && string.IsNullOrEmpty(found.ProjectsRoot)
                && !string.IsNullOrEmpty(path) && !ConfigPaths.IsAbsoluteOnHost(path))
            {
                warnings.Add($"{where}: \"{path}\" is relative, but host \"{host}\" has no projectsRoot");
            }
        }

        void CheckScripts(string where, List<ScriptConfig> scripts)
        {
            RequireUnique($"{where}/scripts", scripts.Select(script => script.Id));
            foreach (ScriptConfig script in scripts)
            {
                CheckHost(script.Host, $"{where}/scripts/{script.Id}");
                CheckRemotePath(script.Host, script.Path, $"{where}/scripts/{script.Id}");
                CheckRemotePath(script.Host, script.WorkingDirectory, $"{where}/scripts/{script.Id}/workingDirectory");
                RequireUnique($"{where}/scripts/{script.Id}/args", script.Args.Select(arg => arg.Name));
            }
        }

        void FindPlaceholders(JsonElement element, string path)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        FindPlaceholders(property.Value, path.Length == 0 ? property.Name : $"{path}/{property.Name}");
                    }

                    break;
                case JsonValueKind.Array:
                    int index = 0;
                    foreach (JsonElement item in element.EnumerateArray())
                    {
                        FindPlaceholders(item, $"{path}/{Label(item, index++)}");
                    }

                    break;
                case JsonValueKind.String when element.GetString()!.Contains(Placeholder):
                    warnings.Add($"{path}: still a {Placeholder} placeholder");
                    break;
            }
        }
    }

    private static bool IsAbsoluteHere(string path) => path[0] == '~' || Path.IsPathFullyQualified(path);

    internal static string Label(JsonElement item, int index)
    {
        if (item.ValueKind == JsonValueKind.Object)
        {
            foreach (string key in new[] { "id", "name" })
            {
                if (item.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String)
                {
                    return value.GetString()!;
                }
            }
        }

        return index.ToString();
    }

    private static void RequireUnique(string where, IEnumerable<string> names)
    {
        HashSet<string> seen = [];
        foreach (string name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ConfigException($"{where}: an entry has no name/id");
            }

            if (!seen.Add(name))
            {
                throw new ConfigException($"{where}: \"{name}\" is used twice");
            }
        }
    }
}
