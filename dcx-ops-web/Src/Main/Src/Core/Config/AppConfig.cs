namespace Main.Core.Config;

/// <summary>
/// The whole of config/local.config.json. Every field is documented in config/example.config.json; a new field goes to
/// both, and to dcx-ops-client/src/api/types.ts. Values marked [Secret] never leave the backend unmasked.
/// </summary>
public sealed class AppConfig
{
    /// <summary>
    /// The folder on this PC that holds the projects: absolute, or starting with "~". Every relative path of the config starts
    /// here, see <see cref="ConfigPaths"/>. Default: the home folder.
    /// </summary>
    public string ProjectsRoot { get; set; } = "";

    public List<HostConfig> Hosts { get; set; } = [];
    public List<ProjectConfig> Projects { get; set; } = [];
    public GeneralConfig General { get; set; } = new();
    public List<MysqlTargetConfig> MysqlTargets { get; set; } = [];
    public DatabaseViewerConfig DatabaseViewer { get; set; } = new();
    public S3Config? S3 { get; set; }
    public SshConfig Ssh { get; set; } = new();

    /// <summary>Tool name to absolute path, for tools the resolver does not find by itself.</summary>
    public Dictionary<string, string> Tools { get; set; } = [];

    public HostConfig? FindHost(string? name) => Hosts.FirstOrDefault(host => host.Name == name);
    public ProjectConfig? FindProject(string? id) => Projects.FirstOrDefault(project => project.Id == id);
    public MysqlTargetConfig? FindMysqlTarget(string? name) => MysqlTargets.FirstOrDefault(target => target.Name == name);

    /// <summary>Every repository with the project it belongs to; null for the ones of <see cref="General"/>.</summary>
    public IEnumerable<(ProjectConfig? Project, RepoConfig Repo)> AllRepos() =>
        General.Repos.Select(repo => ((ProjectConfig?)null, repo)).Concat(Projects.SelectMany(project => project.Repos.Select(repo => ((ProjectConfig?)project, repo))));

    /// <summary>True for an empty host reference and for a host of kind "local".</summary>
    public bool IsLocalHost(string? name) => string.IsNullOrEmpty(name) || FindHost(name)?.Kind == EHostKind.Local;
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

    public string Alias => string.IsNullOrEmpty(SshAlias) ? Name : SshAlias;
}

public sealed class ProjectConfig
{
    /// <summary>Used in URLs and job history: lowercase letters, digits and dashes.</summary>
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>Relative to <see cref="AppConfig.ProjectsRoot"/>. Script and log paths of the project on this PC are relative to it.</summary>
    public string RootPath { get; set; } = "";

    public List<ServiceConfig> Services { get; set; } = [];
    public List<ScriptConfig> Scripts { get; set; } = [];

    /// <summary>Names of the <see cref="AppConfig.MysqlTargets"/> that belong to this project.</summary>
    public List<string> Databases { get; set; } = [];

    /// <summary>Where the project is deployed, for the status pages. Its names are also groups of the logs.</summary>
    public List<EnvironmentConfig> Environments { get; set; } = [];

    /// <summary>The git repositories of this project; "Set up" clones the ones that are not on this PC.</summary>
    public List<RepoConfig> Repos { get; set; } = [];

    /// <summary>Folders of repositories listed elsewhere (under general or another project) that this project needs too.</summary>
    public List<string> SharedRepos { get; set; } = [];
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

public sealed class EnvironmentConfig
{
    /// <summary>"prod", "dev", …; unique within the project.</summary>
    public string Name { get; set; } = "";

    /// <summary>False: nothing is running there yet. Its endpoints are listed but not checked.</summary>
    public bool Deployed { get; set; } = true;

    public List<EndpointConfig> Endpoints { get; set; } = [];
}

public enum EEndpointKind
{
    /// <summary>GET <see cref="EndpointConfig.Url"/>, with a look at the certificate.</summary>
    Http,

    /// <summary>Connect to <see cref="EndpointConfig.Address"/> and close. Not for MySQL, which blocks a client that does this often.</summary>
    Tcp,
}

public sealed class EndpointConfig
{
    /// <summary>Label, unique within the environment.</summary>
    public string Name { get; set; } = "";

    public EEndpointKind Kind { get; set; }

    /// <summary>For kind http. Redirects are not followed.</summary>
    public string? Url { get; set; }

    /// <summary>For kind tcp: "host:port".</summary>
    public string? Address { get; set; }

    /// <summary>For kind http. Default: any 2xx.</summary>
    public int? ExpectedStatus { get; set; }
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

public sealed class ServiceConfig
{
    public string Name { get; set; } = "";

    /// <summary>Docker container name when the service runs in Docker.</summary>
    public string? Container { get; set; }

    /// <summary>Host ports the service listens on.</summary>
    public List<int> Ports { get; set; } = [];

    public List<LogSourceConfig> LogSources { get; set; } = [];
}

public enum ELogSourceType
{
    Docker,
    File,
}

public sealed class LogSourceConfig
{
    /// <summary>Label, unique within the service, e.g. "docker", "manual", "prod".</summary>
    public string Name { get; set; } = "";

    public ELogSourceType Type { get; set; }

    /// <summary>Host name; empty = this PC. The logs are grouped by it.</summary>
    public string? Host { get; set; }

    /// <summary>For type docker.</summary>
    public string? Container { get; set; }

    /// <summary>For type file. Relative to the project root, or to the projectsRoot of the host. May hold globs, and %DATE% which becomes today's yyyyMMdd.</summary>
    public string? Path { get; set; }
}

/// <summary>Scripts the app treats specially; everything else is <see cref="Tool"/>.</summary>
public enum EScriptRole
{
    Tool,
    RunDocker,
    RunManual,
    Stop,
    Logs,
    Sync,
}

public enum EScriptRunner
{
    /// <summary>A normal job: ends with the app.</summary>
    Process,

    /// <summary>A detached "screen" session on the host: survives the app and the connection.</summary>
    Screen,
}

public sealed class ScriptConfig
{
    /// <summary>Unique within the project.</summary>
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public EScriptRole Role { get; set; } = EScriptRole.Tool;

    /// <summary>Heading in the script list, e.g. "Release". Empty: chosen from role and host.</summary>
    public string? Group { get; set; }

    /// <summary>Script file, relative to the project root; for a remote host relative to the host's projectsRoot.</summary>
    public string Path { get; set; } = "";

    /// <summary>Used instead of <see cref="Path"/> when the app runs on Windows (e.g. a .cmd twin). Local scripts only.</summary>
    public string? WindowsPath { get; set; }

    /// <summary>Relative like <see cref="Path"/>. Default: the folder the script is in.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Host name; empty = this PC.</summary>
    public string? Host { get; set; }

    public EScriptRunner Runner { get; set; } = EScriptRunner.Process;

    /// <summary>Ask before running.</summary>
    public bool Confirm { get; set; }

    public List<ScriptArgConfig> Args { get; set; } = [];

    [Secret] public Dictionary<string, string> Env { get; set; } = [];
}

public enum EScriptArgType
{
    /// <summary>Free text.</summary>
    Text,

    /// <summary>One of <see cref="ScriptArgConfig.Choices"/>.</summary>
    Choice,

    /// <summary>On/off; default "true" or "false".</summary>
    Flag,

    /// <summary>Free text split into several arguments like a shell does ("a 'b c'" is two); format applies to each.</summary>
    Extra,

    /// <summary>Always passes <see cref="ScriptArgConfig.Format"/> as it is; no field in the form.</summary>
    Fixed,
}

/// <summary>
/// One field of the run form. Arguments are passed in the order they are listed. In format, default and choices
/// "{projectsRoot}" stands for the projects root of the machine the script runs on.
/// </summary>
public sealed class ScriptArgConfig
{
    public string Name { get; set; } = "";
    public string? Label { get; set; }
    public string? Help { get; set; }
    public EScriptArgType Type { get; set; } = EScriptArgType.Text;

    /// <summary>
    /// What is passed: for text/choice "{value}" is replaced ("--only={value}") and an empty value passes nothing;
    /// for a flag it is the literal argument passed when on ("--dry-run"). Exactly one argument, except for type extra.
    /// </summary>
    public string Format { get; set; } = "{value}";

    public bool Required { get; set; }
    public string? Default { get; set; }
    public List<string> Choices { get; set; } = [];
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
}

public sealed class SshConfig
{
    /// <summary>The app's own keys, config and known_hosts. ~/.ssh is never touched.</summary>
    public string Dir { get; set; } = "~/.dcx-ops/ssh";

    /// <summary>Name of the key for hosts that do not choose one. Empty: "id_dcx_ops" when it exists, else the only key there is.</summary>
    public string? DefaultKey { get; set; }
}
