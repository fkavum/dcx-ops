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

    private static readonly string DefaultSshDir = new SshConfig().Dir;

    private readonly SemaphoreSlim _applyLock = new(1);

    /// <summary>The file, and what it means for this PC with the folders that were chosen.</summary>
    private sealed record Plan(
        string Fingerprint, ExportFile File, string ProjectsRoot, string SshDir, JsonObject Config, IReadOnlyList<ReviewItem> Review, IReadOnlyList<string> Problems)
    {
        public string ConfigText => Config.ToJsonString(AppJson.Indented) + "\n";
    }

    public async Task<ImportPreview> PreviewAsync(ImportRequest request)
    {
        Plan plan = await MakePlanAsync(request);
        ExportFile file = plan.File;
        AppConfig config = ExportService.ToConfig(plan.Config);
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
        List<string> otherKeys = ownKeys.Where(name => !file.Ssh.Keys.Any(key => key.Name.Equals(name, StringComparison.OrdinalIgnoreCase))).ToList();
        string knownHosts = home == null ? "" : SshFolder.ReadOrEmpty(home.KnownHostsFile);
        RepoReport folders = await repos.InspectAsync(config);
        IReadOnlyList<string> aliasShells = [];
        if (file.Ssh.Alias != null && home != null && configStore.Current.Status != EConfigStatus.Invalid)
        {
            AliasStatus status = await alias.GetStatusAsync();
            aliasShells = ChooseShells(file, status).Select(id => status.Shells.First(shell => shell.Id == id).Title).ToList();
        }

        return new ImportPreview(
            plan.Fingerprint, file.ExportedAt, file.AppVersion, file.Source, ExportService.Summarize(file), problems,
            File.Exists(paths.ConfigFile) || ownKeys.Count > 0,
            new FolderChoice(file.Source.ProjectsRoot, plan.ProjectsRoot, rootProblem == null, rootProblem),
            new FolderChoice(ExportService.ToConfig(file.Config).Ssh.Dir, plan.SshDir, home != null && Directory.Exists(home.Dir), sshProblem),
            Compare(OwnConfig(), plan.Config), file.Ssh.Keys.Select(Describe).ToList(), otherKeys,
            CompareText(knownHosts, KnownHostsOf(file)), file.Ssh.Alias?.Name, aliasShells,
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

            SshHome home = SshHome.Of(ExportService.ToConfig(plan.Config)); // the last check that can stop it before anything is changed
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
            AppConfig config = ExportService.ToConfig(plan.Config);
            string what = $"{config.Hosts.Count} hosts, {config.Projects.Count} projects, {config.MysqlTargets.Count} databases, {(config.S3 == null ? "no S3" : "S3")}";
            if (JsonNode.DeepEquals(OwnConfig(), plan.Config))
            {
                return Task.FromResult((EStepState.Unchanged, what));
            }

            configStore.Update(_ => plan.ConfigText);
            return Task.FromResult((EStepState.Done, what));
        });
        await RunAsync("SSH keys", async () =>
        {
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

            string detail = file.Ssh.Keys.Count == 0 ? "None in the file" : string.Join(", ", file.Ssh.Keys.Select(key => key.Name + (key.Name == file.Ssh.DefaultKey ? " (default)" : "")));
            detail += removed.Count == 0 ? "" : $". Removed: {string.Join(", ", removed)} (in the backup)";
            return (written.Count + removed.Count > 0 ? EStepState.Done : EStepState.Unchanged, detail);
        });
        await RunAsync("Trusted host keys", async () =>
        {
            string text = KnownHostsOf(file);
            bool changed = false;
            await folder.ChangeAsync(current =>
            {
                changed = SshFolder.ReadOrEmpty(current.KnownHostsFile) != text;
                if (changed)
                {
                    SshFiles.Write(current.KnownHostsFile, text);
                }

                return Task.CompletedTask;
            });
            return (changed ? EStepState.Done : EStepState.Unchanged, $"{HostKeys.ParseAll(text).Count} keys");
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

        return new ImportResult(ok, steps, await FindTodoAsync(ok), plan.Review, backupDir);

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
            exported = ExportService.ToConfig(file.Config);
        }
        catch (JsonException e)
        {
            throw ApiException.BadRequest($"The config in this export cannot be read: {e.Message}");
        }

        string root = Choose(request.ProjectsRoot, configStore.Config.ProjectsRoot) ?? ConfigPortability.SuggestProjectsRoot(file.Source.ProjectsRoot, OperatingSystem.IsWindows());
        string sshDir = Choose(request.SshDir, null) ?? SuggestSshDir(exported.Ssh.Dir);
        JsonObject config = ConfigPortability.Adapt(
            file.Config, root, sshDir, DefaultSshDir, own?["tools"] as JsonObject, OperatingSystem.IsWindows(), path => File.Exists(AppPaths.Expand(path, root)), review);
        try
        {
            AppConfig adapted = ExportService.ToConfig(config);
            ConfigValidator.Validate(adapted, config.ToJsonString());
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
        foreach (ExportedKey key in file.Ssh.Keys)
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

        return new Plan(ExportFile.FingerprintOf(text), file, root, sshDir, config, review, problems);

        static string? Choose(string? first, string? second) => !string.IsNullOrWhiteSpace(first) ? first.Trim() : string.IsNullOrWhiteSpace(second) ? null : second.Trim();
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

    /// <summary>An absolute folder of the other PC means nothing here; everything else does.</summary>
    private string SuggestSshDir(string exported)
    {
        if (!ConfigPortability.IsAbsolute(exported))
        {
            return OperatingSystem.IsWindows() ? exported : exported.Replace('\\', '/');
        }

        return configStore.Current.Status == EConfigStatus.Ok ? configStore.Config.Ssh.Dir : DefaultSshDir;
    }

    /// <summary>Null without a config file, or with one that cannot be read.</summary>
    private JsonObject? OwnConfig() =>
        configStore.Current.Status == EConfigStatus.Ok ? ExportService.ParseConfig(File.ReadAllText(paths.ConfigFile)) : null;

    /// <summary>The shells it was in, as far as this PC has them; none of them: the ones in use here. Where it is already, it stays.</summary>
    private static IReadOnlyList<EAliasShell> ChooseShells(ExportFile file, AliasStatus here)
    {
        List<AliasShellStatus> same = here.Shells.Where(shell => file.Source.Os == ExportFile.ThisOs && file.Ssh.Alias!.Shells.Contains(shell.Id)).ToList();
        IEnumerable<AliasShellStatus> chosen = same.Count > 0 ? same : here.Shells.Where(shell => shell.Suggested);
        return chosen.Concat(here.Shells.Where(shell => shell.State is EAliasState.Set or EAliasState.Outdated)).Select(shell => shell.Id).Distinct().ToList();
    }

    private static string KnownHostsOf(ExportFile file) => file.Ssh.KnownHosts is { Length: > 0 } text ? ConfigPortability.NormalizeKeyText(text) : "";

    private static bool IsCurrent(SshHome home, ExportedKey key) =>
        home.KeyNames().Contains(key.Name) // with these capitals
        && File.ReadAllText(home.KeyFile(key.Name)) == ConfigPortability.NormalizeKeyText(key.PrivateKey)
        && File.ReadAllText(home.PublicKeyFile(key.Name)) == ConfigPortability.NormalizeKeyText(key.PublicKey);

    private bool IsAllThere(Plan plan, SshHome home, bool keepOthers)
    {
        IReadOnlyList<string> names = home.KeyNames();
        return JsonNode.DeepEquals(OwnConfig(), plan.Config) && plan.File.Ssh.Keys.All(key => IsCurrent(home, key))
                                                             && (keepOthers || names.Count == plan.File.Ssh.Keys.Count)
                                                             && SshFolder.ReadOrEmpty(home.KnownHostsFile) == KnownHostsOf(plan.File);
    }

    private static void WriteKeys(SshHome home, ExportFile file, bool keepOthers, List<string> written, List<string> removed)
    {
        foreach (string name in home.KeyNames())
        {
            ExportedKey? replacement = file.Ssh.Keys.FirstOrDefault(key => key.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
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

        foreach (ExportedKey key in file.Ssh.Keys.Where(key => !IsCurrent(home, key)))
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
        }

        if (sshFiles.Count > 0)
        {
            string sshDir = Path.Combine(dir, "ssh");
            SshFiles.Protect(new SshHome(sshDir));
            sshFiles.ForEach(file => SshFiles.Write(Path.Combine(sshDir, Path.GetFileName(file)), File.ReadAllBytes(file), isPrivate: true));
        }

        return dir;
    }

    private async Task<IReadOnlyList<string>> FindTodoAsync(bool ok)
    {
        if (!ok)
        {
            return ["Correct what the failed step says, then import again. What is done already is recognized and stays."];
        }

        List<string> todo = [];
        AppConfig config = configStore.Config;
        bool needsMysql = config.MysqlTargets.Any(target => target.Mode == EMysqlMode.Direct && config.IsLocalHost(target.Host));
        todo.AddRange((await tools.DescribeAllAsync()).Where(tool => !tool.Found && (needsMysql || !tool.Name.StartsWith("mysql")))
            .Select(tool => $"{tool.Name} is not installed ({tool.Purpose}). {tool.InstallHint}"));

        SshHome home = SshHome.Of(config);
        string knownHosts = SshFolder.ReadOrEmpty(home.KnownHostsFile);
        List<HostConfig> hosts = config.Hosts.Where(host => host.Kind != EHostKind.Local && SshHosts.FindProblem(config, host) == null).ToList();
        AddHosts("has no ssh key. Add or choose one on General / Hosts / SSH.", host => home.KeyOf(host) is not { } key || SshFolder.FindKey(home, key) == null);
        AddHosts("is not trusted yet. Use \"Trust host key\" on General / Hosts / SSH.", host => HostKeys.Find(knownHosts, HostKeys.NameOf(host)).Count == 0);

        int missing = (await repos.InspectAsync(config)).Repos.Count(repo => repo.State == ERepoState.Missing);
        if (missing > 0)
        {
            todo.Add($"{missing} repositories are not on this PC yet: \"Set up all missing\" below.");
        }

        return todo;

        void AddHosts(string what, Func<HostConfig, bool> applies)
        {
            List<string> names = hosts.Where(applies).Select(host => host.Name).ToList();
            if (names.Count > 0)
            {
                todo.Add($"{string.Join(", ", names)} {what}");
            }
        }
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
