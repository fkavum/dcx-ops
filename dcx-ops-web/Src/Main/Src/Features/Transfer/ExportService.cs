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

    public async Task<ExportFile> CreateAsync()
    {
        if (configStore.Current is { Status: EConfigStatus.Invalid } broken)
        {
            throw ApiException.Conflict($"The config file cannot be read, so it cannot be exported. Correct it first: {broken.Error}");
        }

        AppConfig config = configStore.Config;
        SshHome home = SshHome.Of(config);
        string text = File.Exists(paths.ConfigFile) ? await File.ReadAllTextAsync(paths.ConfigFile) : "{}";
        return new ExportFile
        {
            Format = ExportFile.FormatName,
            Version = ExportFile.CurrentVersion,
            ExportedAt = DateTime.UtcNow,
            AppVersion = ExportFile.ThisAppVersion,
            Source = new ExportSource(ExportFile.ThisOs, ExportFile.OsDescription, Environment.MachineName,
                string.IsNullOrWhiteSpace(config.ProjectsRoot) ? ConfigPaths.LocalRoot(config) : config.ProjectsRoot.Trim()),
            Config = ParseConfig(text),
            Ssh = new ExportedSsh(
                home.DefaultKey,
                home.KeyNames().Select(name => new ExportedKey(name, File.ReadAllText(home.KeyFile(name)), File.ReadAllText(home.PublicKeyFile(name)))).ToList(),
                SshFolder.ReadOrEmpty(home.KnownHostsFile),
                await FindAliasAsync()),
        };
    }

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

        ExportFile file = await CreateAsync();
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
        AppConfig config = ToConfig(file.Config);
        List<ReviewItem> review = [..ConfigPortability.FindAbsolute(config)];
        if (ConfigPortability.IsAbsolute(config.Ssh.Dir))
        {
            review.Add(new ReviewItem("ssh/dir", config.Ssh.Dir, "absolute path: the import suggests another folder"));
        }

        review.AddRange(config.Tools.Select(tool => new ReviewItem($"tools/{tool.Key}", tool.Value, "program path: taken over only when it exists on the other PC")));
        HashSet<string> keys = file.Ssh.Keys.Select(key => key.Name).ToHashSet();
        review.AddRange(config.Hosts.Where(host => !string.IsNullOrEmpty(host.Key) && !keys.Contains(host.Key))
            .Select(host => new ReviewItem($"hosts/{host.Name}/key", host.Key!, "there is no such ssh key, so it is not in the file")));
        review.AddRange(config.Projects.Where(project => project.Repos.Count == 0 && project.SharedRepos.Count == 0)
            .Select(project => new ReviewItem($"projects/{project.Id}/repos", "", "no repositories are listed, so \"Set up\" cannot bring this project to another PC")));
        return new ExportSummary(
            config.Hosts.Count(host => host.Kind != EHostKind.Local), config.Projects.Count,
            config.General.Scripts.Count + config.Projects.Sum(project => project.Scripts.Count), config.AllRepos().Count(), config.MysqlTargets.Count,
            !string.IsNullOrEmpty(config.S3?.Bucket), file.Ssh.Keys.Select(key => key.Name).ToList(), HostKeys.ParseAll(file.Ssh.KnownHosts).Count,
            file.Ssh.Alias?.Name, file.Source.ProjectsRoot, review);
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
