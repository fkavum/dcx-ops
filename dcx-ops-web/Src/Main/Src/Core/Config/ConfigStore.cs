using System.Text.Json;
using Main.Core.Common;

namespace Main.Core.Config;

public sealed class ConfigStore(AppPaths paths) : IConfigStore
{
    private const int KeptBackups = 20;
    private const string ReportFile = "report.json";
    private const string ConversionFolder = "before-conversion-";

    private readonly object _lock = new();

    /// <summary>Time and size of every file the snapshot was made of; null for one that was not there.</summary>
    private Dictionary<string, (DateTime ModifiedUtc, long Length)?> _stamps = [];

    private ConfigSnapshot? _snapshot;

    private string ConfigDir => Path.GetDirectoryName(paths.ConfigFile)!;

    public ConfigSnapshot Current
    {
        get
        {
            lock (_lock)
            {
                if (_snapshot == null || _stamps.Any(item => StampOf(item.Key) != item.Value))
                {
                    _snapshot = Load();
                }

                return _snapshot;
            }
        }
    }

    public ConversionReport? LastConversion
    {
        get
        {
            _ = Current; // a file that was just put there is converted by reading it
            string backups = Path.Combine(ConfigDir, "backups");
            string? file = !Directory.Exists(backups) ? null
                : Directory.GetDirectories(backups, ConversionFolder + "*").OrderDescending(StringComparer.Ordinal).Select(dir => Path.Combine(dir, ReportFile)).FirstOrDefault(File.Exists);
            return file == null ? null : JsonSerializer.Deserialize<ConversionReport>(File.ReadAllText(file), AppJson.Options);
        }
    }

    public ConfigSnapshot Edit(Action<ConfigDocuments> edit, Action<ConfigSnapshot>? check = null, bool dryRun = false)
    {
        lock (_lock)
        {
            // From the disk, not from the snapshot: a file may have been edited by hand a moment ago.
            ConfigSnapshot before = Load();
            _snapshot = before;
            if (before.Status == EConfigStatus.Invalid)
            {
                throw ApiException.Conflict($"The config file cannot be read, so it is not changed. Correct it by hand first: {before.Error}");
            }

            string text = File.Exists(paths.ConfigFile) ? File.ReadAllText(paths.ConfigFile) : "{}\n";
            var files = new ConfigDocuments(text, ConfigDir);
            ConfigSnapshot after;
            Dictionary<string, (DateTime, long)?> stamps;
            try
            {
                edit(files);
                ConversionReport? report = Convert(files);
                (after, stamps) = Compose(files);
                foreach (ProjectFile broken in after.ProjectFiles.Where(file => file.State == EProjectFileState.Invalid && files.Changed.ContainsKey(file.Path)))
                {
                    throw new ConfigException($"projects/{broken.Id}: {broken.Error}");
                }

                check?.Invoke(after);
                if (dryRun)
                {
                    return after;
                }

                Write(files, text, report);
            }
            catch (Exception e) when (e is JsonException or ConfigException)
            {
                throw ApiException.BadRequest(e.Message);
            }

            // Not kept: a new file could have the same time and size as the old one.
            _snapshot = null;
            _stamps = stamps;
            return after;
        }
    }

    // ---- reading

    private ConfigSnapshot Load()
    {
        var main = new FileInfo(paths.ConfigFile);
        _stamps = new Dictionary<string, (DateTime, long)?> { [paths.ConfigFile] = StampOf(paths.ConfigFile) };
        if (!main.Exists)
        {
            return new ConfigSnapshot(EConfigStatus.Missing, WithDefaults(new AppConfig()), null, []);
        }

        try
        {
            string text = File.ReadAllText(main.FullName);
            var files = new ConfigDocuments(text, ConfigDir);
            ConversionReport? report = Convert(files);
            (ConfigSnapshot snapshot, Dictionary<string, (DateTime, long)?> stamps) = Compose(files);
            if (report != null)
            {
                try
                {
                    Write(files, text, report);
                    (snapshot, stamps) = Compose(new ConfigDocuments(File.ReadAllText(main.FullName), ConfigDir));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // It works from memory as well; the next start tries again.
                    snapshot = snapshot with { Warnings = [$"This config is of an earlier version, and its new files could not be written: {e.Message}", ..snapshot.Warnings] };
                }
            }

            _stamps = stamps;
            return snapshot;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ConfigException)
        {
            return new ConfigSnapshot(EConfigStatus.Invalid, WithDefaults(new AppConfig()), e.Message, []);
        }
    }

    /// <summary>What this instance was started with counts where the config says nothing.</summary>
    private AppConfig WithDefaults(AppConfig config)
    {
        (config.Ssh ??= new SshConfig()).Default = paths.DefaultSshDir;
        return config;
    }

    /// <summary>A config of an earlier version, wherever it comes from, becomes one of this version. Null when it was one already.</summary>
    private static ConversionReport? Convert(ConfigDocuments files)
    {
        bool HasFile(string id) => files.Exists(files.ConfigPathOf(id));
        if (!ConfigConversion.IsNeeded(files.Main, HasFile))
        {
            return null;
        }

        ConfigConversion.Result result = ConfigConversion.Convert(files.Main, HasFile, DateTime.UtcNow);
        files.Main = result.Main;
        foreach ((string id, System.Text.Json.Nodes.JsonObject project) in result.Projects)
        {
            if (!ProjectValidator.ProjectIdPattern().IsMatch(id))
            {
                throw new ConfigException($"projects/{id}: an id may only hold lowercase letters, digits and dashes");
            }

            files.Write(files.ConfigPathOf(id), ConfigDocuments.Format(project));
        }

        return result.Report;
    }

    private (ConfigSnapshot Snapshot, Dictionary<string, (DateTime, long)?> Stamps) Compose(ConfigDocuments files)
    {
        Dictionary<string, (DateTime, long)?> stamps = new() { [paths.ConfigFile] = StampOf(paths.ConfigFile) };
        AppConfig config = WithDefaults(JsonSerializer.Deserialize<AppConfig>(files.Main, AppJson.Options) ?? throw new JsonException("The file holds no config object."));
        List<ProjectConfig> projects = [];
        List<ProjectFile> projectFiles = [];
        List<string> placeholders = [];
        foreach (ConfigDocuments.Entry entry in files.Entries)
        {
            (ProjectFile file, ProjectConfig? project) = ReadProject(files, entry, placeholders);
            stamps[files.PathOf(entry)] = StampOf(files.PathOf(entry));
            stamps[file.Path] = StampOf(file.Path);
            projectFiles.Add(file);
            if (project != null)
            {
                projects.Add(project);
            }
        }

        // The ids are checked as they are in the main file, before what could not be read is left out.
        List<ProjectConfig> readable = projects;
        config.Projects = files.Entries.Select(entry => readable.FirstOrDefault(project => project.Id == entry.Id) ?? new ProjectConfig { Id = entry.Id }).ToList();
        List<string> warnings = [..ConfigValidator.Validate(config, files.Main)];
        config.Projects = projects;
        Dictionary<string, IReadOnlyList<ConfigIssue>> issues = projects.ToDictionary(project => project.Id, project => ProjectValidator.Validate(config, project));
        warnings.AddRange(projectFiles.Where(file => file.State != EProjectFileState.Ok).Select(Describe));
        warnings.AddRange(issues.SelectMany(item => item.Value.Select(issue => $"projects/{item.Key}{(issue.Where.Length == 0 ? "" : "/")}{issue}")));
        warnings.AddRange(placeholders);
        return (new ConfigSnapshot(EConfigStatus.Ok, config, null, warnings) { ProjectFiles = projectFiles, Issues = issues }, stamps);
    }

    private static (ProjectFile File, ProjectConfig? Project) ReadProject(ConfigDocuments files, ConfigDocuments.Entry entry, List<string> placeholders)
    {
        string path = files.PathInUse(entry);
        EProjectLocation location = entry.File == null ? EProjectLocation.Config : EProjectLocation.Repository;
        var file = new ProjectFile(entry.Id, location, entry.File, path, path == files.PathOf(entry) ? EProjectFileState.Ok : EProjectFileState.Copy, null);
        if (!files.Exists(path))
        {
            return (file with { State = EProjectFileState.Missing }, null);
        }

        try
        {
            string text = files.Read(path);
            ProjectConfig project = Parse(text);
            project.Id = entry.Id; // the main file decides
            if (ProjectValidator.FindFatal(project) is { } problem)
            {
                throw new ConfigException(problem);
            }

            placeholders.AddRange(ConfigValidator.FindPlaceholders(text, $"projects/{entry.Id}"));
            return (file, project);
        }
        catch (Exception e) when (e is JsonException or ConfigException or IOException or UnauthorizedAccessException)
        {
            return (file with { State = EProjectFileState.Invalid, Error = e.Message }, null);
        }
    }

    /// <summary>A definition with what goes without saying: the environment "local", and names for what has only an id.</summary>
    public static ProjectConfig Parse(string text)
    {
        ProjectConfig project = JsonSerializer.Deserialize<ProjectConfig>(text, AppJson.Options) ?? throw new JsonException("The file holds no project.");
        project.Name = NameOr(project.Name, project.Id);
        if (project.FindEnvironment(EnvironmentConfig.LocalName) == null)
        {
            project.Environments.Insert(0, new EnvironmentConfig { Name = EnvironmentConfig.LocalName, Kind = EEnvironmentKind.Local });
        }

        project.Lists ??= [];
        foreach (string id in project.Lists.Keys.ToList())
        {
            ChoiceListConfig list = project.Lists[id] ??= new ChoiceListConfig();
            list.Choices ??= [];
            list.ChoiceLabels ??= [];
        }

        project.Modes.ForEach(mode => mode.Name = NameOr(mode.Name, mode.Id));
        project.Scripts.ForEach(script => script.Name = NameOr(script.Name, script.Id));
        return project;

        static string NameOr(string name, string id) => string.IsNullOrWhiteSpace(name) ? id : name;
    }

    private static string Describe(ProjectFile file) => $"projects/{file.Id}: " + file.State switch
    {
        EProjectFileState.Copy => $"its definition {file.File} is not on this PC yet, so the copy {file.Path} is used",
        EProjectFileState.Missing => $"there is no file {file.Path}",
        _ => $"{file.Path} cannot be read: {file.Error}",
    };

    private static (DateTime, long)? StampOf(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? (file.LastWriteTimeUtc, file.Length) : null;
    }

    // ---- writing

    /// <summary>
    /// First the complete new files next to the old ones, then all of them take their places, the main file last: it is what points to the
    /// others. When one cannot, those before it get their old content back.
    /// </summary>
    private void Write(ConfigDocuments files, string oldMain, ConversionReport? report)
    {
        // A link stays a link; what it points to is replaced.
        string mainTarget = TargetOf(paths.ConfigFile);
        string backups = Path.Combine(Path.GetDirectoryName(mainTarget)!, "backups");
        List<(string Target, string? Old, string New)> changes = files.Changed.Select(item => (Target: TargetOf(item.Key), New: item.Value))
            .Select(item => (item.Target, Old: File.Exists(item.Target) ? File.ReadAllText(item.Target) : null, item.New)).Where(item => item.Old != item.New).ToList();
        if (files.Main != oldMain)
        {
            changes.Add((mainTarget, File.Exists(mainTarget) ? oldMain : null, files.Main));
        }

        List<string> removed = files.Removed.Where(File.Exists).ToList();
        if (report != null)
        {
            string dir = KeepForGood(backups, changes, mainTarget);
            WriteFile(Path.Combine(dir, ReportFile), JsonSerializer.Serialize(report with { Backup = dir }, AppJson.Indented), isPrivate: true);
        }

        foreach ((string target, string? old, string _) in changes.Where(change => change.Old != null))
        {
            Backup(target, backups, NameOf(target, mainTarget));
        }

        foreach (string file in removed)
        {
            // Not among the numbered ones, of which the old go: this may be the only one there is.
            CopyPrivate(file, Path.Combine(Create(backups), $"removed-{NameOf(file, mainTarget)}.{DateTime.Now:yyyyMMdd-HHmmss-fff}.json"));
        }

        foreach ((string target, string? _, string text) in changes)
        {
            WriteFile(target + ".part", text, isPrivate: target == mainTarget || target.StartsWith(ConfigDir, StringComparison.Ordinal), like: target);
        }

        var done = new Stack<(string Target, string? Old)>();
        try
        {
            foreach ((string target, string? old, string _) in changes)
            {
                File.Move(target + ".part", target, overwrite: true);
                done.Push((target, old));
            }

            removed.ForEach(File.Delete);
        }
        catch
        {
            foreach ((string target, string? old) in done)
            {
                if (old == null)
                {
                    File.Delete(target);
                }
                else
                {
                    File.WriteAllText(target, old);
                }
            }

            changes.ForEach(change => File.Delete(change.Target + ".part"));
            throw;
        }
    }

    private static string TargetOf(string path) => (File.Exists(path) ? new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName : null) ?? path;

    /// <summary>"local.config", "project-my-app": how it is called among the backups.</summary>
    private string NameOf(string file, string mainTarget)
    {
        if (file == mainTarget)
        {
            return Path.GetFileNameWithoutExtension(file);
        }

        ConfigDocuments.Entry? entry = null;
        if (File.Exists(paths.ConfigFile))
        {
            var files = new ConfigDocuments(File.ReadAllText(paths.ConfigFile), ConfigDir);
            entry = files.Entries.FirstOrDefault(entry => TargetOf(files.PathOf(entry)) == file);
        }

        return $"project-{entry?.Id ?? Path.GetFileNameWithoutExtension(file)}";
    }

    /// <summary>Everything a conversion replaces, in a folder that is not cleaned up.</summary>
    private static string KeepForGood(string backups, List<(string Target, string? Old, string New)> changes, string mainTarget)
    {
        string dir = Create(Path.Combine(Create(backups), $"{ConversionFolder}{DateTime.Now:yyyyMMdd-HHmmss-fff}"));
        foreach ((string target, string? _, string _) in changes.Where(change => change.Old != null))
        {
            CopyPrivate(target, Path.Combine(target == mainTarget ? dir : Create(Path.Combine(dir, "projects")), Path.GetFileName(target)));
        }

        return dir;
    }

    private static void WriteFile(string path, string text, bool isPrivate, string? like = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            // The config holds passwords. A file in a repository is one like the others there.
            options.UnixCreateMode = File.Exists(like) ? File.GetUnixFileMode(like)
                : isPrivate ? UnixFileMode.UserRead | UnixFileMode.UserWrite
                : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        }

        File.Delete(path);
        using var stream = new FileStream(path, options);
        using (var writer = new StreamWriter(stream, leaveOpen: true))
        {
            writer.Write(text);
        }

        stream.Flush(flushToDisk: true);
    }

    private static void Backup(string file, string dir, string name)
    {
        Create(dir);
        File.Copy(file, Path.Combine(dir, $"{name}.{DateTime.Now:yyyyMMdd-HHmmss-fff}.json"), overwrite: true);
        foreach (string old in Directory.GetFiles(dir, $"{name}.*.json").OrderDescending(StringComparer.Ordinal).Skip(KeptBackups))
        {
            File.Delete(old);
        }
    }

    private static void CopyPrivate(string from, string to)
    {
        File.Copy(from, to, overwrite: true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(to, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static string Create(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
