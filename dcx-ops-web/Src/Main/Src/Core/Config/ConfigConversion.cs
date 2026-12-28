using System.Text.Json.Nodes;

namespace Main.Core.Config;

/// <summary>What a converted project holds, to compare with what it was.</summary>
/// <param name="EnvironmentsAdded">"local" when it was not listed, and one for each host that only a log source named.</param>
public sealed record ConvertedProject(
    string Id, int Environments, IReadOnlyList<string> EnvironmentsAdded, int Services, int LogSources, int Endpoints, int Scripts, int Arguments, int Repos, int Databases, IReadOnlyList<string> Notes);

/// <param name="Backup">Folder with the files as they were; null while nothing is written.</param>
public sealed record ConversionReport(DateTime At, string? Backup, IReadOnlyList<ConvertedProject> Projects, IReadOnlyList<string> Notes);

/// <summary>
/// Earlier versions kept everything in one file. This takes the projects out of it and brings them into the present model: the host of a log
/// source becomes an environment, and the scripts with a role become modes that run them. Works on the JSON, so fields it does not know stay. A
/// project that is in the present model already is only moved. Only what the old file says is used: how a launcher is called was never in it, so
/// such a mode runs its script as it is until that is filled in. Nothing is written here.
/// </summary>
public static class ConfigConversion
{
    /// <param name="Main">The text of the main file, with an entry {"id"} in place of each definition.</param>
    /// <param name="Projects">Definitions by id.</param>
    public sealed record Result(string Main, IReadOnlyDictionary<string, JsonObject> Projects, ConversionReport Report);

    /// <summary>One entry of "projects" that holds the definition itself, not only where it is.</summary>
    private static bool IsDefinition(JsonObject entry, Func<string, bool> hasFile) => entry["file"] == null
        && (new[] { "name", "rootPath", "services", "scripts", "environments", "modes", "repos", "sharedRepos" }.Any(entry.ContainsKey)
            || (entry.ContainsKey("databases") && !hasFile(Text(entry["id"]) ?? ""))); // an earlier version that still runs may add this to an entry

    /// <param name="hasFile">Whether there is a definition for an id in the config folder.</param>
    public static bool IsNeeded(string main, Func<string, bool> hasFile) =>
        Items(ConfigText.GetSection(main, "projects")).Any(entry => IsDefinition(entry, hasFile)) || Items((ConfigText.GetSection(main, "general") as JsonObject)?["scripts"]).Any(script => script.ContainsKey("role"));

    /// <param name="hasFile">As for <see cref="IsNeeded"/>. An entry with nothing but an id was a project without anything, unless there is one.</param>
    public static Result Convert(string main, Func<string, bool> hasFile, DateTime now)
    {
        List<JsonObject> hosts = Items(ConfigText.GetSection(main, "hosts")).ToList();
        HashSet<string> localHosts = hosts.Where(host => Is(host["kind"], "local")).Select(host => Text(host["name"]) ?? "").ToHashSet();
        List<string> remoteHosts = hosts.Where(host => Text(host["kind"]) is null || Is(host["kind"], "remote")).Select(host => Text(host["name"]) ?? "").ToList();

        Dictionary<string, JsonObject> projects = [];
        List<ConvertedProject> converted = [];
        List<string> notes = [];
        if (ConfigText.GetSection(main, "projects") is JsonArray entries)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i] is JsonObject entry && Text(entry["id"]) is { Length: > 0 } id && !projects.ContainsKey(id)
                    && (IsDefinition(entry, hasFile) || (entry["file"] == null && !hasFile(id))))
                {
                    var project = (JsonObject)entry.DeepClone();
                    converted.Add(ConvertProject(id, project, localHosts, remoteHosts));
                    projects[id] = project;
                    entries[i] = new JsonObject { ["id"] = id };
                }
            }

            if (projects.Count > 0)
            {
                main = ConfigText.SetSection(main, "projects", entries);
            }
        }

        if (ConfigText.GetSection(main, "general") is JsonObject general && Items(general["scripts"]).Any(script => script.ContainsKey("role")))
        {
            ReplaceRoles(general);
            main = ConfigText.SetSection(main, "general", general);
            notes.Add("general: \"role\" of the scripts became their group");
        }

        // The environment of a target was that of the host's name. Now it is said, so that a host may be called anything.
        if (projects.Count > 0 && ConfigText.GetSection(main, "mysqlTargets") is JsonArray targets)
        {
            List<string> named = [];
            foreach (JsonObject target in Items(targets).Where(target => string.IsNullOrWhiteSpace(Text(target["environment"]))))
            {
                if (Text(target["host"]) is { Length: > 0 } host && !localHosts.Contains(host))
                {
                    target["environment"] = projects.Values.Where(project => (project["databases"] as JsonArray ?? []).Any(name => Text(name) == Text(target["name"])))
                        .SelectMany(project => Items(project["environments"])).Where(environment => Text(environment["host"]) == host).Select(environment => Text(environment["name"])).FirstOrDefault() ?? host;
                    named.Add(Text(target["name"]) ?? "");
                }
            }

            if (named.Count > 0)
            {
                main = ConfigText.SetSection(main, "mysqlTargets", targets);
                notes.Add($"mysqlTargets: the environment is now written down for {string.Join(", ", named)}");
            }
        }

        return new Result(main, projects, new ConversionReport(now, null, converted, notes));
    }

    private static ConvertedProject ConvertProject(string id, JsonObject project, HashSet<string> localHosts, List<string> remoteHosts)
    {
        List<string> notes = [];
        List<string> before = Items(project["environments"]).Select(environment => Text(environment["name"]) ?? "").ToList();
        List<JsonObject> environments = Items(project["environments"]).Select(Detached).ToList();
        foreach (JsonObject environment in environments)
        {
            string name = Text(environment["name"]) ?? "";
            bool isLocal = name.Equals(EnvironmentConfig.LocalName, StringComparison.OrdinalIgnoreCase);
            if (isLocal)
            {
                environment["name"] = EnvironmentConfig.LocalName;
            }

            environment["kind"] ??= KindOf(name);
            if (!isLocal && environment["host"] == null && remoteHosts.FirstOrDefault(host => host.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } host)
            {
                environment["host"] = host;
                notes.Add($"environment \"{name}\" runs on the host of that name");
            }
        }

        if (!environments.Any(environment => Is(environment["name"], EnvironmentConfig.LocalName)))
        {
            environments.Add(new JsonObject { ["name"] = EnvironmentConfig.LocalName, ["kind"] = "local" });
        }

        foreach (JsonObject service in Items(project["services"]))
        {
            ConvertService(service);
        }

        project["environments"] = new JsonArray(environments.OrderBy(environment => RankOf(Text(environment["kind"]))).Select(environment => (JsonNode)environment).ToArray());

        ConvertRoles(project, localHosts, notes);
        List<string> after = environments.Select(environment => Text(environment["name"]) ?? "").ToList();
        return new ConvertedProject(id, after.Count, after.Where(name => !before.Contains(name, StringComparer.OrdinalIgnoreCase)).ToList(), Items(project["services"]).Count(),
            Items(project["services"]).SelectMany(service => Items(service["environments"])).Sum(environment => Items(environment["logSources"]).Count()),
            environments.Sum(environment => Items(environment["endpoints"]).Count()), Items(project["scripts"]).Count(), Items(project["scripts"]).Sum(script => Items(script["args"]).Count()),
            Items(project["repos"]).Count(), (project["databases"] as JsonArray)?.Count ?? 0, notes);

        void ConvertService(JsonObject service)
        {
            if (service["environments"] != null)
            {
                return;
            }

            // In the order of the file, "local" first.
            var local = new JsonObject { ["environment"] = EnvironmentConfig.LocalName };
            List<JsonObject> places = [local];
            foreach (string field in new[] { "container", "ports" })
            {
                if (service[field] is { } value)
                {
                    service.Remove(field);
                    local[field] = value;
                }
            }

            foreach (JsonObject source in Items(service["logSources"]).Select(Detached))
            {
                string? host = Text(source["host"]);
                source.Remove("host");
                string environment = string.IsNullOrEmpty(host) || localHosts.Contains(host) ? EnvironmentConfig.LocalName : EnvironmentOf(host);
                JsonObject? place = places.FirstOrDefault(item => Is(item["environment"], environment));
                if (place == null)
                {
                    places.Add(place = new JsonObject { ["environment"] = environment });
                }

                if (place["logSources"] is not JsonArray sources)
                {
                    place["logSources"] = sources = [];
                }

                sources.Add(source);
            }

            service.Remove("logSources");
            service["environments"] = new JsonArray(places.Select(place => (JsonNode)place).ToArray());
        }

        // The one with the name of the host first: that is what the earlier version went by.
        string EnvironmentOf(string host)
        {
            JsonObject? found = environments.FirstOrDefault(environment => Text(environment["host"]) == host && Is(environment["name"], host))
                                ?? environments.FirstOrDefault(environment => Text(environment["host"]) == host);
            if (found == null)
            {
                environments.Add(found = new JsonObject { ["name"] = host, ["kind"] = KindOf(host), ["host"] = host });
                notes.Add($"environment \"{host}\" is new: log sources are read there");
            }

            return Text(found["name"])!;
        }
    }

    /// <summary>The scripts that started and stopped the project were known by a "role".</summary>
    private static void ConvertRoles(JsonObject project, HashSet<string> localHosts, List<string> notes)
    {
        List<JsonObject> scripts = Items(project["scripts"]).ToList();
        if (scripts.All(script => !script.ContainsKey("role")))
        {
            return;
        }

        List<JsonNode> modes = [];
        AddMode("runDocker", "docker", "In Docker", "docker");
        AddMode("runManual", "source", "From source", "process");
        if (modes.Count > 0 && project["modes"] == null)
        {
            project["modes"] = new JsonArray(modes.ToArray());
        }

        if (project["stop"] == null && Find("stop") is { } stop)
        {
            project["stop"] = new JsonObject { ["kind"] = "script", ["script"] = Text(stop["id"]) };
            notes.Add($"the script \"{Text(stop["id"])}\" stops the project");
        }

        ReplaceRoles(project);

        JsonObject? Find(string role) => scripts.FirstOrDefault(script => Is(script["role"], role) && (Text(script["host"]) is not { Length: > 0 } host || localHosts.Contains(host)));

        void AddMode(string role, string id, string name, string runsIn)
        {
            if (Find(role) is not { } script)
            {
                return;
            }

            modes.Add(new JsonObject
            {
                ["id"] = id,
                ["name"] = name,
                ["runsIn"] = runsIn,
                ["start"] = new JsonObject { ["kind"] = "script", ["script"] = Text(script["id"]) },
            });
            notes.Add($"the script \"{Text(script["id"])}\" starts the mode \"{id}\", as it is. If it is a launcher that writes one script per service, say so on Services / Edit services / Ways to start");
        }
    }

    /// <summary>A role was also the heading in the list, for a script without a group.</summary>
    private static void ReplaceRoles(JsonObject owner)
    {
        foreach (JsonObject script in Items(owner["scripts"]))
        {
            string role = (Text(script["role"]) ?? "").ToLowerInvariant();
            script.Remove("role");
            if (string.IsNullOrEmpty(Text(script["group"])) && role is not ("" or "tool"))
            {
                script["group"] = role == "sync" ? "Repos" : "Run and stop";
            }
        }
    }

    /// <summary>Only here: from now on the kind says what an environment is, not its name.</summary>
    private static string KindOf(string name) => name.ToLowerInvariant() switch
    {
        "local" => "local",
        var text when text.StartsWith("prod") => "production",
        var text when text.StartsWith("dev") => "development",
        var text when text.StartsWith("stag") => "staging",
        _ => "other",
    };

    private static int RankOf(string? kind) => kind?.ToLowerInvariant() switch { "local" => 0, "development" => 1, "staging" => 2, "production" => 3, _ => 4 };

    private static JsonObject Detached(JsonObject item) => (JsonObject)item.DeepClone();
    private static IEnumerable<JsonObject> Items(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>();
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    private static bool Is(JsonNode? node, string text) => string.Equals(Text(node), text, StringComparison.OrdinalIgnoreCase);
}
