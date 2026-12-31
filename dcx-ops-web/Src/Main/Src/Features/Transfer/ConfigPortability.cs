using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Main.Core.Config;

namespace Main.Features.Transfer;

/// <summary>What of a config belongs to one PC only, and how the rest is brought to another one, with another system or not.</summary>
public static partial class ConfigPortability
{
    [GeneratedRegex(@"^(/|\\\\|[A-Za-z]:[\\/])")]
    private static partial Regex AbsolutePath();

    // An argument may be "--dir=/opt/x"; "/" alone, or "a/b", is no path of a PC.
    [GeneratedRegex(@"(^|=)(/[^/\s]+/|\\\\|[A-Za-z]:[\\/])")]
    private static partial Regex AbsoluteInText();

    [GeneratedRegex(@"^(/Users/[^/]+|/home/[^/]+|/root|[A-Za-z]:[\\/]Users[\\/][^\\/]+)(?=$|[\\/])", RegexOptions.IgnoreCase)]
    private static partial Regex HomeFolder();

    /// <summary>On any system, whatever this one is.</summary>
    public static bool IsAbsolute(string? path) => path != null && AbsolutePath().IsMatch(path.Trim());

    /// <summary>Everything of this PC that is an absolute path. Paths on other hosts stay right wherever the app runs.</summary>
    public static IReadOnlyList<ReviewItem> FindAbsolute(AppConfig config)
    {
        List<ReviewItem> found = [];
        const string note = "absolute path: right only where the other PC has the same folder";
        Check("general/rootPath", config.General.RootPath);
        Scripts("general", config.General.Scripts);
        foreach (ProjectConfig project in config.Projects)
        {
            string where = $"projects/{project.Id}";
            Check($"{where}/rootPath", project.RootPath);
            Scripts(where, project.Scripts, project);
            foreach ((string id, ChoiceListConfig list) in project.Lists)
            {
                found.AddRange(list.Choices.Where(text => AbsoluteInText().IsMatch(text)).Select(text => new ReviewItem($"{where}/lists/{id}", text, note)));
            }

            foreach (ServiceConfig service in project.Services)
            {
                string serviceWhere = $"{where}/services/{service.Name}";
                foreach (LogSourceConfig source in service.Environments.Where(place => project.FindEnvironment(place.Environment) is { } environment && IsHere(environment))
                             .SelectMany(place => place.LogSources).Where(source => source.Type == ELogSourceType.File))
                {
                    Check($"{serviceWhere}/{source.Name}", source.Path);
                }

                foreach (ServiceStartConfig start in service.Start)
                {
                    Run($"{serviceWhere}/start/{start.Mode}", start.Compose, start.Command);
                }

                Run($"{serviceWhere}/stop", service.Stop?.Compose, service.Stop?.Command);
            }

            Run($"{where}/stop", null, project.Stop?.Command);
        }

        return found;

        void Check(string where, string? path)
        {
            if (IsAbsolute(path))
            {
                found.Add(new ReviewItem(where, path!, note));
            }
        }

        bool IsHere(EnvironmentConfig environment) => environment.IsLocal || (!string.IsNullOrEmpty(environment.Host) && config.IsLocalHost(environment.Host));

        void Run(string where, ComposeConfig? compose, CommandConfig? command)
        {
            Check($"{where}/workingDirectory", compose?.WorkingDirectory ?? command?.WorkingDirectory);
            compose?.Files.ForEach(file => Check($"{where}/files", file));
            Check($"{where}/envFile", compose?.EnvFile);
            Check($"{where}/program", command?.Program);
        }

        void Scripts(string where, List<ScriptConfig> scripts, ProjectConfig? project = null)
        {
            foreach (ScriptConfig script in scripts.Where(script => string.IsNullOrEmpty(script.Environment) ? config.IsLocalHost(script.Host) : project?.FindEnvironment(script.Environment) is { } environment && IsHere(environment)))
            {
                string scriptWhere = $"{where}/scripts/{script.Id}";
                Check($"{scriptWhere}/path", script.Path);
                Check($"{scriptWhere}/windowsPath", script.WindowsPath);
                Check($"{scriptWhere}/workingDirectory", script.WorkingDirectory);
                foreach (ScriptArgConfig arg in script.Args)
                {
                    foreach (string text in new[] { arg.Format, arg.Default }.Concat(arg.Choices).OfType<string>().Where(text => AbsoluteInText().IsMatch(text)))
                    {
                        found.Add(new ReviewItem($"{scriptWhere}/args/{arg.Name}", text, note));
                    }
                }

                // Its values may be passwords, so only the name.
                found.AddRange(script.Env.Where(item => AbsoluteInText().IsMatch(item.Value)).Select(item => new ReviewItem($"{scriptWhere}/env/{item.Key}", "", note)));
            }
        }
    }

    /// <summary>The same place below the home folder; what is somewhere else on the other PC says nothing about this one.</summary>
    public static string SuggestProjectsRoot(string exported, bool isWindows)
    {
        string root = exported.Trim();
        string below = root.StartsWith('~') ? root[1..] : HomeFolder().Match(root) is { Success: true } home ? root[home.Length..] : "/projects";
        below = string.Join(isWindows ? '\\' : '/', below.Split('/', '\\').Where(part => part.Length > 0));
        return below.Length == 0 ? "~" : (isWindows ? "~\\" : "~/") + below;
    }

    /// <summary>
    /// The config for this PC: its own projects root and ssh folder, separators that work here, and of the program paths only
    /// the ones that exist here.
    /// </summary>
    /// <param name="exported">With the definitions of the projects in it, see <see cref="ExportFile.Assemble"/>. Is not changed.</param>
    /// <param name="ownTools">The "tools" of this PC so far; they win.</param>
    /// <param name="defaultSshDir">What applies when the config says nothing.</param>
    public static JsonObject Adapt(
        JsonObject exported, string projectsRoot, string sshDir, string defaultSshDir, JsonObject? ownTools, bool isWindows, Func<string, bool> fileExists, List<ReviewItem> review)
    {
        var config = (JsonObject)exported.DeepClone();
        config["projectsRoot"] = projectsRoot;

        if (config["ssh"] is JsonObject || sshDir != defaultSshDir)
        {
            JsonObject ssh = config["ssh"] as JsonObject ?? [];
            if (ssh.Parent == null)
            {
                config["ssh"] = ssh;
            }

            if (ssh["dir"] != null || sshDir != defaultSshDir)
            {
                ssh["dir"] = sshDir;
            }
        }

        AdaptTools(config, ownTools, fileExists, review);
        if (!isWindows)
        {
            UseForwardSlashes(config);
        }

        return config;
    }

    private static void AdaptTools(JsonObject config, JsonObject? ownTools, Func<string, bool> fileExists, List<ReviewItem> review)
    {
        JsonObject? exported = config["tools"] as JsonObject;
        if (exported == null && ownTools is not { Count: > 0 })
        {
            return;
        }

        JsonObject tools = [];
        foreach ((string name, JsonNode? value) in exported ?? [])
        {
            string path = value?.GetValue<string>() ?? "";
            if (path.Length == 0 || ownTools?.ContainsKey(name) == true)
            {
                continue;
            }

            if (fileExists(path))
            {
                tools[name] = path;
            }
            else
            {
                review.Add(new ReviewItem($"tools/{name}", path, "left out: this program path does not exist on this PC. Only needed when the app does not find the tool by itself"));
            }
        }

        foreach ((string name, JsonNode? value) in ownTools ?? [])
        {
            tools[name] = value?.DeepClone();
        }

        if (!JsonNode.DeepEquals(exported, tools))
        {
            config["tools"] = tools;
        }
    }

    /// <summary>"tools\run.sh" is one strange file name outside Windows; "tools/run.sh" works everywhere.</summary>
    private static void UseForwardSlashes(JsonObject config)
    {
        HashSet<string> remoteHosts = Items(config["hosts"]).Where(host => !string.Equals(Text(host["kind"]), "local", StringComparison.OrdinalIgnoreCase))
            .Select(host => Text(host["name"]) ?? "").ToHashSet();
        foreach (JsonObject owner in Items(config["projects"]).Append(config["general"] as JsonObject).OfType<JsonObject>())
        {
            HashSet<string> remote = Items(owner["environments"]).Where(environment => !IsLocalName(Text(environment["name"])) && !IsLocalName(Text(environment["host"])) && !IsLocal(environment))
                .Select(environment => Text(environment["name"]) ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            Fix(owner, "rootPath");
            Fix(owner, "file");
            foreach (JsonObject script in Items(owner["scripts"]).Where(script => IsLocal(script) && !remote.Contains(Text(script["environment"]) ?? "")))
            {
                Fix(script, "path");
                Fix(script, "workingDirectory");
            }

            foreach (JsonObject service in Items(owner["services"]))
            {
                foreach (JsonObject source in Items(service["environments"]).Where(place => !remote.Contains(Text(place["environment"]) ?? "")).SelectMany(place => Items(place["logSources"])))
                {
                    Fix(source, "path");
                }

                foreach (JsonObject run in Items(service["start"]).Append(service["stop"] as JsonObject).OfType<JsonObject>())
                {
                    FixRun(run);
                }
            }

            foreach (JsonObject launcher in Items(owner["modes"]).Select(mode => (mode["start"] as JsonObject)?["launcher"]).OfType<JsonObject>())
            {
                Fix(launcher, "outputFolder");
            }

            if (owner["stop"] is JsonObject stop)
            {
                FixRun(stop);
            }

            foreach (JsonObject repo in Items(owner["repos"]))
            {
                Fix(repo, "folder");
            }

            FixAll(owner["sharedRepos"]);
        }

        static bool IsLocalName(string? name) => string.Equals(name, EnvironmentConfig.LocalName, StringComparison.OrdinalIgnoreCase);

        static void FixRun(JsonObject run)
        {
            foreach (JsonObject part in new[] { run["compose"], run["command"] }.OfType<JsonObject>())
            {
                Fix(part, "workingDirectory");
                Fix(part, "envFile");
                Fix(part, "program");
                FixAll(part["files"]);
            }
        }

        static void FixAll(JsonNode? list)
        {
            for (int i = 0; i < (list as JsonArray)?.Count; i++)
            {
                if (Text(list[i]) is { } path && path.Contains('\\') && !IsAbsolute(path))
                {
                    list[i] = path.Replace('\\', '/');
                }
            }
        }

        bool IsLocal(JsonObject item) => !remoteHosts.Contains(Text(item["host"]) ?? "");

        static void Fix(JsonObject item, string name)
        {
            // "C:\x" cannot be repaired; it is in the list to look at.
            if (Text(item[name]) is { } path && path.Contains('\\') && !IsAbsolute(path))
            {
                item[name] = path.Replace('\\', '/');
            }
        }
    }

    private static IEnumerable<JsonObject> Items(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>();

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    /// <summary>As OpenSSH wants it: LF, and a last line that ends. A key that already is like this stays as it is, byte for byte.</summary>
    public static string NormalizeKeyText(string text)
    {
        text = text.ReplaceLineEndings("\n");
        return text.EndsWith('\n') ? text : text + "\n";
    }
}
