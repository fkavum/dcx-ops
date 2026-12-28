using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;

namespace Main.Features.Repos;

/// <summary>Reads the repositories that are under the projects root now, and puts them into the config.</summary>
public sealed class RepoDetector(IConfigStore configStore, RepoInspector inspector, IToolResolver tools)
{
    /// <summary>How deep below the projects root; it does not look inside repositories.</summary>
    private const int Depth = 3;

    /// <summary>A branch people stay on. Another one that happens to be checked out is somebody's work of the day.</summary>
    private static readonly string[] LastingBranches = ["main", "master", "dev", "develop"];

    private static readonly string[] Skipped = ["node_modules", "bin", "obj", "Library"];

    public async Task<FoundRepos> FindAsync()
    {
        AppConfig config = configStore.Config;
        tools.Require("git");
        string root = ConfigPaths.LocalRoot(config);
        if (!Directory.Exists(root))
        {
            throw ApiException.Conflict($"There is no folder {root}. Set the projects root first.");
        }

        List<string> folders = Search(new DirectoryInfo(root), Depth).Select(folder => Path.GetRelativePath(root, folder).Replace('\\', '/'))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        Dictionary<string, HashSet<string>> users = folders.ToDictionary(folder => folder, folder => UsersOf(config, root, folder));
        FoundRepo[] repos = await Task.WhenAll(folders.Select(folder => DescribeAsync(config, root, folder, users[folder])));

        Dictionary<string, IReadOnlyList<string>> shared = config.Projects.ToDictionary(
            project => project.Id,
            project => (IReadOnlyList<string>)repos.Where(repo => repo.Problem == null && repo.Project != null && repo.Project != project.Id && users[repo.Folder].Contains(project.Id))
                .Select(repo => repo.Folder).ToList());
        return new FoundRepos(repos, shared);
    }

    /// <summary>Lists the chosen ones where they belong. What is in the config but not on this PC stays.</summary>
    public async Task SaveAsync(SaveReposRequest request)
    {
        FoundRepos found = await FindAsync();
        List<(FoundRepo Repo, string Project)> chosen = request.Repos.Select(choice =>
        {
            FoundRepo repo = found.Repos.FirstOrDefault(repo => repo.Folder == choice.Folder)
                             ?? throw ApiException.NotFound($"There is no repository {choice.Folder} any more. Read the folders again.");
            return repo.Problem == null ? (repo, choice.Project) : throw ApiException.BadRequest($"{repo.Folder}: {repo.Problem}.");
        }).ToList();
        AppConfig config = configStore.Config;
        if (chosen.FirstOrDefault(item => item.Project != "" && config.FindProject(item.Project) == null) is { Repo: not null } unknown)
        {
            throw ApiException.NotFound($"No project \"{unknown.Project}\" in the config.");
        }

        configStore.Edit(files =>
        {
            // Per owner, "" for general, an object with only the two lists this is about.
            Dictionary<string, JsonObject> owners = config.Projects.ToDictionary(project => project.Id, project =>
            {
                string text = files.GetProject(project.Id);
                return new JsonObject { ["repos"] = ConfigText.GetSection(text, "repos"), ["sharedRepos"] = ConfigText.GetSection(text, "sharedRepos") };
            });
            JsonObject general = owners[""] = ConfigText.GetSection(files.Main, "general") as JsonObject ?? new JsonObject();
            Dictionary<string, string> before = owners.ToDictionary(item => item.Key, item => item.Value.ToJsonString());

            foreach ((FoundRepo repo, string project) in chosen)
            {
                JsonObject? entry = null;
                foreach ((string id, JsonObject owner) in owners)
                {
                    JsonObject? old = (owner["repos"] as JsonArray)?.OfType<JsonObject>()
                        .FirstOrDefault(item => item["folder"] is { } folder && RepoInspector.SameFolder(folder.GetValue<string>(), repo.Folder));
                    if (old != null)
                    {
                        entry ??= old;
                        if (id != project)
                        {
                            ((JsonArray)owner["repos"]!).Remove(old);
                        }
                    }
                }

                if (entry == null || entry.Parent == null)
                {
                    entry ??= new JsonObject { ["folder"] = repo.Folder };
                    Child(owners[project], "repos").Add(entry);
                }

                entry["url"] = repo.Url;
                entry["submodules"] = repo.Submodules;
                if (repo.Branch != null)
                {
                    entry["branch"] = repo.Branch;
                }
            }

            // Only additions: a project may need a repository that none of its paths lead to.
            HashSet<string> listed = owners.Values.SelectMany(owner => owner["repos"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(item => RepoFolder.Normalize(item["folder"]?.GetValue<string>() ?? "")).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach ((string id, IReadOnlyList<string> folders) in found.Shared)
            {
                List<string> own = (owners[id]["repos"] as JsonArray ?? []).OfType<JsonObject>().Select(item => item["folder"]?.GetValue<string>() ?? "").ToList();
                List<string> have = (owners[id]["sharedRepos"] as JsonArray ?? []).Select(item => item!.GetValue<string>()).ToList();
                foreach (string folder in folders.Where(folder => listed.Contains(folder) && !own.Concat(have).Any(other => RepoInspector.SameFolder(other, folder))))
                {
                    Child(owners[id], "sharedRepos").Add((JsonNode)folder);
                }
            }

            foreach ((string id, JsonObject owner) in owners.Where(item => item.Value.ToJsonString() != before[item.Key]))
            {
                if (id == "")
                {
                    files.Main = ConfigText.SetSection(files.Main, "general", general);
                    continue;
                }

                foreach (string list in new[] { "repos", "sharedRepos" })
                {
                    if (owner[list] is { } value)
                    {
                        files.SetProject(id, ConfigText.SetSection(files.GetProject(id), list, value));
                    }
                }
            }
        });

        static JsonArray Child(JsonObject owner, string name)
        {
            if (owner[name] is not JsonArray array)
            {
                owner[name] = array = [];
            }

            return array;
        }
    }

    private static IEnumerable<string> Search(DirectoryInfo folder, int depth)
    {
        List<DirectoryInfo> children;
        try
        {
            children = folder.EnumerateDirectories().Where(child => child.Name[0] != '.' && !Skipped.Contains(child.Name)
                                                                    && (child.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden)) == 0).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return children.SelectMany(child => RepoInspector.IsRepository(child.FullName) ? [child.FullName] : depth > 1 ? Search(child, depth - 1) : []);
    }

    private async Task<FoundRepo> DescribeAsync(AppConfig config, string root, string folder, HashSet<string> users)
    {
        string path = Path.Combine(root, folder);
        (ProjectConfig? project, RepoConfig? listed) = config.AllRepos().FirstOrDefault(entry => RepoInspector.SameFolder(entry.Repo.Folder, folder));
        string? owner = listed != null ? project?.Id ?? "" : GuessOwner(config, root, path, users);
        if (File.Exists(Path.Combine(path, ".git")))
        {
            return Unusable("a second working copy (git worktree) of another folder; clone the first one and add it again there");
        }

        string? url = await inspector.OriginAsync(path);
        if (url == null)
        {
            return Unusable("it has no remote called origin, so there is nothing to clone it from");
        }

        bool submodules = File.Exists(Path.Combine(path, ".gitmodules"));
        bool same = listed != null && listed.Url.Trim() == url && listed.Submodules == submodules;
        return new FoundRepo(folder, url, await ChooseBranchAsync(path, listed?.Branch), submodules, owner,
            listed == null ? EFoundState.New : same ? EFoundState.Same : EFoundState.Changed, listed?.Url, null);

        FoundRepo Unusable(string problem) => new(folder, null, null, false, owner, EFoundState.Unusable, listed?.Url, problem);
    }

    /// <summary>What the config says, else the branch it is on when that is a lasting one, else the default branch of the server.</summary>
    private async Task<string?> ChooseBranchAsync(string path, string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        HashSet<string> remote = (await inspector.GitAsync(path, "for-each-ref", "--format=%(refname)", "refs/remotes/origin"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(name => name.Trim()["refs/remotes/origin/".Length..]).ToHashSet();
        string current = await inspector.GitAsync(path, "symbolic-ref", "--short", "-q", "HEAD");
        if (LastingBranches.Contains(current) && remote.Contains(current))
        {
            return current;
        }

        string head = await inspector.GitAsync(path, "symbolic-ref", "-q", "refs/remotes/origin/HEAD");
        return head.Length > 0 ? head["refs/remotes/origin/".Length..]
            : LastingBranches.FirstOrDefault(remote.Contains) ?? (remote.Contains(current) ? current : null);
    }

    private static string? GuessOwner(AppConfig config, string root, string path, HashSet<string> users)
    {
        if (!string.IsNullOrWhiteSpace(config.General.RootPath) && IsSameOrInside(ConfigPaths.For(config, null, null).Root!, path))
        {
            return "";
        }

        // A project that is spread over the projects root has the root itself as its folder, which says nothing.
        ProjectConfig? around = config.Projects.FirstOrDefault(project => ConfigPaths.For(config, project, null).Root is { } own && !IsSameOrInside(root, own)
                                                                          && (IsSameOrInside(path, own) || IsSameOrInside(own, path)));
        return around?.Id ?? (users.Count == 1 ? users.First() : users.Count > 1 ? "" : null);
    }

    /// <summary>Ids of the projects with a script or log file in this folder ("" for General).</summary>
    private static HashSet<string> UsersOf(AppConfig config, string root, string folder)
    {
        string path = Path.Combine(root, folder);
        HashSet<string> users = config.Projects.Where(project => Leads(project,
            [
                ..PathsOf(project.Scripts),
                ..project.Services.SelectMany(service => service.Local.LogSources).Where(source => source.Type == ELogSourceType.File).Select(source => source.Path),
            ])).Select(project => project.Id).ToHashSet();
        if (Leads(null, PathsOf(config.General.Scripts)))
        {
            users.Add("");
        }

        return users;

        IEnumerable<string?> PathsOf(List<ScriptConfig> scripts) => scripts.Where(script => config.IsLocalHost(script.Host)).SelectMany(script => new[] { script.Path, script.WorkingDirectory });

        bool Leads(ProjectConfig? project, IEnumerable<string?> paths)
        {
            ConfigPaths from = ConfigPaths.For(config, project, null);
            return paths.Any(item => !string.IsNullOrEmpty(item) && IsSameOrInside(from.Resolve(item), path));
        }
    }

    private static bool IsSameOrInside(string path, string folder) =>
        (Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar).StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
