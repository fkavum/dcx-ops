using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;

namespace Main.Core.Config;

/// <summary>
/// The texts of the config: the main file, and one definition per project. A change is made on these; <see cref="IConfigStore.Edit"/> then
/// writes what is different. Change single sections (<see cref="ConfigText"/>): the rest stays as the user wrote it.
/// </summary>
public sealed class ConfigDocuments
{
    /// <summary>What a definition is called in a repository.</summary>
    public const string RepositoryFileName = "dcx-ops.project.json";

    private readonly string _configDir;
    private readonly Dictionary<string, string> _changed = new(PathComparer);
    private readonly HashSet<string> _removed = new(PathComparer);

    internal ConfigDocuments(string main, string configDir)
    {
        Main = main;
        _configDir = configDir;
    }

    private static StringComparer PathComparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>One project of the main file.</summary>
    /// <param name="File">Relative to the projects root; null for the config folder.</param>
    public sealed record Entry(string Id, string? File);

    public string Main { get; set; }

    internal IReadOnlyDictionary<string, string> Changed => _changed;
    internal IReadOnlySet<string> Removed => _removed;

    public IReadOnlyList<Entry> Entries => (ConfigText.GetSection(Main, "projects") as JsonArray ?? []).OfType<JsonObject>()
        .Select(item => new Entry(Text(item["id"]) ?? "", Text(item["file"]) is { Length: > 0 } file ? file : null)).ToList();

    public Entry? FindEntry(string id) => Entries.FirstOrDefault(entry => entry.Id == id);

    /// <summary>Changes the list in the main file; fields of an entry that this version does not know stay.</summary>
    public void SetEntries(IEnumerable<(Entry Entry, string? FormerId)> entries)
    {
        List<JsonObject> old = (ConfigText.GetSection(Main, "projects") as JsonArray ?? []).OfType<JsonObject>().ToList();
        var changed = new JsonArray();
        foreach ((Entry entry, string? formerId) in entries)
        {
            var item = (JsonObject?)old.FirstOrDefault(item => Text(item["id"]) == (formerId ?? entry.Id))?.DeepClone() ?? new JsonObject();
            item["id"] = entry.Id;
            item.Remove("file");
            if (entry.File != null)
            {
                item["file"] = entry.File;
            }

            changed.Add(item);
        }

        Main = ConfigText.SetSection(Main, "projects", changed);
    }

    // ---- paths

    /// <summary>projects/&lt;id&gt;.json next to the main file.</summary>
    public string ConfigPathOf(string id) => Path.Combine(_configDir, "projects", id + ".json");

    /// <summary>Where the main file says the definition is.</summary>
    public string PathOf(Entry entry) => entry.File == null ? ConfigPathOf(entry.Id) : AppPaths.Expand(entry.File, ProjectsRoot);

    private string ProjectsRoot => ConfigPaths.LocalRoot(new AppConfig { ProjectsRoot = Text(ConfigText.GetSection(Main, "projectsRoot")) ?? "" });

    /// <summary>The file that is read and written: the copy in the config folder while the real one is not there.</summary>
    public string PathInUse(Entry entry)
    {
        string path = PathOf(entry);
        return entry.File != null && !Exists(path) && Exists(ConfigPathOf(entry.Id)) ? ConfigPathOf(entry.Id) : path;
    }

    // ---- texts

    public bool Exists(string path) => !_removed.Contains(path) && (_changed.ContainsKey(path) || File.Exists(path));

    /// <summary>With the changes so far.</summary>
    public string Read(string path) => _changed.TryGetValue(path, out string? text) ? text : File.ReadAllText(path);

    public void Write(string path, string text)
    {
        _removed.Remove(path);
        _changed[path] = text;
    }

    /// <summary>It goes to the backups.</summary>
    public void Remove(string path)
    {
        _changed.Remove(path);
        _removed.Add(path);
    }

    public string GetProject(string id)
    {
        Entry entry = FindEntry(id) ?? throw ApiException.NotFound($"No project \"{id}\" in the config.");
        string path = PathInUse(entry);
        return Exists(path) ? Read(path) : throw ApiException.Conflict($"The definition of \"{id}\" is not on this PC: {path}");
    }

    public void SetProject(string id, string text) => Write(PathInUse(FindEntry(id) ?? throw ApiException.NotFound($"No project \"{id}\" in the config.")), text);

    /// <summary>For a change that concerns every project. Those whose definition is not on this PC are left out.</summary>
    public void ChangeProjects(Func<string, string, string> change)
    {
        foreach (Entry entry in Entries.Where(entry => Exists(PathInUse(entry))))
        {
            string text = GetProject(entry.Id);
            try
            {
                string changed = change(entry.Id, text);
                if (changed != text)
                {
                    SetProject(entry.Id, changed);
                }
            }
            catch (JsonException e)
            {
                throw ApiException.Conflict($"The definition of \"{entry.Id}\" cannot be read, so nothing is changed. Correct it by hand first: {PathInUse(entry)} ({e.Message})");
            }
        }
    }

    /// <summary>A definition as text for a new file.</summary>
    public static string Format(JsonObject project) => project.ToJsonString(AppJson.Indented) + "\n";

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
