using System.Text.Json.Serialization;

namespace Main.Core.Config;

/// <summary>
/// The definition of one project: config/projects/&lt;id&gt;.json, or a file inside a repository of the project. Documented in
/// config/example.project.json and dcx-ops-manager/docs/project-model.md.
/// </summary>
public sealed class ProjectConfig
{
    /// <summary>Used in URLs and job history: lowercase letters, digits and dashes.</summary>
    public string Id { get; set; } = "";

    /// <summary>Empty in the file: the id.</summary>
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>Relative to <see cref="AppConfig.ProjectsRoot"/>. Script and log paths of the project on this PC are relative to it.</summary>
    public string RootPath { get; set; } = "";

    /// <summary>Where the project runs. "local" is always there, also when the file does not have it.</summary>
    public List<EnvironmentConfig> Environments { get; set; } = [];

    /// <summary>The runnable parts of the project: web, client, game server, …</summary>
    public List<ServiceConfig> Services { get; set; } = [];

    /// <summary>The ways to start services on this PC, e.g. "in Docker" and "from source".</summary>
    public List<StartModeConfig> Modes { get; set; } = [];

    /// <summary>How the whole project is stopped. Null: every service on its own.</summary>
    public ProjectStopConfig? Stop { get; set; }

    /// <summary>Choices that several scripts offer, by id: <see cref="ScriptArgConfig.List"/>. Edited in the file.</summary>
    public Dictionary<string, ChoiceListConfig> Lists { get; set; } = [];

    public List<ScriptConfig> Scripts { get; set; } = [];

    /// <summary>Messages when a line of a log matches.</summary>
    public List<LogAlertConfig> LogAlerts { get; set; } = [];

    /// <summary>Names of the <see cref="AppConfig.MysqlTargets"/> that belong to this project.</summary>
    public List<string> Databases { get; set; } = [];

    /// <summary>The git repositories of this project; "Set up" clones the ones that are not on this PC.</summary>
    public List<RepoConfig> Repos { get; set; } = [];

    /// <summary>Folders of repositories listed elsewhere (under general or another project) that this project needs too.</summary>
    public List<string> SharedRepos { get; set; } = [];

    public EnvironmentConfig? FindEnvironment(string? name) => Environments.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public ServiceConfig? FindService(string? name) => Services.FirstOrDefault(item => item.Name == name);
    public StartModeConfig? FindMode(string? id) => Modes.FirstOrDefault(item => item.Id == id);
    public ScriptConfig? FindScript(string? id) => Scripts.FirstOrDefault(item => item.Id == id);
}

// ---- environments

/// <summary>What an environment is, whatever its name. Decides its colour, and what the pages warn about.</summary>
public enum EEnvironmentKind
{
    /// <summary>This PC: only the environment "local", and it is always this.</summary>
    Local,
    Development,
    Staging,

    /// <summary>Real users: shown in red, and its databases are proposed as protected.</summary>
    Production,
    Other,
}

public sealed class EnvironmentConfig
{
    /// <summary>The name of the environment that cannot be removed or renamed.</summary>
    public const string LocalName = "local";

    /// <summary>"local", "dev", "prod", …; unique within the project, whatever the case.</summary>
    public string Name { get; set; } = "";

    public EEnvironmentKind Kind { get; set; } = EEnvironmentKind.Other;

    /// <summary>One of <see cref="Colors"/>. Empty: chosen by the kind.</summary>
    public string? Color { get; set; }

    /// <summary>
    /// Name of the host it runs on. "local", or a host of kind local, is this PC. Empty: not known, so it can only have endpoints. Always
    /// this PC for the environment "local". Two environments may share a host.
    /// </summary>
    public string? Host { get; set; }

    public string? Description { get; set; }

    /// <summary>False: nothing is running there yet. Its endpoints are listed but not checked.</summary>
    public bool Deployed { get; set; } = true;

    /// <summary>What the status pages check.</summary>
    public List<EndpointConfig> Endpoints { get; set; } = [];

    [JsonIgnore]
    public bool IsLocal => Name.Equals(LocalName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The names the page has a colour for.</summary>
    public static readonly string[] Colors = ["gray", "red", "pink", "grape", "violet", "indigo", "blue", "cyan", "teal", "green", "lime", "yellow", "orange"];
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

    /// <summary>Messages when its state on the status pages changes. Null: off.</summary>
    public NotifyConfig? Notify { get; set; }

    /// <summary>For https: messages before its certificate ends. Null: as <see cref="Notify"/>.</summary>
    public NotifyConfig? CertificateNotify { get; set; }
}

// ---- services

public sealed class ServiceConfig
{
    /// <summary>Unique within the project. A launcher calls the service by this name.</summary>
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>What it is in each environment. One without an entry does not have the service, or nothing is known.</summary>
    public List<ServiceEnvironmentConfig> Environments { get; set; } = [];

    /// <summary>How to start it, for each mode it can be started in. A mode with a script of its own needs none here.</summary>
    public List<ServiceStartConfig> Start { get; set; } = [];

    /// <summary>Null: its job is ended, and a container it runs in is stopped.</summary>
    public ServiceStopConfig? Stop { get; set; }

    /// <summary>Messages when its state on this PC changes. Null: off.</summary>
    public NotifyConfig? Notify { get; set; }

    public ServiceEnvironmentConfig? In(string environment) =>
        Environments.FirstOrDefault(item => item.Environment.Equals(environment, StringComparison.OrdinalIgnoreCase));

    /// <summary>On this PC, where it is started, stopped and looked at.</summary>
    [JsonIgnore]
    public ServiceEnvironmentConfig Local => In(EnvironmentConfig.LocalName) ?? new ServiceEnvironmentConfig { Environment = EnvironmentConfig.LocalName };
}

public sealed class ServiceEnvironmentConfig
{
    /// <summary>Name of an environment of the project.</summary>
    public string Environment { get; set; } = "";

    /// <summary>Docker container name when the service runs in Docker there.</summary>
    public string? Container { get; set; }

    /// <summary>Host ports the service listens on there.</summary>
    public List<int> Ports { get; set; } = [];

    public List<LogSourceConfig> LogSources { get; set; } = [];
}

public enum ELogSourceType
{
    Docker,
    File,
}

/// <summary>Read on the host of its environment.</summary>
public sealed class LogSourceConfig
{
    /// <summary>Label, unique within the service and environment, e.g. "docker", "manual".</summary>
    public string Name { get; set; } = "";

    public ELogSourceType Type { get; set; }

    /// <summary>For type docker. Empty: the container of the service in this environment.</summary>
    public string? Container { get; set; }

    /// <summary>
    /// For type file. Relative to the project root, or to the projectsRoot of the host. May hold * and ?, and a date:
    /// see <see cref="LogPath"/>.
    /// </summary>
    public string? Path { get; set; }

    /// <summary>Follow only the most recently written file of those that match; otherwise all of them.</summary>
    public bool NewestOnly { get; set; }
}

public enum ELogAlertSeverity
{
    Problem,
    Info,
}

/// <summary>
/// Watches logs while the app runs, and sends a message when lines match. It is in a list of the project and not in a log source, because one may
/// be about several: those that fit <see cref="Service"/>, <see cref="Environment"/> and <see cref="Source"/>.
/// </summary>
public sealed class LogAlertConfig
{
    /// <summary>Unique within the project; the headline of its messages.</summary>
    public string Name { get; set; } = "";

    /// <summary>False: its logs are not read for it.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Name of a service. Empty: all.</summary>
    public string? Service { get; set; }

    /// <summary>Name of an environment. Empty: all.</summary>
    public string? Environment { get; set; }

    /// <summary>Name of a log source; only together with the service and the environment. Empty: all.</summary>
    public string? Source { get; set; }

    /// <summary>What to look for in a line, without its colours.</summary>
    public string Pattern { get; set; } = "";

    /// <summary><see cref="Pattern"/> and <see cref="Ignore"/> are regular expressions; otherwise plain text.</summary>
    public bool Regex { get; set; }

    public bool MatchCase { get; set; }

    /// <summary>Lines with this do not count.</summary>
    public string? Ignore { get; set; }

    /// <summary>So many lines within <see cref="WithinMinutes"/> lead to a message. Counted for each log source by itself.</summary>
    public int Count { get; set; } = 1;

    public int WithinMinutes { get; set; } = 1;

    /// <summary>So long after a message further lines are only counted, and told in one message at the end.</summary>
    public int CooldownMinutes { get; set; } = 10;

    public ELogAlertSeverity Severity { get; set; }

    /// <summary>Null: off, matches are only kept in the list of matches.</summary>
    public NotifyConfig? Notify { get; set; }

    public bool Watches(string service, string environment, string source) =>
        (string.IsNullOrEmpty(Service) || Service == service)
        && (string.IsNullOrEmpty(Environment) || Environment.Equals(environment, StringComparison.OrdinalIgnoreCase))
        && (string.IsNullOrEmpty(Source) || Source == source);
}

// ---- start

public enum EServiceRuntime
{
    /// <summary>Containers: they go on when the app ends, its jobs only follow them.</summary>
    Docker,

    /// <summary>Processes in the app's jobs: they end with it.</summary>
    Process,
}

/// <summary>A way to start the project or one of its services on this PC.</summary>
public sealed class StartModeConfig
{
    /// <summary>Unique within the project, e.g. "docker".</summary>
    public string Id { get; set; } = "";

    /// <summary>On the buttons, e.g. "In Docker". Empty in the file: the id.</summary>
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>What <see cref="Start"/> starts. A service with a start of its own for this mode decides by the kind of that.</summary>
    public EServiceRuntime RunsIn { get; set; } = EServiceRuntime.Process;

    /// <summary>One script for all services. Null: each service has its own start for this mode.</summary>
    public ModeStartConfig? Start { get; set; }
}

public enum EModeStartKind
{
    /// <summary>The script writes one script per service into a folder, and the app runs each of those as a job. See <see cref="LauncherConfig"/>.</summary>
    Launcher,

    /// <summary>The script runs as it is, as one job for the whole project.</summary>
    Script,
}

public sealed class ModeStartConfig
{
    public EModeStartKind Kind { get; set; } = EModeStartKind.Script;

    /// <summary>Id of a script of this project that runs on this PC.</summary>
    public string Script { get; set; } = "";

    /// <summary>The script can also open terminal windows of its own; offers "In my terminal".</summary>
    public bool OwnTerminal { get; set; }

    /// <summary>Arguments of the script that the app decides about: not in the start form, and not passed when the app runs the services.</summary>
    public List<string> OmitArgs { get; set; } = [];

    /// <summary>For kind launcher.</summary>
    public LauncherConfig? Launcher { get; set; }
}

/// <summary>
/// The contract with a launcher: called with <see cref="RunArgs"/> it does its preparations and writes one script per service, but starts
/// none. The app copies those scripts and runs each as a job.
/// </summary>
public sealed class LauncherConfig
{
    public const string NumberToken = "{number}";
    public const string ServiceToken = "{service}";

    /// <summary>Passed in addition when the app runs it: write the scripts, open nothing.</summary>
    public List<string> RunArgs { get; set; } = [];

    /// <summary>Passed instead, when one service is added to others that run: without checks for free ports. Empty: <see cref="RunArgs"/>.</summary>
    public List<string> AddArgs { get; set; } = [];

    /// <summary>Where it writes the scripts, relative to its own folder.</summary>
    public string OutputFolder { get; set; } = "";

    /// <summary>Their names without extension, which is that of the launcher: {service}, and {number} for the order, e.g. "docker-{number}-{service}".</summary>
    public string Files { get; set; } = ServiceToken;

    /// <summary>
    /// The first line equal to this, and everything after it, is left out of a job: what only a terminal window needs. Empty: the whole
    /// script is used. A script without the line is refused.
    /// </summary>
    public string? EndLine { get; set; }

    /// <summary>The same for .cmd and .bat.</summary>
    public string? WindowsEndLine { get; set; }

    /// <summary>Lines that begin with one of these are left out of a job.</summary>
    public List<string> DropLines { get; set; } = [];

    /// <summary>What the scripts of this name bring up is shared with other projects: always started too, and left alone by Stop.</summary>
    public string? SharedService { get; set; }

    /// <summary>File names. When none of them is next to the script it is no launcher, and runs as with kind "script". Empty: always a launcher.</summary>
    public List<string> MarkerFiles { get; set; } = [];
}

public enum EServiceStartKind
{
    /// <summary>docker compose up -d, then its logs.</summary>
    Compose,

    /// <summary>A program that stays in the foreground, as a job.</summary>
    Command,
}

public sealed class ServiceStartConfig
{
    /// <summary>Id of a <see cref="StartModeConfig"/>.</summary>
    public string Mode { get; set; } = "";

    public EServiceStartKind Kind { get; set; } = EServiceStartKind.Command;
    public ComposeConfig? Compose { get; set; }
    public CommandConfig? Command { get; set; }

    /// <summary>Starting the whole project goes on with the next service when something listens on this port of this PC.</summary>
    public int? ReadyPort { get; set; }

    /// <summary>How long to wait for it.</summary>
    public int ReadySeconds { get; set; } = 60;
}

public sealed class ComposeConfig
{
    /// <summary>Compose files, relative to <see cref="WorkingDirectory"/>. Empty: what docker compose finds there.</summary>
    public List<string> Files { get; set; } = [];

    /// <summary>Empty: chosen by docker compose, from the folder.</summary>
    public string? ProjectName { get; set; }

    /// <summary>Name in the compose file. Empty: everything in it.</summary>
    public string? Service { get; set; }

    /// <summary>Relative to <see cref="WorkingDirectory"/>.</summary>
    public string? EnvFile { get; set; }

    public List<string> Profiles { get; set; } = [];

    /// <summary>Build the images when starting.</summary>
    public bool Build { get; set; }

    /// <summary>Relative to the project's folder, which is also the default.</summary>
    public string? WorkingDirectory { get; set; }

    [Secret] public Dictionary<string, string> Env { get; set; } = [];
}

/// <summary>Either a program with arguments, or a line for bash.</summary>
public sealed class CommandConfig
{
    /// <summary>A name on the PATH, or a path, relative to <see cref="WorkingDirectory"/> when it holds a slash.</summary>
    public string? Program { get; set; }

    /// <summary>Passed as they are, without a shell.</summary>
    public List<string> Args { get; set; } = [];

    /// <summary>Run by bash (Git Bash on Windows) instead of <see cref="Program"/>.</summary>
    public string? Shell { get; set; }

    /// <summary>Relative to the project's folder, which is also the default.</summary>
    public string? WorkingDirectory { get; set; }

    [Secret] public Dictionary<string, string> Env { get; set; } = [];
}

// ---- stop

public enum EServiceStopKind
{
    /// <summary>End the app's job; stop the container when it runs in one.</summary>
    Job,
    ComposeStop,
    ComposeDown,
    Command,
}

public sealed class ServiceStopConfig
{
    public EServiceStopKind Kind { get; set; } = EServiceStopKind.Job;

    /// <summary>For the compose kinds. Null: the one it is started with.</summary>
    public ComposeConfig? Compose { get; set; }

    public CommandConfig? Command { get; set; }

    /// <summary>Afterwards, end what still listens on its ports on this PC. Never Docker's own processes.</summary>
    public bool FreePorts { get; set; }
}

public enum EProjectStopKind
{
    /// <summary>Every service on its own; containers that other projects use too are left alone.</summary>
    Services,
    Script,
    Command,
}

/// <summary>The app's jobs always end first.</summary>
public sealed class ProjectStopConfig
{
    public EProjectStopKind Kind { get; set; } = EProjectStopKind.Services;

    /// <summary>Id of a script of this project that runs on this PC; its arguments are asked for.</summary>
    public string? Script { get; set; }

    public CommandConfig? Command { get; set; }

    /// <summary>Afterwards, end what still listens on the ports of the services on this PC. Not on those of shared containers.</summary>
    public bool FreePorts { get; set; }

    /// <summary>Shown when Stop is asked for: what stays running, for example.</summary>
    public string? Note { get; set; }
}

// ---- scripts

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

    /// <summary>Empty in the file: the id.</summary>
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>Heading in the script list, e.g. "Release". Empty: "Builds" for a screen session, else "Tools".</summary>
    public string? Group { get; set; }

    /// <summary>Name of the service it is about, if there is one. For information.</summary>
    public string? Service { get; set; }

    /// <summary>Script file, relative to the project root; on another host relative to the host's projectsRoot.</summary>
    public string Path { get; set; } = "";

    /// <summary>Used instead of <see cref="Path"/> when the app runs on Windows (e.g. a .cmd twin). Only for this PC.</summary>
    public string? WindowsPath { get; set; }

    /// <summary>Relative like <see cref="Path"/>. Default: the folder the script is in.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Host name; empty = this PC. Not together with <see cref="Environment"/>.</summary>
    public string? Host { get; set; }

    /// <summary>Name of an environment of the project: runs on its host.</summary>
    public string? Environment { get; set; }

    public EScriptRunner Runner { get; set; } = EScriptRunner.Process;

    /// <summary>Ask before running.</summary>
    public bool Confirm { get; set; }

    /// <summary>For a run in a screen session: whether "Notify me when it ends" is on at first. It can be changed for each run.</summary>
    public ENotifyEnd NotifyEnd { get; set; }

    public List<ScriptArgConfig> Args { get; set; } = [];

    [Secret] public Dictionary<string, string> Env { get; set; } = [];
}

public enum EScriptArgType
{
    /// <summary>Free text.</summary>
    Text,

    /// <summary>One of <see cref="ScriptArgConfig.Choices"/>, or of the list of the project that <see cref="ScriptArgConfig.List"/> names.</summary>
    Choice,

    /// <summary>On/off; default "true" or "false".</summary>
    Flag,

    /// <summary>Free text split into several arguments like a shell does ("a 'b c'" is two); format applies to each.</summary>
    Extra,

    /// <summary>Always passes <see cref="ScriptArgConfig.Format"/> as it is; no field in the form.</summary>
    Fixed,

    /// <summary>A number, "." for decimals, between <see cref="ScriptArgConfig.Min"/> and <see cref="ScriptArgConfig.Max"/>. Passed as typed.</summary>
    Number,

    /// <summary>
    /// A masked field. What is entered reaches the script as the environment variable <see cref="ScriptArgConfig.Variable"/>, is never on a
    /// command line and never stored. Empty: the variable is not set.
    /// </summary>
    Secret,

    /// <summary>The name of one of <see cref="AppConfig.Hosts"/>, see <see cref="ScriptArgConfig.HostsOf"/>.</summary>
    Host,

    /// <summary>
    /// <see cref="HostConfig.Label"/> of the machine chosen in the argument that <see cref="ScriptArgConfig.Host"/> names; no field in the form.
    /// Left out when that machine has no label, or none is chosen.
    /// </summary>
    HostLabel,
}

/// <summary>A dropdown that is defined once for all scripts of a project, e.g. dev and prod.</summary>
public sealed class ChoiceListConfig
{
    /// <summary>What an argument without a label of its own is called.</summary>
    public string? Label { get; set; }

    public List<string> Choices { get; set; } = [];

    /// <summary>As <see cref="ScriptArgConfig.ChoiceLabels"/>.</summary>
    public Dictionary<string, string> ChoiceLabels { get; set; } = [];
}

/// <summary>Whether a message is sent when a run ends.</summary>
public enum ENotifyEnd
{
    Off,
    On,

    /// <summary>Only when it did not go well.</summary>
    OnFailure,
}

/// <summary>
/// One field of the run form. Arguments are passed in the order they are listed. In format, default and choices
/// "{projectsRoot}" stands for the projects root of the machine the script runs on.
/// </summary>
public sealed class ScriptArgConfig
{
    public const string ValueToken = "{value}";

    public string Name { get; set; } = "";
    public string? Label { get; set; }
    public string? Help { get; set; }
    public EScriptArgType Type { get; set; } = EScriptArgType.Text;

    /// <summary>
    /// What is passed: for text, number, choice, host and hostLabel "{value}" is replaced ("--only={value}") and an empty value passes nothing;
    /// for a flag it is the literal argument passed when on ("--dry-run"). One argument, unless it holds a space: "--only {value}" is two.
    /// See <see cref="ArgumentFormat"/>.
    /// </summary>
    public string Format { get; set; } = ValueToken;

    public bool Required { get; set; }

    /// <summary>What the form begins with. A script that is harmless unless told otherwise has a flag "dry run" with default "true".</summary>
    public string? Default { get; set; }

    public List<string> Choices { get; set; } = [];

    /// <summary>What the form shows for a choice, when that is not what is passed: "--docker" to "In Docker".</summary>
    public Dictionary<string, string> ChoiceLabels { get; set; } = [];

    /// <summary>For type choice, instead of <see cref="Choices"/>: the id of one of <see cref="ProjectConfig.Lists"/>. Read them with <see cref="ChoicesOf"/>.</summary>
    public string? List { get; set; }

    /// <summary>Takes several values: for text, number and choice. In <see cref="Default"/>, and in what a form sends, each is on a line of its own.</summary>
    public bool Multiple { get; set; }

    /// <summary>For <see cref="Multiple"/>. "," passes one argument, "--only=a,b"; empty: the argument again for each value, "--only=a --only=b".</summary>
    public string? Separator { get; set; }

    /// <summary>For type number.</summary>
    public decimal? Min { get; set; }

    public decimal? Max { get; set; }

    /// <summary>For type secret: the name of the environment variable.</summary>
    public string? Variable { get; set; }

    /// <summary>For type secret: a text with line breaks, like a private key. The form has a text area and takes a file.</summary>
    public bool Multiline { get; set; }

    /// <summary>For type host: only hosts of these kinds. Empty: local and remote. Never git, where nothing can run.</summary>
    public List<EHostKind> Kinds { get; set; } = [];

    /// <summary>For type hostLabel: the name of the argument of the type host, of the same script, whose machine is meant. Not the name of a host.</summary>
    public string? Host { get; set; }

    /// <summary>For type choice: what can be chosen; nothing when the list is not there.</summary>
    /// <param name="lists">Those of the project.</param>
    public IReadOnlyList<string> ChoicesOf(IReadOnlyDictionary<string, ChoiceListConfig> lists) =>
        string.IsNullOrEmpty(List) ? Choices : lists.GetValueOrDefault(List)?.Choices ?? [];

    /// <summary>What the form calls it, also in messages.</summary>
    public string LabelOf(IReadOnlyDictionary<string, ChoiceListConfig> lists) =>
        Label ?? (string.IsNullOrEmpty(List) ? null : lists.GetValueOrDefault(List)?.Label) ?? Name;

    /// <summary>For type host: what can be chosen, in the order of the config.</summary>
    public IEnumerable<HostConfig> HostsOf(IEnumerable<HostConfig> hosts) =>
        hosts.Where(host => host.Kind != EHostKind.Git && (Kinds.Count == 0 || Kinds.Contains(host.Kind)));

    /// <summary>The values in a text: all of it, or its lines with <see cref="Multiple"/>.</summary>
    public IReadOnlyList<string> SplitValues(string text) =>
        Multiple ? text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [text];
}
