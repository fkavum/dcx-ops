using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.Projects;

/// <summary>
/// Adds, changes, removes and sorts everything inside the definition of a project, and the scripts and repositories of General. A place is given
/// as in the file: ["services", "web", "environments", "prod", "logSources", "docker"]. Names that something else refers to are followed when
/// they change, and cannot be removed.
/// </summary>
public sealed class ProjectEditor(IConfigStore configStore)
{
    /// <summary>What a change is made on. General has the id null.</summary>
    private sealed class Draft(string? id, ConfigDocuments files, JsonObject root)
    {
        public string? Id => id;
        public ConfigDocuments Files => files;
        public JsonObject Root => root;
        public Type RootType => id == null ? typeof(GeneralConfig) : typeof(ProjectConfig);
        public FormMerger Forms { get; } = new();

        /// <summary>Where the form belongs in the file, as in <see cref="ConfigIssue.Path"/>; null when nothing was sent.</summary>
        public string? FormPath { get; set; }

        /// <summary>The fields that were sent; null: all of them count.</summary>
        public HashSet<string>? Sent { get; set; }
    }

    /// <summary>A list, one of its entries, or an object that a field holds.</summary>
    private sealed record Place(Type Type, string Path, JsonObject Holder, string Field, JsonArray? List, JsonObject? Item, IReadOnlyList<string> Keys);

    // ---- changes

    public ProjectAnswer Add(string? project, IReadOnlyList<string> path, JsonObject form, bool validateOnly) => Change(project, validateOnly, draft =>
    {
        Place place = RequireList(draft, path);
        form = TakeNewModes(draft, place.Type, form);
        string keyName = FormMerger.KeyOf(place.Type)!;
        JsonObject item = draft.Forms.Merge(place.Type, form, null);
        Insert(draft, place, keyName, item);
    });

    /// <summary>A copy with another name; the form may change more of it. For a script it is enough to give the new id.</summary>
    public ProjectAnswer Duplicate(string? project, IReadOnlyList<string> path, JsonObject form, bool validateOnly) => Change(project, validateOnly, draft =>
    {
        Place source = Walk(draft, path);
        Place list = RequireList(draft, path.Take(path.Count - 1).ToList());
        Insert(draft, list, FormMerger.KeyOf(source.Type)!, draft.Forms.Merge(source.Type, form, source.Item), after: source.Item);
    });

    /// <param name="path">Empty: the fields of the project itself.</param>
    public ProjectAnswer Update(string? project, IReadOnlyList<string> path, JsonObject form, bool validateOnly) => Change(project, validateOnly, draft =>
    {
        draft.Sent = form.Select(item => item.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (path.Count == 0)
        {
            draft.FormPath = "";
            JsonObject merged = draft.Forms.Merge(draft.RootType, form, draft.Root);
            foreach (string name in draft.Root.Select(item => item.Key).ToList())
            {
                draft.Root.Remove(name);
            }

            foreach ((string name, JsonNode? value) in merged)
            {
                draft.Root[name] = value?.DeepClone();
            }

            return;
        }

        Place place = Walk(draft, path);
        draft.FormPath = place.Path;
        if (place.List != null && place.Item == null)
        {
            throw ApiException.BadRequest("A list can only be sorted here: send {\"order\": [names]}.");
        }

        form = TakeNewModes(draft, place.Type, form);
        JsonObject changed = draft.Forms.Merge(place.Type, form, place.Item);
        if (FormMerger.KeyOf(place.Type) is not { } keyName)
        {
            place.Holder[place.Field] = changed;
            return;
        }

        string before = path[^1], after = FormMerger.TextOf(changed[keyName]) ?? "";
        if (after.Length == 0)
        {
            draft.Forms.Errors.Add(new FieldError(keyName, "", "enter a name"));
            return;
        }

        JsonObject? same = FindTaken(place, keyName, after);
        if (same != null && same != place.Item)
        {
            throw Taken(keyName, after);
        }

        if (place.Type == typeof(ScriptConfig) && draft.Sent.Contains("args"))
        {
            FollowArgs(draft, before, place.Item!["args"], changed["args"]);
        }

        place.List![place.List.IndexOf(place.Item)] = changed;
        if (before != after)
        {
            Rename(draft, place, before, after);
        }
    });

    public ProjectAnswer Remove(string? project, IReadOnlyList<string> path, bool validateOnly) => Change(project, validateOnly, draft =>
    {
        Place place = Walk(draft, path);
        if (place.Item == null || path.Count == 0)
        {
            throw place.List != null ? ApiException.BadRequest("Name the entry to remove.") : ApiException.NotFound("There is nothing to remove.");
        }

        if (place.List == null)
        {
            place.Holder.Remove(place.Field);
            return;
        }

        string key = path[^1];
        List<string> users = FindUsers(draft, place, key);
        if (users.Count > 0)
        {
            throw new ApiException(StatusCodes.Status409Conflict, $"\"{key}\" is still used by {string.Join(", ", users)}. Change or remove these first.") { UsedBy = users };
        }

        place.List.Remove(place.Item);
    });

    /// <param name="order">Every name of the list, once.</param>
    /// <param name="groups">For scripts: the new "group" of some of them, null for none. In one step, so that a list is never half sorted.</param>
    public ProjectAnswer Sort(string? project, IReadOnlyList<string> path, IReadOnlyList<string> order, IReadOnlyDictionary<string, string?>? groups, bool validateOnly) => Change(project, validateOnly, draft =>
    {
        Place place = RequireList(draft, path);
        if (place.Type == typeof(EnvironmentConfig))
        {
            Walk(draft, [..path, EnvironmentConfig.LocalName]); // the page shows it, so it is in the order, also when the file does not name it
        }

        string keyName = FormMerger.KeyOf(place.Type)!;
        List<JsonObject> items = place.List!.OfType<JsonObject>().ToList();
        List<JsonObject?> sorted = order.Select(key => FormMerger.Find(place.List, keyName, key)).ToList();
        if (sorted.Contains(null) || sorted.Distinct().Count() != items.Count || sorted.Count != items.Count)
        {
            throw ApiException.Conflict($"The order must name every entry once: {string.Join(", ", items.Select(item => FormMerger.TextOf(item[keyName])))}. The list may have changed meanwhile.");
        }

        foreach ((string key, string? group) in groups ?? new Dictionary<string, string?>())
        {
            JsonObject script = place.Type != typeof(ScriptConfig) ? throw ApiException.BadRequest("Only scripts have groups.")
                : FormMerger.Find(place.List, keyName, key) ?? throw ApiException.NotFound($"There is no scripts/{key}.");
            if (string.IsNullOrWhiteSpace(group))
            {
                script.Remove("group");
            }
            else
            {
                script["group"] = group.Trim();
            }
        }

        place.List!.Clear();
        sorted.ForEach(item => place.List.Add(item));
    });

    // ---- drafts, for previews

    /// <summary>A script with the values of a form over the stored ones; nothing is written.</summary>
    /// <param name="script">Null or unknown: a new one.</param>
    public ScriptConfig DraftScript(string? project, string? script, JsonObject form)
    {
        Draft draft = OpenForReading(project);
        JsonObject? stored = string.IsNullOrEmpty(script) ? null : FormMerger.Find(draft.Root["scripts"] as JsonArray, "id", script);
        ScriptConfig result = Merge<ScriptConfig>(draft.Forms, form, stored);
        result.Name = string.IsNullOrWhiteSpace(result.Name) ? result.Id : result.Name;
        return result;
    }

    /// <summary>The project with the values of forms over the stored ones; nothing is written.</summary>
    public ProjectConfig DraftProject(string project, JsonObject? fields, IReadOnlyDictionary<string, JsonObject>? services, IReadOnlyDictionary<string, JsonObject>? modes)
    {
        ProjectConfig stored = configStore.Config.FindProject(project) ?? throw ApiException.NotFound($"No project {project}");
        if (fields == null && services == null && modes == null)
        {
            return stored;
        }

        Draft draft = OpenForReading(project);
        JsonObject root = fields == null ? draft.Root : draft.Forms.Merge(typeof(ProjectConfig), fields, draft.Root);
        Put("services", typeof(ServiceConfig), services);
        Put("modes", typeof(StartModeConfig), modes);
        ThrowErrors(draft);
        ProjectConfig result = ConfigStore.Parse(root.ToJsonString());
        result.Id = project;
        return result;

        void Put(string list, Type type, IReadOnlyDictionary<string, JsonObject>? forms)
        {
            string keyName = FormMerger.KeyOf(type)!;
            foreach ((string key, JsonObject form) in forms ?? new Dictionary<string, JsonObject>())
            {
                if (root[list] is not JsonArray items)
                {
                    root[list] = items = [];
                }

                JsonObject? old = FormMerger.Find(items, keyName, key);
                JsonObject merged = draft.Forms.Merge(type, form, old);
                merged[keyName] = key; // a new name does not matter for what runs, and the rest refers to this one
                if (old == null)
                {
                    items.Add(merged);
                }
                else
                {
                    items[items.IndexOf(old)] = merged;
                }
            }
        }
    }

    private static T Merge<T>(FormMerger forms, JsonObject form, JsonObject? stored)
    {
        JsonObject merged = forms.Merge(typeof(T), form, stored);
        return forms.Errors.Count > 0
            ? throw Refused(forms.Errors.ToArray())
            : merged.Deserialize<T>(AppJson.Options)!;
    }

    // ---- the frame of every change

    private ProjectAnswer Change(string? id, bool validateOnly, Action<Draft> change)
    {
        HashSet<string> known = [];
        Draft? made = null;
        string? idAfter = id;
        ConfigSnapshot result = configStore.Edit(files =>
        {
            known = AllIssues(configStore.Current).SelectMany(item => MarksOf(item.Owner, item.Issue)).ToHashSet();
            Draft draft = made = Open(id, files);
            JsonObject before = (JsonObject)draft.Root.DeepClone();
            change(draft);
            ThrowErrors(draft);
            Save(draft, before);
            idAfter = id == null ? null : RenameProject(draft, id);
        }, after => Refuse(after, id, idAfter, made!, known), validateOnly);
        return Answer(result, idAfter, !validateOnly);
    }

    public ProjectAnswer Get(string? id) => Answer(configStore.Current, id, false);

    public static ProjectAnswer Answer(ConfigSnapshot snapshot, string? id, bool saved) => id == null
        ? new ProjectAnswer(saved, null, snapshot.Config.General, null, ProjectValidator.ValidateGeneral(snapshot.Config))
        : new ProjectAnswer(saved, snapshot.Config.FindProject(id) ?? throw NotReadable(snapshot, id), null, snapshot.ProjectFiles.First(file => file.Id == id), snapshot.Issues[id]);

    private static ApiException NotReadable(ConfigSnapshot snapshot, string id) => snapshot.ProjectFiles.FirstOrDefault(file => file.Id == id) is { } file
        ? ApiException.Conflict(file.State == EProjectFileState.Missing ? $"The definition of \"{id}\" is not on this PC: {file.Path}" : $"The definition of \"{id}\" cannot be read. Correct it by hand: {file.Path} ({file.Error})")
        : ApiException.NotFound($"No project \"{id}\" in the config.");

    private Draft OpenForReading(string? id)
    {
        Draft? draft = null;
        configStore.Edit(files => draft = Open(id, files), dryRun: true);
        return draft!;
    }

    private static Draft Open(string? id, ConfigDocuments files)
    {
        if (id == null)
        {
            return new Draft(null, files, ConfigText.GetSection(files.Main, "general") as JsonObject ?? FormMerger.NewObject());
        }

        string text = files.GetProject(id);
        try
        {
            return new Draft(id, files, FormMerger.ParseObject(text));
        }
        catch (JsonException e)
        {
            throw ApiException.Conflict($"The definition of \"{id}\" cannot be read. Correct it by hand first: {e.Message}");
        }
    }

    /// <summary>Only the sections that are different are written, so comments in the others stay.</summary>
    private static void Save(Draft draft, JsonObject before)
    {
        if (draft.Id == null)
        {
            if (!JsonNode.DeepEquals(before, draft.Root))
            {
                draft.Files.Main = ConfigText.SetSection(draft.Files.Main, "general", draft.Root);
            }

            return;
        }

        string text = draft.Files.GetProject(draft.Id);
        foreach (string name in before.Select(item => item.Key).Where(name => !draft.Root.ContainsKey(name)).ToList())
        {
            text = ConfigText.RemoveSection(text, name);
        }

        foreach ((string name, JsonNode? value) in draft.Root.Where(item => item.Value != null && !JsonNode.DeepEquals(item.Value, before[item.Key])).ToList())
        {
            text = ConfigText.SetSection(text, name, value!);
        }

        draft.Files.SetProject(draft.Id, text);
    }

    /// <summary>The id is also in the main file, and in the name of a definition in the config folder.</summary>
    private static string RenameProject(Draft draft, string id)
    {
        string wanted = FormMerger.TextOf(draft.Root["id"]) ?? id;
        if (draft.Sent?.Contains("id") != true || draft.FormPath != "" || wanted == id)
        {
            return id;
        }

        if (!ProjectValidator.ProjectIdPattern().IsMatch(wanted))
        {
            throw Refused(new FieldError("id", "", "an id may only hold lowercase letters, digits and dashes"));
        }

        ConfigDocuments files = draft.Files;
        if (files.FindEntry(wanted) != null || files.Exists(files.ConfigPathOf(wanted)))
        {
            throw Taken("id", wanted);
        }

        if (files.Exists(files.ConfigPathOf(id)))
        {
            files.Write(files.ConfigPathOf(wanted), files.Read(files.ConfigPathOf(id)));
            files.Remove(files.ConfigPathOf(id));
        }

        files.SetEntries(files.Entries.Select(entry => entry.Id == id ? (entry with { Id = wanted }, (string?)id) : (entry, null)));
        return wanted;
    }

    /// <summary>What is wrong in what was sent, and what was right before this change.</summary>
    private static void Refuse(ConfigSnapshot after, string? idBefore, string? id, Draft draft, HashSet<string> known)
    {
        string owner = OwnerLabel(id);
        List<FieldError> errors = [];
        foreach ((string issueOwner, ConfigIssue issue) in AllIssues(after).Where(item => item.Issue.Severity != EIssueSeverity.Warning))
        {
            string? field = issueOwner == owner ? FieldOf(draft, issue.Path) : null;
            if (field != null || !MarksOf(issueOwner == owner ? OwnerLabel(idBefore) : issueOwner, issue).Any(known.Contains))
            {
                errors.Add(new FieldError(field, issueOwner + issue.Where, issue.Message));
            }
        }

        if (errors.Count > 0)
        {
            throw Refused(errors.ToArray());
        }
    }

    /// <summary>The path inside the form; null when it is about something that was not sent.</summary>
    private static string? FieldOf(Draft draft, string path)
    {
        if (draft.FormPath is not { } form || !(form.Length == 0 || path == form || path.StartsWith(form + ".", StringComparison.Ordinal)))
        {
            return null;
        }

        string field = form.Length == 0 ? path : path[form.Length..].TrimStart('.');
        return field.Length == 0 || draft.Sent == null || draft.Sent.Contains(field.Split('.', '[')[0]) ? field : null;
    }

    /// <summary>To know an issue again: by its names, which stay when the order changes, and by its place, which stays when a name does.</summary>
    private static string[] MarksOf(string owner, ConfigIssue issue) => [$"{owner}{issue.Where}: {issue.Message}", $"{owner}@{issue.Path}: {issue.Message}"];

    private static IEnumerable<(string Owner, ConfigIssue Issue)> AllIssues(ConfigSnapshot snapshot) =>
        ProjectValidator.ValidateGeneral(snapshot.Config).Select(issue => (OwnerLabel(null), issue))
            .Concat(snapshot.Issues.SelectMany(item => item.Value.Select(issue => (OwnerLabel(item.Key), issue))));

    private static string OwnerLabel(string? id) => id == null ? "general/" : $"projects/{id}/";

    private static void ThrowErrors(Draft draft)
    {
        if (draft.Forms.Errors.Count > 0)
        {
            throw Refused(draft.Forms.Errors.ToArray());
        }
    }

    /// <summary>400 with an error for each field.</summary>
    public static ApiException Refused(params FieldError[] errors) => new(StatusCodes.Status400BadRequest,
        string.Join(" ", errors.Select(error => $"{(string.IsNullOrEmpty(error.Where) ? error.Field : error.Where)}: {error.Message.TrimEnd('.')}."))) { Fields = errors };

    public static ApiException Taken(string field, string name) =>
        new(StatusCodes.Status409Conflict, $"There is already one called \"{name}\".") { Fields = [new FieldError(field, "", "is already used")] };

    // ---- places

    private static Place RequireList(Draft draft, IReadOnlyList<string> path) => Walk(draft, path) is { List: not null, Item: null } place
        ? place : throw ApiException.BadRequest($"{string.Join('/', path)} is not a list.");

    private static void Insert(Draft draft, Place place, string keyName, JsonObject item, JsonObject? after = null)
    {
        string key = FormMerger.TextOf(item[keyName]) ?? "";
        if (key.Length == 0)
        {
            draft.Forms.Errors.Add(new FieldError(keyName, "", "enter a name"));
            return;
        }

        if (FindTaken(place, keyName, key) != null)
        {
            throw Taken(keyName, key);
        }

        int index = after == null ? place.List!.Count : place.List!.IndexOf(after) + 1;
        place.List.Insert(index, item);
        draft.FormPath = $"{place.Path}[{index}]";
    }

    /// <summary>What has this name already. "Dev" and "dev" are one environment.</summary>
    private static JsonObject? FindTaken(Place place, string keyName, string key) => place.Type == typeof(EnvironmentConfig)
        ? Items(place.List).FirstOrDefault(item => Is(item[keyName], key))
        : FormMerger.Find(place.List, keyName, key);

    /// <summary>
    /// The form of a service may bring modes that are not there yet, as "newModes". They are added in the same step, so that nothing is saved
    /// before the service itself is.
    /// </summary>
    /// <returns>The form without them.</returns>
    private static JsonObject TakeNewModes(Draft draft, Type type, JsonObject form)
    {
        const string field = "newModes";
        if (type != typeof(ServiceConfig) || !form.ContainsKey(field))
        {
            return form;
        }

        var rest = (JsonObject)form.DeepClone();
        rest.Remove(field);
        JsonArray modes = Walk(draft, ["modes"]).List!;
        int index = 0;
        foreach (JsonObject mode in Items(form[field]))
        {
            string at = $"{field}[{index++}]";
            JsonObject added = draft.Forms.Merge(typeof(StartModeConfig), mode, null, at);
            string id = FormMerger.TextOf(added["id"]) ?? "";
            if (id.Length == 0 || FormMerger.Find(modes, "id", id) != null)
            {
                draft.Forms.Errors.Add(new FieldError($"{at}.id", "", id.Length == 0 ? "enter a name" : "is already used"));
                continue;
            }

            modes.Add(added);
        }

        return rest;
    }

    private static Place Walk(Draft draft, IReadOnlyList<string> path)
    {
        JsonObject node = draft.Root;
        Type type = draft.RootType;
        string at = "";
        for (int i = 0; i < path.Count; i += 2)
        {
            JsonPropertyInfo property = FormMerger.FindProperty(type, path[i]) ?? throw NotThere(path, i);
            string name = property.Name;
            string here = at.Length == 0 ? name : $"{at}.{name}";
            if (FormMerger.ItemTypeOf(property.PropertyType) is { } itemType)
            {
                if (node[name] is not JsonArray list)
                {
                    node[name] = list = [];
                }

                if (i == path.Count - 1)
                {
                    return new Place(itemType, here, node, name, list, null, path);
                }

                string key = path[i + 1];
                JsonObject? item = FormMerger.Find(list, FormMerger.KeyOf(itemType)!, key);
                if (item == null && IsImplied(draft, itemType, key))
                {
                    item = FormMerger.NewObject();
                    item[FormMerger.KeyOf(itemType)!] = key;
                    if (itemType == typeof(EnvironmentConfig))
                    {
                        item["kind"] = "local";
                    }

                    list.Insert(itemType == typeof(EnvironmentConfig) ? 0 : list.Count, item);
                }

                at = $"{here}[{list.IndexOf(item)}]";
                type = itemType;
                Place place = new(itemType, at, node, name, list, item ?? throw NotThere(path, i + 1), path);
                if (i + 1 == path.Count - 1)
                {
                    return place;
                }

                node = item;
            }
            else if (FormMerger.IsObject(property.PropertyType) && i == path.Count - 1)
            {
                return new Place(property.PropertyType, here, node, name, null, node[name] as JsonObject, path);
            }
            else
            {
                throw NotThere(path, i);
            }
        }

        throw ApiException.BadRequest("Say what to change.");
    }

    /// <summary>"local" exists without being written down, and so does a service in every environment of its project.</summary>
    private static bool IsImplied(Draft draft, Type type, string key) =>
        type == typeof(EnvironmentConfig) ? key.Equals(EnvironmentConfig.LocalName, StringComparison.OrdinalIgnoreCase)
        : type == typeof(ServiceEnvironmentConfig) && (key.Equals(EnvironmentConfig.LocalName, StringComparison.OrdinalIgnoreCase)
            || Items(draft.Root["environments"]).Any(environment => Is(environment["name"], key)));

    private static ApiException NotThere(IReadOnlyList<string> path, int index) => ApiException.NotFound($"There is no {string.Join('/', path.Take(index + 1))}.");

    // ---- references

    private static void Rename(Draft draft, Place place, string before, string after)
    {
        JsonObject root = draft.Root;
        if (place.Type == typeof(EnvironmentConfig))
        {
            if (Same(before, EnvironmentConfig.LocalName))
            {
                throw Refused(new FieldError("name", "", "\"local\" is this PC and keeps its name"));
            }

            Items(root["services"]).SelectMany(service => Items(service["environments"])).ToList().ForEach(item => Replace(item, "environment"));
            Items(root["scripts"]).Concat(Items(root["logAlerts"])).ToList().ForEach(item => Replace(item, "environment"));
            RenameTargetEnvironment(draft, before, after);
        }
        else if (place.Type == typeof(ServiceConfig))
        {
            Items(root["scripts"]).Concat(Items(root["logAlerts"])).ToList().ForEach(item => Replace(item, "service"));
        }
        else if (place.Type == typeof(LogSourceConfig))
        {
            AlertsOn(root, place.Keys).ToList().ForEach(rule => Replace(rule, "source"));
        }
        else if (place.Type == typeof(StartModeConfig))
        {
            Items(root["services"]).SelectMany(service => Items(service["start"])).ToList().ForEach(start => Replace(start, "mode"));
        }
        else if (place.Type == typeof(ScriptConfig))
        {
            Items(root["modes"]).Select(mode => mode["start"]).Append(root["stop"]).OfType<JsonObject>().ToList().ForEach(user => Replace(user, "script"));
        }
        else if (place.Type == typeof(ScriptArgConfig))
        {
            foreach (JsonArray omitted in OmitListsOf(draft, place))
            {
                ReplaceIn(omitted);
            }

            LabelsOf(place, before).ForEach(label => label["host"] = after);
        }
        else if (place.Type == typeof(RepoConfig))
        {
            draft.Files.ChangeProjects((id, text) =>
            {
                if (id == draft.Id || ConfigText.GetSection(text, "sharedRepos") is not JsonArray shared)
                {
                    return text;
                }

                return ReplaceIn(shared) ? ConfigText.SetSection(text, "sharedRepos", shared) : text;
            });
        }

        void Replace(JsonObject item, string field)
        {
            if (Is(item[field], before))
            {
                item[field] = after;
            }
        }

        bool ReplaceIn(JsonArray names)
        {
            bool changed = false;
            for (int i = 0; i < names.Count; i++)
            {
                if (FormMerger.TextOf(names[i]) is { } name && (place.Type == typeof(RepoConfig) ? SameFolder(name, before) : name == before))
                {
                    names[i] = after;
                    changed = true;
                }
            }

            return changed;
        }
    }

    /// <summary>The databases of the project follow. One that another project with an environment of this name lists too stays as it is.</summary>
    private static void RenameTargetEnvironment(Draft draft, string before, string after)
    {
        if (ConfigText.GetSection(draft.Files.Main, "mysqlTargets") is not JsonArray targets)
        {
            return;
        }

        HashSet<string> own = Names(draft.Root["databases"]).ToHashSet();
        draft.Files.ChangeProjects((id, text) =>
        {
            if (id != draft.Id && Items(ConfigText.GetSection(text, "environments")).Any(environment => Is(environment["name"], before)))
            {
                own.ExceptWith(Names(ConfigText.GetSection(text, "databases")));
            }

            return text;
        });
        List<JsonObject> changed = Items(targets).Where(target => own.Contains(FormMerger.TextOf(target["name"]) ?? "") && Is(target["environment"], before)).ToList();
        changed.ForEach(target => target["environment"] = after);
        if (changed.Count > 0)
        {
            draft.Files.Main = ConfigText.SetSection(draft.Files.Main, "mysqlTargets", targets);
        }
    }

    /// <summary>What refers to it, as "scripts/build". Traces that mean nothing by themselves are removed on the way.</summary>
    private static List<string> FindUsers(Draft draft, Place place, string key)
    {
        JsonObject root = draft.Root;
        List<string> users = [];
        if (place.Type == typeof(EnvironmentConfig))
        {
            if (Same(key, EnvironmentConfig.LocalName))
            {
                throw ApiException.Conflict("The environment \"local\" is this PC. It can be changed, but not removed.");
            }

            foreach (JsonObject service in Items(root["services"]))
            {
                foreach (JsonObject item in Items(service["environments"]).Where(item => Is(item["environment"], key)).ToList())
                {
                    if (item["container"] != null || item["ports"] is JsonArray { Count: > 0 } || item["logSources"] is JsonArray { Count: > 0 })
                    {
                        users.Add($"services/{NameOf(service)}");
                    }
                    else
                    {
                        ((JsonArray)service["environments"]!).Remove(item);
                    }
                }
            }

            users.AddRange(Items(root["scripts"]).Where(script => Is(script["environment"], key)).Select(script => $"scripts/{NameOf(script)}"));
            users.AddRange(Items(root["logAlerts"]).Where(rule => Is(rule["environment"], key)).Select(rule => $"logAlerts/{NameOf(rule)}"));
            HashSet<string> databases = Names(root["databases"]).ToHashSet();
            users.AddRange(Items(ConfigText.GetSection(draft.Files.Main, "mysqlTargets"))
                .Where(target => databases.Contains(NameOf(target)) && Is(target["environment"], key)).Select(target => $"databases/{NameOf(target)}"));
        }
        else if (place.Type == typeof(ServiceConfig))
        {
            users.AddRange(Items(root["scripts"]).Where(script => FormMerger.TextOf(script["service"]) == key).Select(script => $"scripts/{NameOf(script)}"));
            users.AddRange(Items(root["logAlerts"]).Where(rule => FormMerger.TextOf(rule["service"]) == key).Select(rule => $"logAlerts/{NameOf(rule)}"));
        }
        else if (place.Type == typeof(LogSourceConfig))
        {
            users.AddRange(AlertsOn(root, place.Keys).Select(rule => $"logAlerts/{NameOf(rule)}"));
        }
        else if (place.Type == typeof(StartModeConfig))
        {
            users.AddRange(Items(root["services"]).Where(service => Items(service["start"]).Any(start => FormMerger.TextOf(start["mode"]) == key)).Select(service => $"services/{NameOf(service)}"));
        }
        else if (place.Type == typeof(ScriptConfig))
        {
            users.AddRange(Items(root["modes"]).Where(mode => FormMerger.TextOf((mode["start"] as JsonObject)?["script"]) == key).Select(mode => $"modes/{NameOf(mode)}"));
            if (FormMerger.TextOf((root["stop"] as JsonObject)?["script"]) == key)
            {
                users.Add("stop");
            }
        }
        else if (place.Type == typeof(ScriptArgConfig))
        {
            users.AddRange(LabelsOf(place, key).Select(label => $"scripts/{ScriptOf(place)}/args/{NameOf(label)}"));
            foreach (JsonArray omitted in OmitListsOf(draft, place))
            {
                omitted.Remove(omitted.FirstOrDefault(name => FormMerger.TextOf(name) == key));
            }
        }
        else if (place.Type == typeof(RepoConfig))
        {
            draft.Files.ChangeProjects((id, text) =>
            {
                if (Names(ConfigText.GetSection(text, "sharedRepos")).Any(folder => SameFolder(folder, key)))
                {
                    users.Add($"projects/{id}/sharedRepos");
                }

                return text;
            });
        }

        return users;
    }

    /// <summary>The log alerts that name this one log source: services/(service)/environments/(environment)/logSources/(name).</summary>
    private static IEnumerable<JsonObject> AlertsOn(JsonObject root, IReadOnlyList<string> source) => Items(root["logAlerts"]).Where(rule =>
        FormMerger.TextOf(rule["service"]) == source[1] && Is(rule["environment"], source[3]) && FormMerger.TextOf(rule["source"]) == source[5]);

    /// <summary>The arguments beside this one that pass the label of the machine chosen in it.</summary>
    private static List<JsonObject> LabelsOf(Place place, string argument) =>
        Items(place.List).Where(arg => Is(arg["type"], nameof(EScriptArgType.HostLabel)) && FormMerger.TextOf(arg["host"]) == argument).ToList();

    /// <summary>The lists of omitted arguments of the modes that run the script of this argument.</summary>
    private static List<JsonArray> OmitListsOf(Draft draft, Place place) => OmitListsOf(draft, ScriptOf(place));

    /// <summary>The script of an argument.</summary>
    private static string ScriptOf(Place argument) => argument.Keys[^3]; // scripts/<script>/args/<name>

    private static List<JsonArray> OmitListsOf(Draft draft, string script) => Items(draft.Root["modes"]).Select(mode => mode["start"]).OfType<JsonObject>()
        .Where(start => FormMerger.TextOf(start["script"]) == script).Select(start => start["omitArgs"]).OfType<JsonArray>().ToList();

    /// <summary>All arguments of a script were sent at once: the modes follow new names, and forget the arguments that are gone.</summary>
    private static void FollowArgs(Draft draft, string script, JsonNode? before, JsonNode? after)
    {
        HashSet<string> had = Items(before).Select(NameOf).ToHashSet(), has = Items(after).Select(NameOf).ToHashSet();
        foreach (JsonArray omitted in OmitListsOf(draft, script))
        {
            List<string> names = Names(omitted).Select(name => draft.Forms.RenamedArgs.GetValueOrDefault(name, name)).Where(name => has.Contains(name) || !had.Contains(name)).ToList();
            if (!names.SequenceEqual(Names(omitted)))
            {
                omitted.Clear();
                names.ForEach(name => omitted.Add((JsonNode)name)); // Add<T> would keep the text for a serializer that has no type information yet
            }
        }
    }

    private static IEnumerable<JsonObject> Items(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>();
    private static IEnumerable<string> Names(JsonNode? node) => (node as JsonArray ?? []).Select(FormMerger.TextOf).OfType<string>();
    private static string NameOf(JsonObject item) => FormMerger.TextOf(item["id"]) ?? FormMerger.TextOf(item["name"]) ?? "";
    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    private static bool Is(JsonNode? node, string text) => FormMerger.TextOf(node) is { } value && Same(value, text);
    private static bool SameFolder(string a, string b) => Same(RepoFolder.Normalize(a), RepoFolder.Normalize(b));
}
