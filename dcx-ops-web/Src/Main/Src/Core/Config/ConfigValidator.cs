using System.Text.Json;
using Main.Core.Scheduling;

namespace Main.Core.Config;

/// <summary>The config cannot be used at all (as opposed to a warning).</summary>
public sealed class ConfigException(string message) : Exception(message);

public static class ConfigValidator
{
    public const string Placeholder = "CHANGE_ME";

    /// <summary>What belongs to this PC; for the projects see <see cref="ProjectValidator"/>.</summary>
    /// <param name="json">The text of the main file.</param>
    public static IReadOnlyList<string> Validate(AppConfig config, string json)
    {
        List<string> warnings = [];

        // Everything is looked up by these names, so an empty or repeated one is an error, not a warning.
        ProjectValidator.RequireUnique("hosts", config.Hosts.Select(host => host.Name));
        ProjectValidator.RequireUnique("mysqlTargets", config.MysqlTargets.Select(target => target.Name));
        ProjectValidator.RequireUnique("notifications/channels", config.Notifications?.Channels.Select(channel => channel.Name) ?? []);
        ProjectValidator.RequireUnique("projects", config.Projects.Select(project => project.Id));

        if (config.Projects.FirstOrDefault(project => !ProjectValidator.ProjectIdPattern().IsMatch(project.Id)) is { } unusable)
        {
            throw new ConfigException($"projects/{unusable.Id}: an id may only hold lowercase letters, digits and dashes");
        }

        // Relative to what? The app's working folder would be a different one per way of starting it.
        if (!string.IsNullOrWhiteSpace(config.ProjectsRoot) && !IsAbsoluteHere(config.ProjectsRoot.Trim()))
        {
            warnings.Add($"projectsRoot: \"{config.ProjectsRoot}\" must be an absolute path, or start with ~");
        }

        foreach (HostConfig host in config.Hosts.Where(host => !string.IsNullOrEmpty(host.ProjectsRoot) && !ConfigPaths.IsAbsoluteOnHost(host.ProjectsRoot)))
        {
            warnings.Add($"hosts/{host.Name}: projectsRoot \"{host.ProjectsRoot}\" must start with / or ~/");
        }

        warnings.AddRange(config.Hosts.Select(host => (host.Name, Problem: HostConfig.FindLabelProblem(host.Label))).Where(item => item.Problem != null)
            .Select(item => $"hosts/{item.Name}: {item.Problem}"));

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

            if (target.Backup?.FindProblem() is { } backupProblem)
            {
                warnings.Add($"mysqlTargets/{target.Name}/backup: {backupProblem}");
            }
        }

        foreach ((string where, NotifyConfig? notify) in config.Hosts.Select(host => ($"hosts/{host.Name}", host.Notify))
                     .Concat(config.MysqlTargets.Select(target => ($"mysqlTargets/{target.Name}", target.Notify)))
                     .Concat(config.MysqlTargets.Select(target => ($"mysqlTargets/{target.Name}/backup", target.Backup?.Notify))).Append(("s3", config.S3?.Notify)))
        {
            warnings.AddRange(FindUnknownChannels(config, notify).Select(name => $"{where}/notify: there is no notification channel \"{name}\""));
        }

        if (ScheduleTimes.FindProblem(config.StatusChecks.Schedule) is { } problem)
        {
            warnings.Add($"statusChecks/schedule: {problem}");
        }

        if (config.Notifications?.Status.FindProblem() is { } rules)
        {
            warnings.Add($"notifications/status: {rules} The defaults are used.");
        }

        if (config.JobHistory.FindProblem() is { } history)
        {
            warnings.Add($"jobHistory: {history} The defaults are used.");
        }

        DatabaseViewerConfig viewer = config.DatabaseViewer;
        if (viewer.PageSize < 1 || viewer.MaxRows < viewer.PageSize || viewer.TimeoutSeconds < 1)
        {
            warnings.Add("databaseViewer: pageSize and timeoutSeconds must be at least 1, and maxRows at least pageSize");
        }

        ProjectValidator.RequireUniqueScripts(config.General.Scripts, "general/");
        warnings.AddRange(ProjectValidator.ValidateGeneral(config).Select(issue => $"general/{issue}"));
        warnings.AddRange(FindPlaceholders(json, ""));
        return warnings;

        void CheckHost(string? host, string where)
        {
            if (!string.IsNullOrEmpty(host) && config.FindHost(host) == null)
            {
                warnings.Add($"{where}: host \"{host}\" is not in hosts");
            }
        }
    }

    /// <summary>For every "notify": names that are not among the channels of this PC.</summary>
    public static IEnumerable<string> FindUnknownChannels(AppConfig config, NotifyConfig? notify) =>
        (notify?.Channels ?? []).Where(name => config.Notifications?.FindChannel(name) == null);

    /// <param name="path">What to put in front: "projects/my-app".</param>
    public static IReadOnlyList<string> FindPlaceholders(string json, string path)
    {
        List<string> warnings = [];
        using JsonDocument document = JsonDocument.Parse(
            json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        Search(document.RootElement, path);
        return warnings;

        void Search(JsonElement element, string path)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        Search(property.Value, path.Length == 0 ? property.Name : $"{path}/{property.Name}");
                    }

                    break;
                case JsonValueKind.Array:
                    int index = 0;
                    foreach (JsonElement item in element.EnumerateArray())
                    {
                        Search(item, $"{path}/{Label(item, index++)}");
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
            foreach (string key in new[] { "id", "name", "environment", "mode", "folder" })
            {
                if (item.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String)
                {
                    return value.GetString()!;
                }
            }
        }

        return index.ToString();
    }
}
