using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Ssh;
using Main.Features.Ssh.Alias;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Transfer;

/// <summary>Puts the whole setup of this PC into one file.</summary>
public sealed class ExportService(IConfigStore configStore, AppPaths paths, AliasService alias)
{
    private const string Extension = ".json";

    /// <param name="withoutSshKeys">Neither private nor public keys. Which key a host uses, the trusted host keys and the alias stay.</param>
    /// <param name="withoutS3">Nothing of the "s3" section.</param>
    /// <param name="withoutNotifications">Nothing of the "notifications" section.</param>
    public async Task<ExportFile> CreateAsync(bool withoutSshKeys = false, bool withoutS3 = false, bool withoutNotifications = false)
    {
        if (configStore.Current is { Status: EConfigStatus.Invalid } broken)
        {
            throw ApiException.Conflict($"The config file cannot be read, so it cannot be exported. Correct it first: {broken.Error}");
        }

        ConfigSnapshot snapshot = configStore.Current;
        if (snapshot.ProjectFiles.FirstOrDefault(file => file.State == EProjectFileState.Invalid) is { } unreadable)
        {
            throw ApiException.Conflict($"The definition of \"{unreadable.Id}\" cannot be read, so it cannot be exported. Correct it first: {unreadable.Path} ({unreadable.Error})");
        }

        AppConfig config = snapshot.Config;
        SshHome home = SshHome.Of(config);
        string text = File.Exists(paths.ConfigFile) ? await File.ReadAllTextAsync(paths.ConfigFile) : "{}";
        JsonObject main = ParseConfig(text);
        IReadOnlyList<ExportedProject> projects = ReadProjects(snapshot);
        List<ExportedKey> keys = home.KeyNames().Select(name => new ExportedKey(name, File.ReadAllText(home.KeyFile(name)), File.ReadAllText(home.PublicKeyFile(name)))).ToList();
        List<string> omitted = [];
        List<string> traces = [];
        if (withoutSshKeys)
        {
            omitted.Add(ExportPart.SshKeys);
            traces.Add(LeftOutParts.PrivateKeyMark);
            traces.AddRange(keys.Select(key => PublicKey.Parse(key.PublicKey)?.Data).OfType<string>());
        }

        if (withoutS3)
        {
            omitted.Add(ExportPart.S3);
            traces.AddRange(new[] { config.S3?.AccessKey, config.S3?.SecretKey }.OfType<string>());
            main.Remove("s3");
        }

        if (withoutNotifications)
        {
            omitted.Add(ExportPart.Notifications);
            traces.AddRange((config.Notifications?.Channels ?? []).SelectMany(channel => new[] { channel.BotToken, channel.WebhookUrl }).OfType<string>());
            main.Remove("notifications");
        }

        List<string> empty = [];
        if (!withoutS3 && main["s3"] == null)
        {
            empty.Add(ExportPart.S3);
        }

        if (!withoutNotifications && main["notifications"] == null)
        {
            empty.Add(ExportPart.Notifications);
        }

        return new ExportFile
        {
            Format = ExportFile.FormatName,
            Version = omitted.Count > 0 ? ExportFile.CurrentVersion : ExportFile.CompleteVersion,
            ExportedAt = DateTime.UtcNow,
            AppVersion = ExportFile.ThisAppVersion,
            Source = new ExportSource(ExportFile.ThisOs, ExportFile.OsDescription, Environment.MachineName,
                string.IsNullOrWhiteSpace(config.ProjectsRoot) ? ConfigPaths.LocalRoot(config) : config.ProjectsRoot.Trim()),
            Omitted = omitted.Count > 0 ? omitted : null,
            Empty = empty.Count > 0 ? empty : null,
            Blanked = LeftOutParts.Blank(main, projects, traces),
            Config = main,
            Projects = projects,
            Ssh = new ExportedSsh(
                home.DefaultKey,
                withoutSshKeys ? null : keys,
                SshFolder.ReadOrEmpty(home.KnownHostsFile),
                await FindAliasAsync()),
        };
    }

    public static IReadOnlyList<ExportedProject> ReadProjects(ConfigSnapshot snapshot) =>
        snapshot.ProjectFiles.Where(file => file.State is EProjectFileState.Ok or EProjectFileState.Copy).Select(file => new ExportedProject(file.Id, ParseConfig(File.ReadAllText(file.Path)))).ToList();

    public async Task<ExportResult> WriteAsync(ExportRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Folder))
        {
            throw ApiException.BadRequest("Choose the folder to export to.");
        }

        string folder = AppPaths.Expand(request.Folder.Trim(), "~");
        if (!Directory.Exists(folder))
        {
            throw ApiException.BadRequest($"There is no folder {folder}");
        }

        string name = request.FileName?.Trim() ?? "";
        if (name.Length == 0 || name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0 || name.Trim('.').Length == 0)
        {
            throw ApiException.BadRequest("Enter a file name, without a folder.");
        }

        name = name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? name : name + Extension;
        string path = Path.Combine(folder, name);
        if (Directory.Exists(path))
        {
            throw ApiException.BadRequest($"{path} is a folder.");
        }

        if (File.Exists(path) && !request.Overwrite)
        {
            throw ApiException.Conflict($"{path} is already there");
        }

        ExportFile file = await CreateAsync(request.WithoutSshKeys, request.WithoutS3, request.WithoutNotifications);
        try
        {
            SshFiles.Write(path, file.ToJson());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw ApiException.BadRequest($"Cannot write to {folder}: {e.Message}");
        }

        return new ExportResult(path, Summarize(file));
    }

    public static ExportSummary Summarize(ExportFile file)
    {
        AppConfig config = ToConfig(ExportFile.Assemble(file.Config, file.Projects));
        List<ReviewItem> review = [..file.Blanked, ..ConfigPortability.FindAbsolute(config)];
        if (ConfigPortability.IsAbsolute(config.Ssh.Dir))
        {
            review.Add(new ReviewItem("ssh/dir", config.Ssh.Dir, "absolute path: the import suggests another folder"));
        }

        review.AddRange(config.Tools.Select(tool => new ReviewItem($"tools/{tool.Key}", tool.Value, "program path: taken over only when it exists on the other PC")));
        List<string> keys = (file.Ssh.Keys ?? []).Select(key => key.Name).ToList();
        review.AddRange(config.Hosts.Where(host => file.HasKeys && !string.IsNullOrEmpty(host.Key) && !keys.Contains(host.Key))
            .Select(host => new ReviewItem($"hosts/{host.Name}/key", host.Key!, "there is no such ssh key, so it is not in the file")));
        HashSet<string> defined = file.Projects.Select(project => project.Id).ToHashSet();
        review.AddRange(config.Projects.Where(project => !defined.Contains(project.Id)).Select(project => new ReviewItem($"projects/{project.Id}", "", "its definition was not on that PC, so only its name is in the file")));
        review.AddRange(config.Projects.Where(project => defined.Contains(project.Id) && project.Repos.Count == 0 && project.SharedRepos.Count == 0)
            .Select(project => new ReviewItem($"projects/{project.Id}/repos", "", "no repositories are listed, so \"Set up\" cannot bring this project to another PC")));
        return new ExportSummary(
            config.Hosts.Count(host => host.Kind != EHostKind.Local), config.Projects.Count,
            config.General.Scripts.Count + config.Projects.Sum(project => project.Scripts.Count), config.AllRepos().Count(), config.MysqlTargets.Count,
            !string.IsNullOrEmpty(config.S3?.Bucket), config.Notifications?.Channels.Count ?? 0, keys, HostKeys.ParseAll(file.Ssh.KnownHosts ?? "").Count,
            file.Ssh.Alias?.Name, file.Source.ProjectsRoot,
            new[] { file.HasKeys ? null : ExportPart.SshKeys, file.HasS3 ? null : ExportPart.S3, file.HasNotifications ? null : ExportPart.Notifications }.OfType<string>().ToList(), review);
    }

    /// <summary>With the same rules as when the config file is loaded.</summary>
    public static AppConfig ToConfig(JsonObject config) => config.Deserialize<AppConfig>(AppJson.Options)!;

    public static JsonObject ParseConfig(string text) => JsonNode.Parse(
            text, new JsonNodeOptions { PropertyNameCaseInsensitive = true }, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
        ?? throw ApiException.Conflict("The config file holds no config object.");

    private async Task<ExportedAlias?> FindAliasAsync()
    {
        AliasStatus status = await alias.GetStatusAsync();
        List<EAliasShell> shells = status.Shells.Where(shell => shell.State is EAliasState.Set or EAliasState.Outdated).Select(shell => shell.Id).ToList();
        return shells.Count == 0 ? null : new ExportedAlias(status.Name, status.WithCopy, shells);
    }
}
