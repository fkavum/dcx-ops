using System.Text.Json.Serialization;
using Main.Core.Common;

namespace Main.Core.Config;

/// <summary>
/// Everything the app knows: config/local.config.json, which belongs to this PC, with the projects of their own files filled in
/// (see <see cref="ConfigDocuments"/>). The fields are documented in config/example.config.json and config/example.project.json; a new one
/// goes there and to dcx-ops-client/src/api/types.ts. Values marked [Secret] never leave the backend unmasked.
/// </summary>
public sealed class AppConfig
{
    /// <summary>
    /// The folder on this PC that holds the projects: absolute, or starting with "~". Every relative path of the config starts
    /// here, see <see cref="ConfigPaths"/>. Default: the home folder.
    /// </summary>
    public string ProjectsRoot { get; set; } = "";

    public List<HostConfig> Hosts { get; set; } = [];

    /// <summary>In the file only the id of each, and where its definition is. Here the definitions that could be read.</summary>
    public List<ProjectConfig> Projects { get; set; } = [];

    public GeneralConfig General { get; set; } = new();
    public List<MysqlTargetConfig> MysqlTargets { get; set; } = [];
    public DatabaseViewerConfig DatabaseViewer { get; set; } = new();
    public S3Config? S3 { get; set; }

    /// <summary>Null when nothing was set up yet.</summary>
    public NotificationsConfig? Notifications { get; set; }

    public StatusChecksConfig StatusChecks { get; set; } = new();
    public JobHistoryConfig JobHistory { get; set; } = new();
    public SshConfig Ssh { get; set; } = new();

    /// <summary>Tool name to absolute path, for tools the resolver does not find by itself.</summary>
    public Dictionary<string, string> Tools { get; set; } = [];

    public HostConfig? FindHost(string? name) => Hosts.FirstOrDefault(host => host.Name == name);
    public ProjectConfig? FindProject(string? id) => Projects.FirstOrDefault(project => project.Id == id);
    public MysqlTargetConfig? FindMysqlTarget(string? name) => MysqlTargets.FirstOrDefault(target => target.Name == name);

    /// <summary>Every repository with the project it belongs to; null for the ones of <see cref="General"/>.</summary>
    public IEnumerable<(ProjectConfig? Project, RepoConfig Repo)> AllRepos() =>
        General.Repos.Select(repo => ((ProjectConfig?)null, repo)).Concat(Projects.SelectMany(project => project.Repos.Select(repo => ((ProjectConfig?)project, repo))));

    /// <summary>True for an empty host reference, for a host of kind "local", and for "local" itself when no host is called that.</summary>
    public bool IsLocalHost(string? name) =>
        string.IsNullOrEmpty(name) || (FindHost(name) is { } host ? host.Kind == EHostKind.Local : name.Equals(EnvironmentConfig.LocalName, StringComparison.OrdinalIgnoreCase));

    /// <summary>The host a script runs on: the one it names, or that of its environment. Null for this PC.</summary>
    /// <param name="project">Null for a script of <see cref="General"/>.</param>
    /// <exception cref="ApiException">The environment is not there, or has no host.</exception>
    public string? HostOf(ProjectConfig? project, ScriptConfig script)
    {
        if (string.IsNullOrEmpty(script.Environment))
        {
            return string.IsNullOrEmpty(script.Host) ? null : script.Host;
        }

        EnvironmentConfig environment = project?.FindEnvironment(script.Environment)
                                        ?? throw ApiException.BadRequest($"{script.Name}: there is no environment \"{script.Environment}\" in this project.");
        return HostOf(environment);
    }

    /// <summary>Null for this PC.</summary>
    /// <exception cref="ApiException">It has no host.</exception>
    public string? HostOf(EnvironmentConfig environment) => environment.IsLocal ? null
        : string.IsNullOrEmpty(environment.Host) ? throw ApiException.BadRequest($"The environment \"{environment.Name}\" has no host yet. Choose one in its settings.")
        : IsLocalHost(environment.Host) ? null : environment.Host;
}

public enum EHostKind
{
    /// <summary>This PC.</summary>
    Local,

    /// <summary>A server reached over ssh.</summary>
    Remote,

    /// <summary>A git server: gets a key and an ssh alias, but no shell, logs or databases.</summary>
    Git,
}

public sealed class HostConfig
{
    public string Name { get; set; } = "";
    public EHostKind Kind { get; set; } = EHostKind.Remote;

    /// <summary>
    /// A word of the user's own for what this machine is, e.g. "prod". Shown beside the name where a machine is chosen; a script gets it with an
    /// argument of the type <see cref="EScriptArgType.HostLabel"/>. The app itself concludes nothing from it. Empty: none.
    /// </summary>
    public string? Label { get; set; }

    /// <summary>The Host entry written to the app's own ssh config. Defaults to <see cref="Name"/>.</summary>
    public string? SshAlias { get; set; }

    public string? Address { get; set; }
    public int Port { get; set; } = 22;
    public string? User { get; set; }
    public string? Description { get; set; }

    /// <summary>Name of a key in the app's ssh folder. Empty: the default key, <see cref="SshConfig.DefaultKey"/>.</summary>
    public string? Key { get; set; }

    /// <summary>The folder on that host which holds the projects: starts with "/" or "~/". Relative script and log paths start here.</summary>
    public string? ProjectsRoot { get; set; }

    /// <summary>Messages when its state on the status pages changes. Null: off.</summary>
    public NotifyConfig? Notify { get; set; }

    public string Alias => string.IsNullOrEmpty(SshAlias) ? Name : SshAlias;

    private const int MaxLabelLength = 32;

    /// <summary>Null when it can be a <see cref="Label"/>, or is none.</summary>
    public static string? FindLabelProblem(string? label) =>
        string.IsNullOrEmpty(label) || (label.Length <= MaxLabelLength && label.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')) ? null
            : $"the label \"{label}\" may only hold letters, digits, '.', '_' and '-', at most {MaxLabelLength} of them";
}

/// <summary>A git repository in the projects folder. Listed once, where it belongs.</summary>
public sealed class RepoConfig
{
    /// <summary>Relative to <see cref="AppConfig.ProjectsRoot"/>, not to the project's rootPath.</summary>
    public string Folder { get; set; } = "";

    /// <summary>What git clone takes. Ssh addresses are reached with the app's own key.</summary>
    public string Url { get; set; } = "";

    /// <summary>Checked out after cloning. Empty: the default branch of the server.</summary>
    public string? Branch { get; set; }

    /// <summary>Get its submodules too.</summary>
    public bool Submodules { get; set; }
}

/// <summary>What belongs to no single project; shown under General.</summary>
public sealed class GeneralConfig
{
    /// <summary>Relative to <see cref="AppConfig.ProjectsRoot"/>. Script paths are relative to it.</summary>
    public string RootPath { get; set; } = "";

    public List<ScriptConfig> Scripts { get; set; } = [];

    /// <summary>Repositories that several projects use, or none.</summary>
    public List<RepoConfig> Repos { get; set; } = [];
}

public enum EMysqlMode
{
    /// <summary>mysqldump / mysql installed on the host, connecting to address:port.</summary>
    Direct,

    /// <summary>The tools inside a MySQL container on the host, through docker exec.</summary>
    Container,
}

public sealed class MysqlTargetConfig
{
    public string Name { get; set; } = "";
    public EMysqlMode Mode { get; set; }

    /// <summary>Host the commands run on; empty = this PC.</summary>
    public string? Host { get; set; }

    /// <summary>For mode container.</summary>
    public string? Container { get; set; }

    /// <summary>For mode direct: the MySQL address as seen from the host.</summary>
    public string Address { get; set; } = "127.0.0.1";

    /// <summary>For mode direct.</summary>
    public int Port { get; set; } = 3306;

    public string Database { get; set; } = "";
    public string User { get; set; } = "root";
    [Secret] public string? Password { get; set; }

    /// <summary>"local", "dev", "prod", …: the group it is shown in. Empty: "local" on this PC, else the name of the host.</summary>
    public string? Environment { get; set; }

    /// <summary>
    /// Short name of the MySQL server, the same for its local, dev and prod one: dumps go to mysql/&lt;server&gt;/&lt;database&gt;/.
    /// Empty: from the container ("shop-mysql-container" is "shop") or the address.
    /// </summary>
    public string? Server { get; set; }

    /// <summary>Restore is locked for this target.</summary>
    public bool Protected { get; set; }

    /// <summary>Messages when its state on the status pages changes. Null: off.</summary>
    public NotifyConfig? Notify { get; set; }

    /// <summary>Dumps on a schedule. Null: none was set up.</summary>
    public BackupConfig? Backup { get; set; }
}

/// <summary>Limits of the read-only database viewer, for the sake of the server and the browser.</summary>
public sealed class DatabaseViewerConfig
{
    /// <summary>Rows per page of a table, and what a statement gets unless more is chosen.</summary>
    public int PageSize { get; set; } = 200;

    /// <summary>No request returns more rows than this.</summary>
    public int MaxRows { get; set; } = 5000;

    /// <summary>A query is stopped on the server after this time. Counting rows and checksums, asked for by hand, may take four times as long.</summary>
    public int TimeoutSeconds { get; set; } = 20;
}

public sealed class S3Config
{
    public string Endpoint { get; set; } = "";
    public string Region { get; set; } = "us-east-1";
    public string Bucket { get; set; } = "";
    [Secret] public string? AccessKey { get; set; }
    [Secret] public string? SecretKey { get; set; }

    /// <summary>A folder in the bucket for everything the app stores there. Usually empty: each feature has its own folder below it, dumps "mysql/".</summary>
    public string Prefix { get; set; } = "";

    public bool ForcePathStyle { get; set; } = true;

    /// <summary>Messages when its state on the status pages changes. Null: off.</summary>
    public NotifyConfig? Notify { get; set; }
}

public sealed class SshConfig
{
    private string? _dir;

    /// <summary>The app's own keys, config and known_hosts. ~/.ssh is never touched. Not in the config: <see cref="Default"/>.</summary>
    public string Dir
    {
        get => _dir ?? Default;
        set => _dir = value;
    }

    /// <summary><see cref="AppPaths.DefaultSshDir"/>, once a config has been read.</summary>
    [JsonIgnore]
    public string Default { get; set; } = AppPaths.UsualSshDir;

    /// <summary>Name of the key for hosts that do not choose one. Empty: "id_dcx_ops" when it exists, else the only key there is.</summary>
    public string? DefaultKey { get; set; }
}
