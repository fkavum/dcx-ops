using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.Projects;

/// <summary>The list of projects, and where the definition of each is kept.</summary>
public sealed class ProjectCatalog(IConfigStore configStore)
{
    public IReadOnlyList<ProjectListEntry> List()
    {
        ConfigSnapshot snapshot = configStore.Current;
        return snapshot.ProjectFiles.Select(file => snapshot.Config.FindProject(file.Id) is { } project
            ? new ProjectListEntry(file.Id, project.Name, project.Description, file, Count(project), snapshot.Issues[file.Id].Count(issue => issue.Severity != EIssueSeverity.Warning))
            : new ProjectListEntry(file.Id, file.Id, null, file, null, 0)).ToList();
    }

    public static ProjectCounts Count(ProjectConfig project) => new(project.Services.Count, project.Environments.Count,
        project.Services.Sum(service => service.Environments.Sum(environment => environment.LogSources.Count)), project.Environments.Sum(environment => environment.Endpoints.Count),
        project.Scripts.Count, project.Repos.Count, project.Databases.Count);

    public ProjectAnswer Create(CreateProjectRequest request, bool validateOnly)
    {
        string id = request.Id?.Trim() ?? "";
        ConfigSnapshot result = configStore.Edit(files =>
        {
            string? file = Clean(files, request.File);
            if (request.UseExisting && id.Length == 0)
            {
                string path = files.PathOf(new ConfigDocuments.Entry("", file ?? throw ProjectEditor.Refused(new FieldError("file", "", "say where the definition is"))));
                id = FormMerger.TextOf(ReadExisting(files, path)["id"]) ?? "";
            }

            if (!ProjectValidator.ProjectIdPattern().IsMatch(id))
            {
                throw ProjectEditor.Refused(new FieldError("id", "", "an id may only hold lowercase letters, digits and dashes"));
            }

            if (files.FindEntry(id) != null)
            {
                throw ProjectEditor.Taken("id", id);
            }

            var entry = new ConfigDocuments.Entry(id, file);
            string target = files.PathOf(entry);
            files.SetEntries([..files.Entries.Select(item => (item, (string?)null)), (entry, null)]);
            if (request.UseExisting)
            {
                ReadExisting(files, target);
                return;
            }

            RequireFree(files, target);
            var project = new JsonObject { ["id"] = id, ["name"] = string.IsNullOrWhiteSpace(request.Name) ? id : request.Name.Trim() };
            if (!string.IsNullOrWhiteSpace(request.Description))
            {
                project["description"] = request.Description.Trim();
            }

            project["rootPath"] = string.IsNullOrWhiteSpace(request.RootPath) ? "." : request.RootPath.Trim();
            project["environments"] = new JsonArray(new JsonObject { ["name"] = EnvironmentConfig.LocalName, ["kind"] = "local" });
            files.Write(target, ConfigDocuments.Format(project));
        }, after => RequireReadable(after, id), validateOnly);
        return ProjectEditor.Answer(result, id, !validateOnly);
    }

    /// <summary>Takes the project out of the config. Nothing of the project itself is touched, and its definition goes to the backups.</summary>
    /// <param name="keepFile">Null: a definition in a repository stays there, for the others who use it.</param>
    /// <param name="force">Although other projects use its repositories.</param>
    public void Remove(string id, bool? keepFile, bool force, bool validateOnly) => configStore.Edit(files =>
    {
        ConfigDocuments.Entry entry = files.FindEntry(id) ?? throw ApiException.NotFound($"No project \"{id}\" in the config.");
        AppConfig config = configStore.Config;
        List<string> folders = config.FindProject(id)?.Repos.Select(repo => RepoFolder.Normalize(repo.Folder)).ToList() ?? [];
        List<string> users = config.Projects.Where(project => project.Id != id)
            .SelectMany(project => project.SharedRepos.Where(folder => folders.Contains(RepoFolder.Normalize(folder), StringComparer.OrdinalIgnoreCase)).Select(folder => $"projects/{project.Id}/sharedRepos ({folder})")).ToList();
        if (users.Count > 0 && !force)
        {
            throw new ApiException(StatusCodes.Status409Conflict,
                $"Other projects need repositories that are listed in \"{id}\": {string.Join(", ", users)}. Move these repositories to General or one of those projects first.") { UsedBy = users };
        }

        string path = files.PathOf(entry), copy = files.ConfigPathOf(id);
        files.SetEntries(files.Entries.Where(item => item.Id != id).Select(item => (item, (string?)null)));
        if (files.Exists(copy))
        {
            files.Remove(copy);
        }

        if (entry.File != null && keepFile == false && files.Exists(path))
        {
            files.Remove(path);
        }
    }, dryRun: validateOnly);

    public IReadOnlyList<ProjectListEntry> Sort(IReadOnlyList<string> order)
    {
        configStore.Edit(files =>
        {
            IReadOnlyList<ConfigDocuments.Entry> entries = files.Entries;
            if (order.Count != entries.Count || !order.ToHashSet().SetEquals(entries.Select(entry => entry.Id)))
            {
                throw ApiException.Conflict($"The order must name every project once: {string.Join(", ", entries.Select(entry => entry.Id))}. The list may have changed meanwhile.");
            }

            files.SetEntries(order.Select(id => (entries.First(entry => entry.Id == id), (string?)null)));
        });
        return List();
    }

    public ProjectAnswer Move(string id, MoveProjectRequest request, bool validateOnly)
    {
        ConfigSnapshot result = configStore.Edit(files =>
        {
            ConfigDocuments.Entry entry = files.FindEntry(id) ?? throw ApiException.NotFound($"No project \"{id}\" in the config.");
            ConfigDocuments.Entry wanted = entry with { File = Clean(files, request.File) };
            string from = files.PathInUse(entry), to = files.PathOf(wanted);
            if (from == to && entry.File == wanted.File)
            {
                return;
            }

            if (request.UseExisting)
            {
                ReadExisting(files, to);
            }
            else if (from != to)
            {
                RequireFree(files, to);
                files.Write(to, files.GetProject(id));
            }

            files.SetEntries(files.Entries.Select(item => (item.Id == id ? wanted : item, (string?)null)));

            // In the config folder nothing may stay: it would count as the copy of the new one.
            if (from != to && files.Exists(from) && (!request.KeepOld || from == files.ConfigPathOf(id)))
            {
                files.Remove(from);
            }
        }, after => RequireReadable(after, id), validateOnly);
        return ProjectEditor.Answer(result, id, !validateOnly);
    }

    /// <summary>Relative to the projects root when it is below it. A folder gets the usual file name.</summary>
    private static string? Clean(ConfigDocuments files, string? file)
    {
        if (string.IsNullOrWhiteSpace(file))
        {
            return null;
        }

        string cleaned = file.Trim().TrimEnd('/', '\\');
        if (!cleaned.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            cleaned += "/" + ConfigDocuments.RepositoryFileName;
        }

        string path = files.PathOf(new ConfigDocuments.Entry("", cleaned));
        string root = files.PathOf(new ConfigDocuments.Entry("", "."));
        string relative = Path.GetRelativePath(root, path);
        return relative.StartsWith("..") || Path.IsPathRooted(relative) ? cleaned : relative.Replace('\\', '/');
    }

    private static JsonObject ReadExisting(ConfigDocuments files, string path)
    {
        if (!files.Exists(path))
        {
            throw ProjectEditor.Refused(new FieldError("file", "", $"there is no file {path}"));
        }

        try
        {
            JsonObject project = FormMerger.ParseObject(files.Read(path));
            return ProjectValidator.FindFatal(ConfigStore.Parse(project.ToJsonString())) is { } problem ? throw new JsonException(problem) : project;
        }
        catch (JsonException e)
        {
            throw ProjectEditor.Refused(new FieldError("file", "", $"{path} is not the definition of a project: {e.Message}"));
        }
    }

    private static void RequireFree(ConfigDocuments files, string path)
    {
        if (files.Exists(path))
        {
            throw new ApiException(StatusCodes.Status409Conflict, $"{path} is already there. Use it as the definition, or choose another place.") { Fields = [new FieldError("file", "", "is already there")] };
        }

        // The folder is somebody's repository; making one up would only hide a wrong path.
        string folder = Path.GetDirectoryName(path)!;
        if (path != files.ConfigPathOf(Path.GetFileNameWithoutExtension(path)) && !Directory.Exists(folder))
        {
            throw ProjectEditor.Refused(new FieldError("file", "", $"there is no folder {folder}"));
        }
    }

    private static void RequireReadable(ConfigSnapshot after, string id)
    {
        if (after.ProjectFiles.First(file => file.Id == id) is { State: EProjectFileState.Invalid or EProjectFileState.Missing } file)
        {
            throw ProjectEditor.Refused(new FieldError("file", "", file.Error ?? $"there is no file {file.Path}"));
        }
    }
}
