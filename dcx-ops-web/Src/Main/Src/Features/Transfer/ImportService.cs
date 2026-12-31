using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Config;
using Main.Features.Repos;
using Main.Features.Ssh;
using Main.Features.Ssh.Alias;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Transfer;

/// <summary>
/// Sets this PC up from an export. Every step looks at what is there and does only what is missing, so after a failure the whole
/// import is simply run again.
/// </summary>
public sealed class ImportService(
    IConfigStore configStore, AppPaths paths, SshFolder folder, SshKeyService keys, AliasService alias, RepoInspector repos, IToolResolver tools)
{
    /// <summary>An export with many projects is a few hundred KB.</summary>
    internal const int MaxLength = 20 * 1024 * 1024;

    private readonly SemaphoreSlim _applyLock = new(1);

    /// <summary>The file, and what it means for this PC with the folders that were chosen.</summary>
    /// <param name="Config">With the definitions of the projects in it, see <see cref="ExportFile.Assemble"/>.</param>
    private sealed record Plan(
        string Fingerprint, ExportFile File, string ProjectsRoot, string SshDir, JsonObject Config, IReadOnlyList<ReviewItem> Review, IReadOnlyList<string> Problems)
    {
        /// <summary>Targets whose backup schedule is on in the file, and off here.</summary>
        public IReadOnlyList<string> BackupsSwitchedOff { get; init; } = [];

        /// <summary>Main file and definitions, each where it belongs. A repository that is not here yet must stay away, so its definition is a copy in the config folder until then.</summary>
        public void Write(ConfigDocuments files)
        {
            List<string> before = files.Entries.Select(entry => files.ConfigPathOf(entry.Id)).ToList();
            var main = (JsonObject)Config.DeepClone();
            List<JsonObject> projects = (main["projects"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            if (projects.Count > 0)
            {
                Dictionary<string, JsonObject> entries = (File.Config["projects"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(entry => entry["id"]!.ToString());
                main["projects"] = new JsonArray(projects.Select(project =>
                {
                    var entry = (JsonObject)entries[project["id"]!.ToString()].DeepClone();
                    if (project["file"] is { } file)
                    {
                        entry["file"] = file.DeepClone();
                    }

                    return (JsonNode)entry;
                }).ToArray());
            }

            files.Main = main.ToJsonString(AppJson.Indented) + "\n";
            HashSet<string> written = [];
            foreach (ConfigDocuments.Entry entry in files.Entries)
            {
                written.Add(files.ConfigPathOf(entry.Id));
                if (File.Projects.All(project => project.Id != entry.Id) || files.PathInUse(entry) == files.PathOf(entry) && entry.File != null && files.Exists(files.PathOf(entry)))
                {
                    continue; // nothing came along, or the repository is here and has its own
                }

                var definition = (JsonObject)projects.First(project => project["id"]!.ToString() == entry.Id).DeepClone();
                definition.Remove("file");
                files.Write(files.ConfigPathOf(entry.Id), ConfigDocuments.Format(definition));
            }

            foreach (string path in before.Where(path => !written.Contains(path) && files.Exists(path)))
            {
                files.Remove(path);
            }
        }
    }

    public async Task<ImportPreview> PreviewAsync(ImportRequest request)
    {
        Plan plan = await MakePlanAsync(request);
        ExportFile file = plan.File;
        AppConfig config = ToConfig(plan.Config);
        string? rootProblem = PathReporter.FindRootProblem(plan.ProjectsRoot);
        List<string> problems = [..plan.Problems];

        SshHome? home = null;
        string? sshProblem = null;
        try
        {
            home = SshHome.Of(config);
        }
        catch (ApiException e)
        {
            sshProblem = e.Message;
            problems.Add(e.Message);
        }

        List<string> ownKeys = home?.KeyNames().ToList() ?? [];
        IReadOnlyList<ExportedKey> fileKeys = file.Ssh.Keys ?? [];
        List<string> otherKeys = ownKeys.Where(name => file.HasKeys && !fileKeys.Any(key => key.Name.Equals(name, StringComparison.OrdinalIgnoreCase))).ToList();
        string knownHosts = home == null ? "" : SshFolder.ReadOrEmpty(home.KnownHostsFile);
        RepoReport folders = await repos.InspectAsync(config);
        IReadOnlyList<string> aliasShells = [];
        if (file.Ssh.Alias != null && home != null && configStore.Current.Status != EConfigStatus.Invalid)
        {
            AliasStatus status = await alias.GetStatusAsync();
            aliasShells = ChooseShells(file, status).Select(id => status.Shells.First(shell => shell.Id == id).Title).ToList();
        }

        return new ImportPreview(
            plan.Fingerprint, file.ExportedAt, file.AppVersion, file.Source, ExportService.Summarize(file), DescribeOmitted(file, ownKeys, config), problems,
            File.Exists(paths.ConfigFile) || ownKeys.Count > 0,
            new FolderChoice(file.Source.ProjectsRoot, plan.ProjectsRoot, rootProblem == null, rootProblem),
            new FolderChoice(ExportService.ToConfig(file.Config).Ssh.Dir, plan.SshDir, home != null && Directory.Exists(home.Dir), sshProblem),
            KeepsOwnSsh(file),
            Compare(OwnConfig(), plan.Config), fileKeys.Select(Describe).ToList(), otherKeys,
            CompareKnownHosts(file, knownHosts), file.Ssh.Alias?.Name, aliasShells,
            folders.Repos.Where(repo => repo.State == ERepoState.Ready).Select(repo => repo.Folder).ToList(),
            folders.Repos.Where(repo => repo.State != ERepoState.Ready).Select(repo => repo.Problem == null ? repo.Folder : $"{repo.Folder}: {repo.Problem}").ToList(),
            plan.Review);

        KeyChange Describe(ExportedKey key)
        {
            PublicKey? parsed = PublicKey.Parse(key.PublicKey);
            EChange state = home == null || !ownKeys.Contains(key.Name, StringComparer.OrdinalIgnoreCase) ? EChange.New
                : IsCurrent(home, key) ? EChange.Same : EChange.Changed;
            return new KeyChange(key.Name, parsed?.Type ?? "", parsed?.Fingerprint ?? "", key.Name == file.Ssh.DefaultKey, state);
        }
    }

    public async Task<ImportResult> ApplyAsync(ImportRequest request)
    {
        await _applyLock.WaitAsync();
        try
        {
            Plan plan = await MakePlanAsync(request);
            if (request.Fingerprint != plan.Fingerprint)
            {
                throw ApiException.Conflict("The file has changed since the preview. Read it again.");
            }

            if (plan.Problems.Count > 0)
            {
                throw ApiException.Conflict(string.Join("\n", plan.Problems));
            }

            SshHome home = SshHome.Of(ToConfig(plan.Config)); // the last check that can stop it before anything is changed
            return await ApplyAsync(plan, home, request);
        }
        finally
        {
            _applyLock.Release();
        }
    }

    private async Task<ImportResult> ApplyAsync(Plan plan, SshHome home, ImportRequest request)
    {
        ExportFile file = plan.File;
        List<ImportStep> steps = [];
        string? backupDir = null;
        bool ok = true;

        // The later ones build on the earlier ones: without the config, keys would go into the wrong folder.
        await RunAsync("Backup of this PC's setup", () =>
        {
            if (IsAllThere(plan, home, request.KeepOtherKeys))
            {
                return Task.FromResult((EStepState.Skipped, "Nothing here is replaced"));
            }

            backupDir = BackUp(home);
            return Task.FromResult(backupDir == null ? (EStepState.Skipped, "There was no setup here yet") : (EStepState.Done, backupDir));
        });
        await RunAsync("Projects root", () =>
        {
            string root = AppPaths.Expand(plan.ProjectsRoot);
            if (Directory.Exists(root))
            {
                return Task.FromResult((EStepState.Unchanged, root));
            }

            if (!request.CreateProjectsRoot)
            {
                throw ApiException.BadRequest($"There is no folder {root}. Create it, or let the import do it.");
            }

            Directory.CreateDirectory(root);
            return Task.FromResult((EStepState.Done, $"Created {root}"));
        });
        await RunAsync("Config", () =>
        {
            AppConfig config = ToConfig(plan.Config);
            string what = $"{config.Hosts.Count} hosts, {config.Projects.Count} projects, {config.MysqlTargets.Count} databases, {(config.S3 == null ? "no S3" : "S3")}";
            if (JsonNode.DeepEquals(OwnConfig(), plan.Config))
            {
                return Task.FromResult((EStepState.Unchanged, what));
            }

            configStore.Edit(plan.Write);
            return Task.FromResult((EStepState.Done, what));
        });
        if (!file.HasS3)
        {
            await RunAsync("S3 storage", () => Task.FromResult((EStepState.Skipped, S3Effect(configStore.Config))));
        }

        if (!file.HasNotifications)
        {
            await RunAsync("Notifications", () => Task.FromResult((EStepState.Skipped, NotificationsEffect(configStore.Config))));
        }

        await RunAsync("SSH keys", async () =>
        {
            if (!file.HasKeys)
            {
                return (EStepState.Skipped, KeysEffect(home.KeyNames()));
            }

            List<string> written = [], removed = [];
            await folder.ChangeAsync(current =>
            {
                WriteKeys(current, file, request.KeepOtherKeys, written, removed);
                return Task.CompletedTask;
            });
            if (file.Ssh.DefaultKey is { } name && SshHome.Of(configStore.Config).DefaultKey != name)
            {
                await keys.SetDefaultAsync(name); // further keys are here, so it has to be said which one it is
            }

            string detail = file.Ssh.Keys!.Count == 0 ? "None in the file" : string.Join(", ", file.Ssh.Keys.Select(key => key.Name + (key.Name == file.Ssh.DefaultKey ? " (default)" : "")));
            detail += removed.Count == 0 ? "" : $". Removed: {string.Join(", ", removed)} (in the backup)";
            return (written.Count + removed.Count > 0 ? EStepState.Done : EStepState.Unchanged, detail);
        });
        await RunAsync("Trusted host keys", async () =>
        {
            string own = "", text = "";
            bool changed = false;
            await folder.ChangeAsync(current =>
            {
                own = SshFolder.ReadOrEmpty(current.KnownHostsFile);
                text = KnownHostsFor(file, own);
                changed = own != text;
                if (changed)
                {
                    SshFiles.Write(current.KnownHostsFile, text);
                }

                return Task.CompletedTask;
            });
            return (changed ? EStepState.Done : EStepState.Unchanged, $"{HostKeys.ParseAll(text).Count} keys{(!file.HasKeys && own.Length > 0 ? ", with the ones this PC had" : "")}");
        });
        await RunAsync("SSH config", async () =>
        {
            await folder.WriteConfigAsync(); // the steps before have done it; this is for the one time they had nothing to do
            SshHome current = SshHome.Of(configStore.Config);
            return SshFolder.IsConfigCurrent(configStore.Config, current)
                ? (EStepState.Done, current.ConfigFile)
                : throw new IOException($"{current.ConfigFile} could not be brought up to date.");
        });
        await RunAsync("Terminal alias", async () =>
        {
            if (file.Ssh.Alias is not { } wanted)
            {
                return (EStepState.Skipped, "The other PC had none");
            }

            AliasStatus before = await alias.GetStatusAsync();
            IReadOnlyList<EAliasShell> shells = ChooseShells(file, before);
            if (shells.Count == 0)
            {
                return (EStepState.Skipped, "No shell was found on this PC");
            }

            bool unchanged = before.Name == wanted.Name && before.WithCopy == wanted.WithCopy
                                                        && before.Shells.All(shell => shell.State == (shells.Contains(shell.Id) ? EAliasState.Set : EAliasState.NotSet));
            AliasStatus after = unchanged ? before : await alias.ApplyAsync(new AliasRequest(wanted.Name, wanted.WithCopy, shells));
            return (unchanged ? EStepState.Unchanged : EStepState.Done,
                $"{after.Name} in {string.Join(", ", after.Shells.Where(shell => shells.Contains(shell.Id)).Select(shell => shell.Title))}; works in new terminals");
        });

        return new ImportResult(ok, steps, await FindTodoAsync(ok, file, plan.BackupsSwitchedOff), plan.Review, backupDir);

        async Task RunAsync(string title, Func<Task<(EStepState State, string Detail)>> step)
        {
            if (!ok)
            {
                steps.Add(new ImportStep(title, EStepState.Skipped, "Not tried"));
                return;
            }

            try
            {
                (EStepState state, string detail) = await step();
                steps.Add(new ImportStep(title, state, detail));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                steps.Add(new ImportStep(title, EStepState.Failed, e.Message));
                ok = false;
            }
        }
    }

    private async Task<Plan> MakePlanAsync(ImportRequest request)
    {
        string text = await ReadAsync(request);
        ExportFile file = ExportFile.Parse(text);
        JsonObject? own = OwnConfig();
        List<ReviewItem> review = [];
        List<string> problems = [];
        if (configStore.Current is { Status: EConfigStatus.Invalid } broken)
        {
            problems.Add($"This PC has a config file that cannot be read. Correct it, or move it away: {paths.ConfigFile} ({broken.Error})");
        }

        AppConfig exported;
        try
        {
            file = file with { Projects = file.Projects.DistinctBy(project => project.Id).ToList() };
            exported = ToConfig(ExportFile.Assemble(file.Config, file.Projects));
        }
        catch (JsonException e)
        {
            throw ApiException.BadRequest($"The config in this export cannot be read: {e.Message}");
        }

        string root = Choose(request.ProjectsRoot, configStore.Config.ProjectsRoot) ?? ConfigPortability.SuggestProjectsRoot(file.Source.ProjectsRoot, OperatingSystem.IsWindows());
        string sshDir = KeepsOwnSsh(file) ? configStore.Config.Ssh.Dir
            : Choose(request.SshDir, null) ?? (file.HasKeys ? SuggestSshDir(exported.Ssh.Dir) : configStore.Config.Ssh.Dir);
        file = file with { Projects = PreferRepositories(file, root, review) };
        JsonObject config = ConfigPortability.Adapt(
            KeepOwnParts(ExportFile.Assemble(file.Config, file.Projects), file, own, sshDir, root), root, sshDir, paths.DefaultSshDir, own?["tools"] as JsonObject, OperatingSystem.IsWindows(), path => File.Exists(AppPaths.Expand(path, root)), review);
        IReadOnlyList<string> backupsSwitchedOff = SwitchOffBackups(config, own);
        try
        {
            AppConfig adapted = ToConfig(config);
            ConfigValidator.Validate(adapted, config.ToJsonString());
            foreach (ProjectConfig project in adapted.Projects)
            {
                if (ProjectValidator.FindFatal(project) is { } problem)
                {
                    throw new ConfigException($"projects/{project.Id}: {problem}");
                }
            }

            review.InsertRange(0, ConfigPortability.FindAbsolute(adapted));
        }
        catch (ConfigException e)
        {
            problems.Add($"The config in this export is not usable: {e.Message}");
        }

        if (root[0] != '~' && !Path.IsPathFullyQualified(root))
        {
            problems.Add($"Projects root: \"{root}\" must be an absolute path, or start with ~");
        }
        else if (File.Exists(AppPaths.Expand(root)))
        {
            problems.Add($"Projects root: {AppPaths.Expand(root)} is a file, not a folder");
        }

        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (ExportedKey key in file.Ssh.Keys ?? [])
        {
            string? problem = SshKeyName.FindProblem(key.Name)
                              ?? (!names.Add(key.Name) ? $"The key \"{key.Name}\" is in the file twice."
                                  : key.PrivateKey?.TrimStart().StartsWith("-----BEGIN ") != true ? $"The private key of \"{key.Name}\" is damaged."
                                  : PublicKey.Parse(key.PublicKey ?? "") == null ? $"The public key of \"{key.Name}\" is damaged."
                                  : null);
            if (problem != null)
            {
                problems.Add(problem);
            }
        }

        return new Plan(ExportFile.FingerprintOf(text), file, root, sshDir, config, review, problems) { BackupsSwitchedOff = backupsSwitchedOff };

        static string? Choose(string? first, string? second) => !string.IsNullOrWhiteSpace(first) ? first.Trim() : string.IsNullOrWhiteSpace(second) ? null : second.Trim();
    }

    /// <summary>A definition that is in a repository on this PC already is the one that counts: it came with the repository.</summary>
    private static IReadOnlyList<ExportedProject> PreferRepositories(ExportFile file, string root, List<ReviewItem> review)
    {
        Dictionary<string, string> places = (file.Config["projects"] as JsonArray ?? []).OfType<JsonObject>().Where(entry => entry["file"] != null)
            .ToDictionary(entry => entry["id"]?.ToString() ?? "", entry => entry["file"]!.ToString());
        return file.Projects.Select(project =>
        {
            if (!places.TryGetValue(project.Id, out string? place))
            {
                return project;
            }

            string path = AppPaths.Expand(place.Replace('\\', '/'), root);
            if (!File.Exists(path))
            {
                review.Add(new ReviewItem($"projects/{project.Id}", place, "its definition belongs to a repository that is not on this PC yet. Until then a copy is used"));
                return project;
            }

            try
            {
                JsonObject here = ExportService.ParseConfig(File.ReadAllText(path));
                if (!JsonNode.DeepEquals(here, project.Definition))
                {
                    review.Add(new ReviewItem($"projects/{project.Id}", place, "the repository on this PC has another version of its definition; that one is used"));
                }

                return project with { Definition = here };
            }
            catch (Exception e) when (e is JsonException or ApiException or IOException)
            {
                review.Add(new ReviewItem($"projects/{project.Id}", place, $"the definition in the repository on this PC cannot be read: {e.Message}"));
                return project;
            }
        }).ToList();
    }

    private static async Task<string> ReadAsync(ImportRequest request)
    {
        const string tooLarge = "This is not a DCX Ops export: it is larger than 20 MB.";
        if (request.Content != null)
        {
            return request.Content.Length <= MaxLength ? request.Content : throw ApiException.BadRequest(tooLarge);
        }

        if (string.IsNullOrWhiteSpace(request.Path))
        {
            throw ApiException.BadRequest("Choose the export file.");
        }

        var file = new FileInfo(AppPaths.Expand(request.Path.Trim(), "~"));
        if (!file.Exists)
        {
            throw ApiException.BadRequest(Directory.Exists(file.FullName) ? $"{file.FullName} is a folder. Enter the file in it." : $"There is no file {file.FullName}");
        }

        try
        {
            return file.Length <= MaxLength ? await File.ReadAllTextAsync(file.FullName) : throw ApiException.BadRequest(tooLarge);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw ApiException.BadRequest($"{file.FullName} cannot be read: {e.Message}");
        }
    }

    /// <summary>As it will be read here: without "ssh.dir", the folder is the default of this instance.</summary>
    private AppConfig ToConfig(JsonObject json)
    {
        AppConfig config = ExportService.ToConfig(json);
        config.Ssh.Default = paths.DefaultSshDir;
        return config;
    }

    /// <summary>An absolute folder of the other PC means nothing here; everything else does.</summary>
    private string SuggestSshDir(string exported)
    {
        if (!ConfigPortability.IsAbsolute(exported))
        {
            return OperatingSystem.IsWindows() ? exported : exported.Replace('\\', '/');
        }

        return configStore.Current.Status == EConfigStatus.Ok ? configStore.Config.Ssh.Dir : paths.DefaultSshDir;
    }

    /// <summary>With the definitions in it. Null without a config file, or with one that cannot be read.</summary>
    private JsonObject? OwnConfig() => configStore.Current is { Status: EConfigStatus.Ok } snapshot
        ? ExportFile.Assemble(ExportService.ParseConfig(File.ReadAllText(paths.ConfigFile)), ExportService.ReadProjects(snapshot)) : null;

    /// <summary>The shells it was in, as far as this PC has them; none of them: the ones in use here. Where it is already, it stays.</summary>
    private static IReadOnlyList<EAliasShell> ChooseShells(ExportFile file, AliasStatus here)
    {
        List<AliasShellStatus> same = here.Shells.Where(shell => file.Source.Os == ExportFile.ThisOs && file.Ssh.Alias!.Shells.Contains(shell.Id)).ToList();
        IEnumerable<AliasShellStatus> chosen = same.Count > 0 ? same : here.Shells.Where(shell => shell.Suggested);
        return chosen.Concat(here.Shells.Where(shell => shell.State is EAliasState.Set or EAliasState.Outdated)).Select(shell => shell.Id).Distinct().ToList();
    }

    // ---- parts the file does not hold

    /// <summary>Without keys for another folder, the one with the keys of this PC has to stay in use.</summary>
    private bool KeepsOwnSsh(ExportFile file) => !file.HasKeys && configStore.Current.Status == EConfigStatus.Ok;

    /// <summary>Puts what this PC has in place of what is missing, so that everything after this sees no difference there.</summary>
    /// <param name="config">Is changed.</param>
    private JsonObject KeepOwnParts(JsonObject config, ExportFile file, JsonObject? own, string sshDir, string root)
    {
        if (!file.HasS3)
        {
            Put("s3", own?["s3"]);
        }

        if (!file.HasNotifications)
        {
            Put("notifications", own?["notifications"]);
        }

        if (KeepsOwnSsh(file))
        {
            Put("ssh", own?["ssh"]);
        }
        else if (!file.HasKeys && config["ssh"] is JsonObject ssh && ssh["defaultKey"]?.ToString() is { } name
                 && SshFolder.FindKey(new SshHome(AppPaths.Expand(sshDir, root)), name) == null)
        {
            // Otherwise the first key that is added here would not become the default, and the hosts without a key of their own had none.
            ssh.Remove("defaultKey");
        }

        return config;

        void Put(string name, JsonNode? value)
        {
            config.Remove(name);
            if (value != null)
            {
                config[name] = value.DeepClone();
            }
        }
    }

    /// <summary>
    /// An import must not make this PC start dumping servers by itself. Only a schedule that runs here already, for the very same target, goes on.
    /// </summary>
    /// <param name="config">Is changed.</param>
    /// <returns>The names of the targets.</returns>
    private static IReadOnlyList<string> SwitchOffBackups(JsonObject config, JsonObject? own)
    {
        List<string> names = [];
        foreach (JsonObject target in (config["mysqlTargets"] as JsonArray ?? []).OfType<JsonObject>())
        {
            string? name = target["name"]?.ToString();
            bool isHereAlready = (own?["mysqlTargets"] as JsonArray ?? []).Any(entry => entry?["name"]?.ToString() == name && JsonNode.DeepEquals(entry, target));
            if (target["backup"] is JsonObject backup && backup["enabled"] is JsonValue value && value.TryGetValue(out bool enabled) && enabled && !isHereAlready)
            {
                backup["enabled"] = false;
                names.Add(name ?? "");
            }
        }

        return names;
    }

    private static IReadOnlyList<OmittedPart> DescribeOmitted(ExportFile file, IReadOnlyList<string> ownKeys, AppConfig config)
    {
        List<OmittedPart> parts = [];
        if (!file.HasKeys)
        {
            parts.Add(new OmittedPart(ExportPart.SshKeys, KeysEffect(ownKeys)));
        }

        if (!file.HasS3)
        {
            parts.Add(new OmittedPart(ExportPart.S3, S3Effect(config)));
        }

        if (!file.HasNotifications)
        {
            parts.Add(new OmittedPart(ExportPart.Notifications, NotificationsEffect(config)));
        }

        return parts;
    }

    private static string KeysEffect(IReadOnlyList<string> own) =>
        own.Count > 0 ? $"Not in the file. The keys of this PC stay as they are: {string.Join(", ", own)}" : "Not in the file, and this PC has none yet";

    /// <param name="config">The one after the import; it has the settings of this PC then.</param>
    private static string S3Effect(AppConfig config) =>
        HasS3(config) ? "Not in the file. The settings of this PC stay as they are" : "Not in the file, and this PC has none yet";

    /// <param name="config">As for <see cref="S3Effect"/>.</param>
    private static string NotificationsEffect(AppConfig config) => config.Notifications is { Channels: { Count: > 0 } channels }
        ? $"Not in the file. The channels of this PC stay as they are: {string.Join(", ", channels.Select(channel => channel.Name))}" : "Not in the file, and this PC has none yet";

    private static bool HasS3(AppConfig config) => !string.IsNullOrEmpty(config.S3?.Bucket);

    /// <summary>
    /// With keys, the trust of the other PC replaces the one here. Without, the ssh folder stays as it is and only hosts it knows nothing
    /// about are added.
    /// </summary>
    private static string KnownHostsFor(ExportFile file, string own)
    {
        if (file.Ssh.KnownHosts == null)
        {
            return own;
        }

        string exported = file.Ssh.KnownHosts.Length > 0 ? ConfigPortability.NormalizeKeyText(file.Ssh.KnownHosts) : "";
        if (file.HasKeys || own.Length == 0)
        {
            return exported;
        }

        HashSet<string> known = Lines(own).Select(HostOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string added = string.Concat(Lines(exported).Where(line => !known.Contains(HostOf(line))).Select(line => line + "\n"));
        return added.Length == 0 ? own : own + (own.EndsWith('\n') ? "" : "\n") + added;

        static IEnumerable<string> Lines(string text) => text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && line[0] != '#');
        static string HostOf(string line) => line.Split(' ', 2)[0];
    }

    /// <summary>"New" when something is only added.</summary>
    private static EChange CompareKnownHosts(ExportFile file, string own)
    {
        string after = KnownHostsFor(file, own);
        return !file.HasKeys && own != after ? EChange.New : CompareText(own, after);
    }

    private static bool IsCurrent(SshHome home, ExportedKey key) =>
        home.KeyNames().Contains(key.Name) // with these capitals
        && File.ReadAllText(home.KeyFile(key.Name)) == ConfigPortability.NormalizeKeyText(key.PrivateKey)
        && File.ReadAllText(home.PublicKeyFile(key.Name)) == ConfigPortability.NormalizeKeyText(key.PublicKey);

    private bool IsAllThere(Plan plan, SshHome home, bool keepOthers)
    {
        IReadOnlyList<string> names = home.KeyNames();
        string knownHosts = SshFolder.ReadOrEmpty(home.KnownHostsFile);
        return JsonNode.DeepEquals(OwnConfig(), plan.Config)
               && (plan.File.Ssh.Keys is not { } wanted || (wanted.All(key => IsCurrent(home, key)) && (keepOthers || names.Count == wanted.Count)))
               && KnownHostsFor(plan.File, knownHosts) == knownHosts;
    }

    private static void WriteKeys(SshHome home, ExportFile file, bool keepOthers, List<string> written, List<string> removed)
    {
        IReadOnlyList<ExportedKey> keys = file.Ssh.Keys!;
        foreach (string name in home.KeyNames())
        {
            ExportedKey? replacement = keys.FirstOrDefault(key => key.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            // "Work" and "work" are one file on some systems, and it would keep its old capitals.
            if (replacement != null ? replacement.Name != name : !keepOthers)
            {
                File.Delete(home.KeyFile(name));
                File.Delete(home.PublicKeyFile(name));
                if (replacement == null)
                {
                    removed.Add(name);
                }
            }
        }

        foreach (ExportedKey key in keys.Where(key => !IsCurrent(home, key)))
        {
            SshFiles.Write(home.KeyFile(key.Name), ConfigPortability.NormalizeKeyText(key.PrivateKey));
            SshFiles.Write(home.PublicKeyFile(key.Name), ConfigPortability.NormalizeKeyText(key.PublicKey));
            written.Add(key.Name);
        }
    }

    /// <summary>The config file and the whole ssh folder, next to the config's other backups. Null when there is neither.</summary>
    private string? BackUp(SshHome home)
    {
        List<string> sshFiles = Directory.Exists(home.Dir) ? Directory.GetFiles(home.Dir).ToList() : [];
        bool hasConfig = File.Exists(paths.ConfigFile);
        if (!hasConfig && sshFiles.Count == 0)
        {
            return null;
        }

        string dir = Path.Combine(Path.GetDirectoryName(paths.ConfigFile)!, "backups", $"before-import-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
        SshFiles.Protect(new SshHome(dir));
        if (hasConfig)
        {
            SshFiles.Write(Path.Combine(dir, Path.GetFileName(paths.ConfigFile)), File.ReadAllBytes(paths.ConfigFile), isPrivate: true);
            List<ProjectFile> definitions = configStore.Current.ProjectFiles.Where(file => File.Exists(file.Path)).ToList();
            if (definitions.Count > 0)
            {
                string projects = Path.Combine(dir, "projects");
                SshFiles.Protect(new SshHome(projects));
                definitions.ForEach(file => SshFiles.Write(Path.Combine(projects, $"{file.Id}.json"), File.ReadAllBytes(file.Path), isPrivate: true));
            }
        }

        if (sshFiles.Count > 0)
        {
            string sshDir = Path.Combine(dir, "ssh");
            SshFiles.Protect(new SshHome(sshDir));
            sshFiles.ForEach(file => SshFiles.Write(Path.Combine(sshDir, Path.GetFileName(file)), File.ReadAllBytes(file), isPrivate: true));
        }

        return dir;
    }

    private async Task<IReadOnlyList<TodoItem>> FindTodoAsync(bool ok, ExportFile file, IReadOnlyList<string> backupsSwitchedOff)
    {
        if (!ok)
        {
            return [new TodoItem("Correct what the failed step says, then import again. What is done already is recognized and stays.")];
        }

        const string hostsPage = "/general/hosts", hostsTitle = "Hosts / SSH";
        List<TodoItem> todo = [];
        AppConfig config = configStore.Config;
        bool needsMysql = config.MysqlTargets.Any(target => target.Mode == EMysqlMode.Direct && config.IsLocalHost(target.Host));
        todo.AddRange((await tools.DescribeAllAsync()).Where(tool => !tool.Found && (needsMysql || !tool.Name.StartsWith("mysql")))
            .Select(tool => new TodoItem($"{tool.Name} is not installed ({tool.Purpose}). {tool.InstallHint}")));

        SshHome home = SshHome.Of(config);
        string knownHosts = SshFolder.ReadOrEmpty(home.KnownHostsFile);
        List<HostConfig> hosts = config.Hosts.Where(host => host.Kind != EHostKind.Local && SshHosts.FindProblem(config, host) == null).ToList();
        foreach (IGrouping<string, HostConfig> group in hosts.GroupBy(host => home.KeyOf(host) ?? ""))
        {
            string names = string.Join(", ", group.Select(host => host.Name));
            if (group.Key == "")
            {
                string before = file is { HasKeys: false, Ssh.DefaultKey: { } name } ? $" The other PC used the key \"{name}\" there." : "";
                todo.Add(new TodoItem($"{names}: no ssh key yet.{before} The first key you add is used for all hosts without one of their own.", hostsPage, hostsTitle));
            }
            else if (SshFolder.FindKey(home, group.Key) == null)
            {
                todo.Add(new TodoItem($"{names}: the ssh key \"{group.Key}\" is not on this PC. Add a key with this name, or choose another one for the host.", hostsPage, hostsTitle));
            }
        }

        List<string> untrusted = hosts.Where(host => HostKeys.Find(knownHosts, HostKeys.NameOf(host)).Count == 0).Select(host => host.Name).ToList();
        if (untrusted.Count > 0)
        {
            todo.Add(new TodoItem($"{string.Join(", ", untrusted)}: the server is not trusted yet. Use \"Trust host key\".", hostsPage, hostsTitle));
        }

        if (!file.HasS3 && !HasS3(config))
        {
            todo.Add(new TodoItem("S3 storage is not set up; the file did not hold it. Until then dumps stay on this PC.", "/general/settings#s3", "S3 storage"));
        }

        // Only when the other PC had some: an older app did not say.
        if (file.Omitted?.Contains(ExportPart.Notifications) == true && config.Notifications is not { Channels.Count: > 0 })
        {
            todo.Add(new TodoItem("No notification channel is set up; the file did not hold them. Until then no messages are sent.", "/general/settings#notifications", "Notifications"));
        }

        if (backupsSwitchedOff.Count > 0)
        {
            todo.Add(new TodoItem($"{(backupsSwitchedOff.Count == 1 ? "1 backup schedule was" : $"{backupsSwitchedOff.Count} backup schedules were")} imported switched off: {string.Join(", ", backupsSwitchedOff)}. Switch them on if this PC is to make the backups, and off on the other one.",
                "/general/databases", "Databases"));
        }

        // Also what the export blanked, because it held a key that was left out.
        List<string> open = configStore.Current.Warnings.Where(warning => warning.Contains(ConfigValidator.Placeholder)).Select(warning => warning.Split(": ")[0]).ToList();
        if (open.Count > 0)
        {
            todo.Add(new TodoItem($"Still {ConfigValidator.Placeholder}, to be filled in: {string.Join(", ", open.Take(8))}{(open.Count > 8 ? $" and {open.Count - 8} more" : "")}.", "/general/settings", "Settings"));
        }

        int missing = (await repos.InspectAsync(config)).Repos.Count(repo => repo.State == ERepoState.Missing);
        if (missing > 0)
        {
            todo.Add(new TodoItem($"{(missing == 1 ? "1 repository is" : $"{missing} repositories are")} not on this PC yet: \"Set up all missing\" below."));
        }

        return todo;
    }

    // ---- comparing

    internal static IReadOnlyList<SectionChange> Compare(JsonObject? own, JsonObject imported)
    {
        List<SectionChange> changes = [];
        foreach (string name in imported.Select(item => item.Key).Concat((own ?? []).Select(item => item.Key)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            JsonNode? before = own?[name], after = imported[name];
            EChange state = JsonNode.DeepEquals(before, after) ? EChange.Same : before == null ? EChange.New : after == null ? EChange.Removed : EChange.Changed;
            Dictionary<string, JsonNode?> old = Parts(before), now = Parts(after);
            changes.Add(new SectionChange(name, state,
                now.Keys.Where(key => !old.ContainsKey(key)).ToList(),
                now.Where(part => old.TryGetValue(part.Key, out JsonNode? value) && !JsonNode.DeepEquals(value, part.Value)).Select(part => part.Key).ToList(),
                old.Keys.Where(key => !now.ContainsKey(key)).ToList()));
        }

        return changes;
    }

    /// <summary>Entries of a list by their id or name, or the fields of an object.</summary>
    private static Dictionary<string, JsonNode?> Parts(JsonNode? node)
    {
        Dictionary<string, JsonNode?> parts = [];
        if (node is JsonObject fields)
        {
            foreach ((string name, JsonNode? value) in fields)
            {
                parts[name] = value;
            }
        }

        foreach (JsonNode? item in node as JsonArray ?? [])
        {
            parts[(item as JsonObject)?["id"]?.ToString() ?? (item as JsonObject)?["name"]?.ToString() ?? $"{parts.Count + 1}"] = item;
        }

        return parts;
    }

    private static EChange CompareText(string before, string after) =>
        before == after ? EChange.Same : before.Length == 0 ? EChange.New : after.Length == 0 ? EChange.Removed : EChange.Changed;
}
