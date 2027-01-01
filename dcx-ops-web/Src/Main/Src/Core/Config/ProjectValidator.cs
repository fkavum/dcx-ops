using System.Globalization;
using System.Text.RegularExpressions;

namespace Main.Core.Config;

/// <summary>Checks the definition of one project against itself and the config of this PC. Every message is for the field it names.</summary>
public sealed partial class ProjectValidator
{
    private const string Env = "[A-Za-z_][A-Za-z0-9_]*";

    private readonly AppConfig _config;
    private readonly ProjectConfig? _project;
    private readonly List<ConfigIssue> _issues = [];

    private ProjectValidator(AppConfig config, ProjectConfig? project) => (_config, _project) = (config, project);

    /// <summary>Lowercase letters, digits and dashes.</summary>
    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]*\z")]
    public static partial Regex ProjectIdPattern();

    /// <summary>For ids and names that become part of a URL, a file name or a job.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*\z")]
    public static partial Regex IdPattern();

    /// <summary>Labels: anything on one line, without the slashes that would take a URL apart.</summary>
    [GeneratedRegex(@"^[^\p{C}/\\]+\z")]
    public static partial Regex LabelPattern();

    [GeneratedRegex($@"^{Env}\z")]
    private static partial Regex EnvNamePattern();

    /// <summary>Set by a shell or this app itself, or decides how programs are found and started.</summary>
    [GeneratedRegex(@"^(DCX_OPS_.*|BASH.*|SHELLOPTS|UID|EUID|PPID|PATH|HOME|SHELL|PWD|OLDPWD|IFS|ENV|TERM|LD_.*|DYLD_.*)\z")]
    private static partial Regex ReservedVariablePattern();

    /// <summary>A field, for the form and for people.</summary>
    private readonly record struct At(string Path, string Where)
    {
        public At Field(string name) => new(Path.Length == 0 ? name : $"{Path}.{name}", Where);
        public At Item(string list, int index, string label) => new($"{(Path.Length == 0 ? "" : Path + ".")}{list}[{index}]", $"{(Where.Length == 0 ? "" : Where + "/")}{label}");
        public At Index(string list, int index) => new($"{(Path.Length == 0 ? "" : Path + ".")}{list}[{index}]", Where);
    }

    /// <summary>What makes the definition unusable: everything is looked up by these names. Null when there is nothing.</summary>
    public static string? FindFatal(ProjectConfig project)
    {
        try
        {
            RequireUnique("environments", project.Environments.Select(item => item.Name), StringComparer.OrdinalIgnoreCase);
            RequireUnique("services", project.Services.Select(item => item.Name));
            RequireUnique("modes", project.Modes.Select(item => item.Id));
            foreach (EnvironmentConfig environment in project.Environments)
            {
                RequireUnique($"environments/{environment.Name}/endpoints", environment.Endpoints.Select(item => item.Name));
            }

            foreach (ServiceConfig service in project.Services)
            {
                RequireUnique($"services/{service.Name}/environments", service.Environments.Select(item => item.Environment), StringComparer.OrdinalIgnoreCase);
                RequireUnique($"services/{service.Name}/start", service.Start.Select(item => item.Mode));
                foreach (ServiceEnvironmentConfig environment in service.Environments)
                {
                    RequireUnique($"services/{service.Name}/{environment.Environment}/logSources", environment.LogSources.Select(item => item.Name));
                }
            }

            RequireUnique("logAlerts", project.LogAlerts.Select(item => item.Name));
            RequireUniqueScripts(project.Scripts);
            return null;
        }
        catch (ConfigException e)
        {
            return e.Message;
        }
    }

    public static void RequireUniqueScripts(IEnumerable<ScriptConfig> scripts, string where = "")
    {
        scripts = scripts.ToList();
        RequireUnique($"{where}scripts", scripts.Select(script => script.Id));
        foreach (ScriptConfig script in scripts)
        {
            RequireUnique($"{where}scripts/{script.Id}/args", script.Args.Select(arg => arg.Name));
        }
    }

    public static void RequireUnique(string where, IEnumerable<string> names, StringComparer? comparer = null)
    {
        HashSet<string> seen = new(comparer ?? StringComparer.Ordinal);
        foreach (string name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ConfigException($"{where}: an entry has no name/id");
            }

            if (!seen.Add(name))
            {
                throw new ConfigException($"{where}: \"{name}\" is used twice");
            }
        }
    }

    public static IReadOnlyList<ConfigIssue> Validate(AppConfig config, ProjectConfig project)
    {
        var validator = new ProjectValidator(config, project);
        validator.CheckProject(project);
        return validator._issues;
    }

    /// <summary>The scripts and repositories that belong to no project; paths start at "general".</summary>
    public static IReadOnlyList<ConfigIssue> ValidateGeneral(AppConfig config)
    {
        var validator = new ProjectValidator(config, null);
        var root = new At("", "");
        validator.CheckScripts(root, config.General.Scripts);
        validator.CheckRepos(root, config.General.Repos, []);
        return validator._issues;
    }

    private void CheckProject(ProjectConfig project)
    {
        var root = new At("", "");
        if (!ProjectIdPattern().IsMatch(project.Id))
        {
            Error(root.Field("id"), "an id may only hold lowercase letters, digits and dashes");
        }

        CheckEnvironments(root, project);
        for (int i = 0; i < project.Services.Count; i++)
        {
            CheckService(root.Item("services", i, $"services/{project.Services[i].Name}"), project, project.Services[i]);
            CheckNotify(root.Item("services", i, $"services/{project.Services[i].Name}"), project.Services[i].Notify);
        }

        for (int i = 0; i < project.Modes.Count; i++)
        {
            CheckMode(root.Item("modes", i, $"modes/{project.Modes[i].Id}"), project, project.Modes[i]);
        }

        if (project.Stop is { } stop)
        {
            At at = new("stop", "stop");
            if (stop.Kind == EProjectStopKind.Script)
            {
                CheckLocalScript(at.Field("script"), project, stop.Script);
            }
            else if (stop.Kind == EProjectStopKind.Command)
            {
                CheckCommand(at, stop.Command);
            }
        }

        for (int i = 0; i < project.LogAlerts.Count; i++)
        {
            CheckLogAlert(root.Item("logAlerts", i, $"logAlerts/{project.LogAlerts[i].Name}"), project, project.LogAlerts[i]);
        }

        foreach ((string id, ChoiceListConfig list) in project.Lists)
        {
            At at = new($"lists.{id}", $"lists/{id}");
            if (!ProjectIdPattern().IsMatch(id))
            {
                Error(at, "the id of a list may only hold lowercase letters, digits and dashes");
            }

            CheckChoices(at, list.Choices, list.ChoiceLabels);
        }

        CheckScripts(root, project.Scripts);
        for (int i = 0; i < project.Databases.Count; i++)
        {
            string name = project.Databases[i];
            At at = root.Index("databases", i) with { Where = "" };
            if (_config.FindMysqlTarget(name) is not { } target)
            {
                Reference(at, $"database \"{name}\" is not in mysqlTargets");
            }
            else if (!string.IsNullOrWhiteSpace(target.Environment) && project.FindEnvironment(target.Environment.Trim()) == null)
            {
                Warning(at, $"database \"{name}\" is in the environment \"{target.Environment}\", which this project does not have");
            }
        }

        CheckRepos(root, project.Repos, project.SharedRepos);
    }

    // ---- environments

    private void CheckEnvironments(At root, ProjectConfig project)
    {
        for (int i = 0; i < project.Environments.Count; i++)
        {
            EnvironmentConfig environment = project.Environments[i];
            At at = root.Item("environments", i, $"environments/{environment.Name}");
            CheckLabel(at.Field("name"), environment.Name);
            if (environment.IsLocal)
            {
                if (environment.Kind != EEnvironmentKind.Local)
                {
                    Error(at.Field("kind"), "\"local\" is this PC, so its kind is always local");
                }

                if (!_config.IsLocalHost(environment.Host))
                {
                    Error(at.Field("host"), "\"local\" always runs on this PC. Add another environment for the host");
                }
            }
            else
            {
                if (environment.Kind == EEnvironmentKind.Local)
                {
                    Error(at.Field("kind"), "only the environment \"local\" can have the kind local");
                }

                CheckHost(at.Field("host"), environment.Host);
            }

            if (!string.IsNullOrEmpty(environment.Color) && !EnvironmentConfig.Colors.Contains(environment.Color))
            {
                Error(at.Field("color"), $"\"{environment.Color}\" is not one of {string.Join(", ", EnvironmentConfig.Colors)}");
            }

            for (int j = 0; j < environment.Endpoints.Count; j++)
            {
                CheckEndpoint(at.Item("endpoints", j, environment.Endpoints[j].Name), environment.Endpoints[j]);
            }
        }
    }

    private void CheckNotify(At at, NotifyConfig? notify)
    {
        foreach (string name in ConfigValidator.FindUnknownChannels(_config, notify))
        {
            Warning(at.Field("notify"), $"there is no notification channel \"{name}\" on this PC");
        }
    }

    private void CheckEndpoint(At at, EndpointConfig endpoint)
    {
        CheckLabel(at.Field("name"), endpoint.Name);
        CheckNotify(at, endpoint.Notify);
        CheckNotify(at, endpoint.CertificateNotify);
        if (endpoint.Kind == EEndpointKind.Http)
        {
            if (string.IsNullOrWhiteSpace(endpoint.Url))
            {
                Error(at.Field("url"), "url is not set");
            }
            else if (!endpoint.Url.Contains(ConfigValidator.Placeholder) && !(Uri.TryCreate(endpoint.Url, UriKind.Absolute, out Uri? url) && url.Scheme is "http" or "https"))
            {
                Error(at.Field("url"), $"\"{endpoint.Url}\" is not an http or https address");
            }

            if (endpoint.ExpectedStatus is < 100 or > 599)
            {
                Error(at.Field("expectedStatus"), "an HTTP status is between 100 and 599");
            }
        }
        else if (string.IsNullOrWhiteSpace(endpoint.Address))
        {
            Error(at.Field("address"), "address is not set");
        }
        else if (!endpoint.Address.Contains(ConfigValidator.Placeholder))
        {
            int colon = endpoint.Address.LastIndexOf(':');
            if (colon <= 0 || !int.TryParse(endpoint.Address[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
            {
                Error(at.Field("address"), $"\"{endpoint.Address}\" is not \"host:port\"");
            }
        }
    }

    // ---- services

    private void CheckService(At at, ProjectConfig project, ServiceConfig service)
    {
        CheckId(at.Field("name"), service.Name);
        for (int i = 0; i < service.Environments.Count; i++)
        {
            ServiceEnvironmentConfig item = service.Environments[i];
            At itemAt = at.Item("environments", i, item.Environment);
            EnvironmentConfig? environment = project.FindEnvironment(item.Environment);
            if (environment == null)
            {
                Reference(itemAt.Field("environment"), $"there is no environment \"{item.Environment}\" in this project");
            }

            for (int j = 0; j < item.Ports.Count; j++)
            {
                CheckPort(itemAt.Index("ports", j), item.Ports[j]);
            }

            if (item.LogSources.Count > 0 && environment is { IsLocal: false } && string.IsNullOrEmpty(environment.Host))
            {
                Reference(itemAt.Field("logSources"), $"the environment \"{environment.Name}\" has no host to read logs from");
            }

            for (int j = 0; j < item.LogSources.Count; j++)
            {
                CheckLogSource(itemAt.Item("logSources", j, item.LogSources[j].Name), environment, item, item.LogSources[j]);
            }
        }

        for (int i = 0; i < service.Start.Count; i++)
        {
            ServiceStartConfig start = service.Start[i];
            At startAt = at.Item("start", i, $"start/{start.Mode}");
            if (project.FindMode(start.Mode) == null)
            {
                Reference(startAt.Field("mode"), $"there is no mode \"{start.Mode}\" in this project");
            }

            if (start.Kind == EServiceStartKind.Compose)
            {
                CheckCompose(startAt, start.Compose);
            }
            else
            {
                CheckCommand(startAt, start.Command);
            }

            if (start.ReadyPort is { } port)
            {
                CheckPort(startAt.Field("readyPort"), port);
            }

            if (start.ReadySeconds is < 1 or > 3600)
            {
                Error(startAt.Field("readySeconds"), "between 1 and 3600 seconds");
            }
        }

        if (service.Stop is { } stop)
        {
            At stopAt = new(at.Field("stop").Path, at.Where + "/stop");
            switch (stop.Kind)
            {
                case EServiceStopKind.Command:
                    CheckCommand(stopAt, stop.Command);
                    break;
                case EServiceStopKind.ComposeStop or EServiceStopKind.ComposeDown when stop.Compose != null || service.Start.All(start => start.Compose == null):
                    CheckCompose(stopAt, stop.Compose);
                    break;
            }
        }
    }

    private void CheckLogSource(At at, EnvironmentConfig? environment, ServiceEnvironmentConfig owner, LogSourceConfig source)
    {
        CheckLabel(at.Field("name"), source.Name);
        if (source.Type == ELogSourceType.Docker)
        {
            if (string.IsNullOrWhiteSpace(source.Container) && string.IsNullOrWhiteSpace(owner.Container))
            {
                Error(at.Field("container"), "container is not set");
            }
        }
        else if (string.IsNullOrWhiteSpace(source.Path))
        {
            Error(at.Field("path"), "path is not set");
        }
        else if (LogPath.FindProblem(source.Path) is { } problem)
        {
            Error(at.Field("path"), problem);
        }
        else if (environment is { IsLocal: false })
        {
            CheckRemotePath(at.Field("path"), environment.Host, source.Path);
        }
    }

    private void CheckLogAlert(At at, ProjectConfig project, LogAlertConfig rule)
    {
        CheckLabel(at.Field("name"), rule.Name);
        CheckNotify(at, rule.Notify);
        ServiceConfig? service = project.FindService(rule.Service);
        if (!string.IsNullOrEmpty(rule.Service) && service == null)
        {
            Reference(at.Field("service"), $"there is no service \"{rule.Service}\" in this project");
        }

        if (!string.IsNullOrEmpty(rule.Environment) && project.FindEnvironment(rule.Environment) == null)
        {
            Reference(at.Field("environment"), $"there is no environment \"{rule.Environment}\" in this project");
        }

        if (!string.IsNullOrEmpty(rule.Source))
        {
            if (string.IsNullOrEmpty(rule.Service) || string.IsNullOrEmpty(rule.Environment))
            {
                Error(at.Field("source"), "a single log source needs its service and environment too");
            }
            else if (service?.In(rule.Environment)?.LogSources.All(source => source.Name != rule.Source) ?? service != null)
            {
                Reference(at.Field("source"), $"{rule.Service} has no log source \"{rule.Source}\" in {rule.Environment}");
            }
        }

        if (string.IsNullOrEmpty(rule.Pattern))
        {
            Error(at.Field("pattern"), "pattern is not set");
        }
        else if (LogPattern.FindProblem(rule.Pattern, rule.Regex, rule.MatchCase) is { } problem)
        {
            Error(at.Field("pattern"), problem);
        }

        if (!string.IsNullOrEmpty(rule.Ignore) && LogPattern.FindProblem(rule.Ignore, rule.Regex, rule.MatchCase) is { } ignoreProblem)
        {
            Error(at.Field("ignore"), ignoreProblem);
        }

        CheckRange("count", rule.Count, 10_000);
        CheckRange("withinMinutes", rule.WithinMinutes, 24 * 60);
        CheckRange("cooldownMinutes", rule.CooldownMinutes, 7 * 24 * 60);

        void CheckRange(string field, int value, int max)
        {
            if (value < 1 || value > max)
            {
                Error(at.Field(field), $"between 1 and {max}");
            }
        }
    }

    // ---- start and stop

    private void CheckMode(At at, ProjectConfig project, StartModeConfig mode)
    {
        CheckId(at.Field("id"), mode.Id);
        if (mode.Start is not { } start)
        {
            return;
        }

        At startAt = at.Field("start");
        CheckLocalScript(startAt.Field("script"), project, start.Script);
        if (project.FindScript(start.Script) is { } script)
        {
            for (int i = 0; i < start.OmitArgs.Count; i++)
            {
                if (script.Args.All(arg => arg.Name != start.OmitArgs[i]))
                {
                    Reference(startAt.Index("omitArgs", i), $"the script \"{script.Id}\" has no argument \"{start.OmitArgs[i]}\"");
                }
            }
        }

        if (start.Kind != EModeStartKind.Launcher)
        {
            return;
        }

        At launcherAt = startAt.Field("launcher");
        if (start.Launcher is not { } launcher)
        {
            Error(launcherAt, "say where the launcher writes its scripts");
            return;
        }

        if (!launcher.Files.Contains(LauncherConfig.ServiceToken))
        {
            Error(launcherAt.Field("files"), $"the file name must hold {LauncherConfig.ServiceToken}, e.g. \"docker-{{number}}-{{service}}\"");
        }

        if (string.IsNullOrWhiteSpace(launcher.OutputFolder))
        {
            Error(launcherAt.Field("outputFolder"), "outputFolder is not set");
        }
    }

    private void CheckLocalScript(At at, ProjectConfig project, string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            Error(at, "choose a script");
        }
        else if (project.FindScript(id) is not { } script)
        {
            Reference(at, $"there is no script \"{id}\" in this project");
        }
        else if (!RunsHere(script))
        {
            Error(at, $"the script \"{id}\" runs on another host; starting and stopping is for this PC");
        }
    }

    private bool RunsHere(ScriptConfig script) => string.IsNullOrEmpty(script.Environment)
        ? _config.IsLocalHost(script.Host)
        : _project?.FindEnvironment(script.Environment) is not { } environment || environment.IsLocal || (!string.IsNullOrEmpty(environment.Host) && _config.IsLocalHost(environment.Host));

    private void CheckCommand(At owner, CommandConfig? command)
    {
        At at = owner.Field("command");
        if (command == null || (string.IsNullOrWhiteSpace(command.Program) && string.IsNullOrWhiteSpace(command.Shell)))
        {
            Error(at.Field("program"), "enter a program, or a line for the shell");
            return;
        }

        if (!string.IsNullOrWhiteSpace(command.Program) && !string.IsNullOrWhiteSpace(command.Shell))
        {
            Error(at.Field("shell"), "either a program or a line for the shell, not both");
        }

        CheckEnv(at, command.Env);
    }

    private void CheckCompose(At owner, ComposeConfig? compose)
    {
        At at = owner.Field("compose");
        if (compose == null)
        {
            Error(at, "say which compose files");
            return;
        }

        for (int i = 0; i < compose.Files.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(compose.Files[i]))
            {
                Error(at.Index("files", i), "enter a file");
            }
        }

        if (compose.Service?.StartsWith('-') == true)
        {
            Error(at.Field("service"), "a service name cannot begin with -");
        }

        CheckEnv(at, compose.Env);
    }

    // ---- scripts

    private void CheckScripts(At root, List<ScriptConfig> scripts)
    {
        for (int i = 0; i < scripts.Count; i++)
        {
            ScriptConfig script = scripts[i];
            At at = root.Item("scripts", i, $"scripts/{script.Id}");
            CheckId(at.Field("id"), script.Id);
            if (string.IsNullOrWhiteSpace(script.Path))
            {
                Error(at.Field("path"), "path is not set");
            }

            string? host = script.Host;
            At hostAt = at.Field("host");
            if (!string.IsNullOrEmpty(script.Environment))
            {
                At environmentAt = at.Field("environment");
                EnvironmentConfig? environment = _project?.FindEnvironment(script.Environment);
                host = environment?.IsLocal == true ? null : environment?.Host;
                if (!string.IsNullOrEmpty(script.Host))
                {
                    Error(environmentAt, "either a host or an environment, not both");
                }
                else if (_project == null)
                {
                    Error(environmentAt, "a script of General belongs to no project, so it has no environments. Choose a host");
                }
                else if (environment == null)
                {
                    Reference(environmentAt, $"there is no environment \"{script.Environment}\" in this project");
                }
                else if (!environment.IsLocal && string.IsNullOrEmpty(environment.Host))
                {
                    Reference(environmentAt, $"the environment \"{environment.Name}\" has no host");
                }
            }
            else
            {
                CheckHost(hostAt, script.Host);
            }

            CheckRemotePath(at.Field("path"), host, script.Path);
            CheckRemotePath(at.Field("workingDirectory"), host, script.WorkingDirectory);
            if (!string.IsNullOrEmpty(script.Service) && _project?.FindService(script.Service) == null)
            {
                Reference(at.Field("service"), $"there is no service \"{script.Service}\" in this project");
            }

            CheckEnv(at, script.Env);
            for (int j = 0; j < script.Args.Count; j++)
            {
                CheckArg(at.Item("args", j, $"args/{script.Args[j].Name}"), script, script.Args[j]);
            }
        }
    }

    private void CheckArg(At at, ScriptConfig script, ScriptArgConfig arg)
    {
        CheckLabel(at.Field("name"), arg.Name);
        if (arg.Type == EScriptArgType.Secret)
        {
            CheckSecret(at, script, arg);
            return;
        }

        if (!string.IsNullOrEmpty(arg.Variable))
        {
            Error(at.Field("variable"), "only for the type secret");
        }

        if (arg.Multiline)
        {
            Error(at.Field("multiline"), "only for the type secret");
        }

        if (!string.IsNullOrEmpty(arg.List) && arg.Type != EScriptArgType.Choice)
        {
            Error(at.Field("list"), "only for the type choice");
        }

        if (arg.Kinds.Count > 0 && arg.Type != EScriptArgType.Host)
        {
            Error(at.Field("kinds"), "only for the type host");
        }
        else if (arg.Kinds.Contains(EHostKind.Git))
        {
            Error(at.Field("kinds"), "local or remote; nothing can run on a git server");
        }

        if (arg.Type == EScriptArgType.HostLabel)
        {
            CheckHostLabel(at, script, arg);
        }
        else if (!string.IsNullOrEmpty(arg.Host))
        {
            Error(at.Field("host"), "only for the type hostLabel");
        }

        bool hasValue = arg.Format.Contains(ScriptArgConfig.ValueToken);
        if (arg.Type is EScriptArgType.Flag or EScriptArgType.Fixed)
        {
            if (hasValue || string.IsNullOrWhiteSpace(arg.Format))
            {
                Error(at.Field("format"), arg.Type == EScriptArgType.Flag ? "enter what is passed when it is on, e.g. --dry-run" : "enter what is always passed, e.g. --yes");
            }
        }
        else if (!hasValue)
        {
            Error(at.Field("format"), $"must hold {ScriptArgConfig.ValueToken}, which stands for {(arg.Type == EScriptArgType.HostLabel ? "the label" : "what is entered")}");
        }

        if (ArgumentFormat.FindProblem(arg.Format) is { } unsplittable)
        {
            Error(at.Field("format"), unsplittable);
        }

        if (arg.Multiple && arg.Type is not (EScriptArgType.Text or EScriptArgType.Number or EScriptArgType.Choice))
        {
            Error(at.Field("multiple"), "only for text, number and choice");
        }

        if (arg.Type == EScriptArgType.Choice)
        {
            CheckOffer(at, arg);
        }
        else if (arg.Type == EScriptArgType.Number && arg.Min > arg.Max)
        {
            Error(at.Field("max"), "is less than min");
        }

        if (string.IsNullOrEmpty(arg.Default))
        {
            return;
        }

        IReadOnlyList<string> defaults = arg.SplitValues(arg.Default);
        switch (arg.Type)
        {
            case EScriptArgType.HostLabel:
                Error(at.Field("default"), "the label is that of the chosen machine, so it has no default");
                break;
            case EScriptArgType.Flag when arg.Default is not ("true" or "false"):
                Error(at.Field("default"), "true or false");
                break;
            case EScriptArgType.Choice when FindListProblem(arg, Lists) == null && defaults.FirstOrDefault(value => !arg.ChoicesOf(Lists).Contains(value)) is { } unknown:
                Error(at.Field("default"), $"\"{unknown}\" is not one of the choices");
                break;
            case EScriptArgType.Number when defaults.Select(value => FindNumberProblem(arg, value)).FirstOrDefault(problem => problem != null) is { } problem:
                Error(at.Field("default"), problem);
                break;
            case EScriptArgType.Host when FindHostProblem(arg, _config.Hosts, arg.Default) is { } unusable:
                if (_config.FindHost(arg.Default) == null)
                {
                    Reference(at.Field("default"), unusable);
                }
                else
                {
                    Error(at.Field("default"), unusable);
                }

                break;
        }
    }

    private void CheckSecret(At at, ScriptConfig script, ScriptArgConfig arg)
    {
        if (string.IsNullOrEmpty(arg.Variable))
        {
            Error(at.Field("variable"), "enter the name of the environment variable, e.g. BUILD_PASSWORD");
        }
        else if (!EnvNamePattern().IsMatch(arg.Variable))
        {
            Error(at.Field("variable"), $"\"{arg.Variable}\" cannot be the name of an environment variable");
        }
        else if (ReservedVariablePattern().IsMatch(arg.Variable))
        {
            Error(at.Field("variable"), $"{arg.Variable} is used by the shell or this app. Choose another name");
        }
        else if (script.Env.ContainsKey(arg.Variable))
        {
            Error(at.Field("variable"), $"{arg.Variable} is already one of the environment variables of this script");
        }
        else if (script.Args.TakeWhile(other => other != arg).Any(other => other.Type == EScriptArgType.Secret && other.Variable == arg.Variable))
        {
            Error(at.Field("variable"), $"another argument sets {arg.Variable} already");
        }

        // The value is not in the message: whoever wrote one there may have meant it.
        if (!string.IsNullOrEmpty(arg.Default))
        {
            Error(at.Field("default"), "a secret is never stored, so it has no default");
        }

        if (arg.Format != ScriptArgConfig.ValueToken)
        {
            Error(at.Field("format"), "a secret is never on the command line, so it has no format");
        }

        if (arg.Multiple)
        {
            Error(at.Field("multiple"), "only for text, number and choice");
        }

        if (arg.Kinds.Count > 0)
        {
            Error(at.Field("kinds"), "only for the type host");
        }

        if (!string.IsNullOrEmpty(arg.List))
        {
            Error(at.Field("list"), "only for the type choice");
        }

        if (!string.IsNullOrEmpty(arg.Host))
        {
            Error(at.Field("host"), "only for the type hostLabel");
        }
    }

    private void CheckHostLabel(At at, ScriptConfig script, ScriptArgConfig arg)
    {
        if (FindMachineProblem(script, arg) is not { } problem)
        {
            return;
        }

        if (!string.IsNullOrEmpty(arg.Host) && script.Args.All(other => other.Name != arg.Host))
        {
            Reference(at.Field("host"), problem);
        }
        else
        {
            Error(at.Field("host"), problem);
        }
    }

    /// <summary>For type hostLabel. Null when it names an argument of the type host.</summary>
    public static string? FindMachineProblem(ScriptConfig script, ScriptArgConfig arg) =>
        string.IsNullOrEmpty(arg.Host) ? "enter the name of the argument of the type host whose machine is meant"
        : script.Args.FirstOrDefault(other => other.Name == arg.Host) is not { } machine ? $"there is no argument \"{arg.Host}\" in this script"
        : machine.Type != EScriptArgType.Host ? $"the argument \"{arg.Host}\" is not of the type host" : null;

    /// <summary>General has none.</summary>
    private Dictionary<string, ChoiceListConfig> Lists => _project?.Lists ?? [];

    /// <summary>What a dropdown offers: choices of its own, or a list of the project.</summary>
    private void CheckOffer(At at, ScriptArgConfig arg)
    {
        if (string.IsNullOrEmpty(arg.List))
        {
            CheckChoices(at, arg.Choices, arg.ChoiceLabels);
        }
        else if (arg.Choices.Count > 0 || arg.ChoiceLabels.Count > 0)
        {
            Error(at.Field("list"), "either a list of the project or choices of its own, not both");
        }
        else if (_project == null)
        {
            Error(at.Field("list"), "a script of General belongs to no project, so it has no lists. Enter the choices here");
        }
        else if (FindListProblem(arg, Lists) is { } problem)
        {
            if (Lists.ContainsKey(arg.List))
            {
                Error(at.Field("list"), problem);
            }
            else
            {
                Reference(at.Field("list"), problem);
            }
        }
    }

    /// <summary>Null when the argument has no list, or one with something to choose.</summary>
    public static string? FindListProblem(ScriptArgConfig arg, IReadOnlyDictionary<string, ChoiceListConfig> lists) => string.IsNullOrEmpty(arg.List) ? null
        : !lists.TryGetValue(arg.List, out ChoiceListConfig? list) ? $"there is no list \"{arg.List}\" in this project"
        : list.Choices.Count == 0 ? $"the list \"{arg.List}\" has no choices" : null;

    private void CheckChoices(At at, List<string> choices, Dictionary<string, string> labels)
    {
        if (choices.Count == 0)
        {
            Error(at.Field("choices"), "enter at least one choice");
        }

        for (int i = 0; i < choices.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(choices[i]))
            {
                Error(at.Index("choices", i), "enter a value");
            }
            else if (choices.IndexOf(choices[i]) < i)
            {
                Error(at.Index("choices", i), $"\"{choices[i]}\" is there twice");
            }
        }

        foreach (string value in labels.Keys.Where(value => !choices.Contains(value)))
        {
            Error(at.Field("choiceLabels"), $"\"{value}\" is not one of the choices");
        }
    }

    /// <summary>Null when it is a number that the argument takes.</summary>
    public static string? FindNumberProblem(ScriptArgConfig arg, string value)
    {
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        if (!decimal.TryParse(value, style, CultureInfo.InvariantCulture, out decimal number))
        {
            return $"\"{value}\" is not a number";
        }

        return number < arg.Min ? string.Create(CultureInfo.InvariantCulture, $"must be at least {arg.Min}")
            : number > arg.Max ? string.Create(CultureInfo.InvariantCulture, $"must be at most {arg.Max}") : null;
    }

    /// <summary>Null when it is the name of a host that the argument takes.</summary>
    public static string? FindHostProblem(ScriptArgConfig arg, IReadOnlyList<HostConfig> hosts, string value)
    {
        if (arg.HostsOf(hosts).Any(host => host.Name == value))
        {
            return null;
        }

        return hosts.FirstOrDefault(host => host.Name == value) is not { } other ? $"host \"{value}\" is not in hosts"
            : other.Kind == EHostKind.Git ? $"\"{value}\" is a git server; nothing can run there"
            : $"\"{value}\" is a {(other.Kind == EHostKind.Local ? "local" : "remote")} host, which cannot be chosen here";
    }

    // ---- repositories

    private void CheckRepos(At root, List<RepoConfig> repos, List<string> shared)
    {
        List<(ProjectConfig? Project, RepoConfig Repo)> all = _config.AllRepos().ToList();
        for (int i = 0; i < repos.Count; i++)
        {
            RepoConfig repo = repos[i];
            At at = root.Item("repos", i, "repos");
            if (RepoFolder.FindProblem(repo.Folder) is { } problem)
            {
                Error(at.Field("folder"), problem);
            }
            else
            {
                // Said once, at the later one.
                (ProjectConfig? Project, RepoConfig Repo) first = all.First(item => IsSame(item.Repo.Folder, repo.Folder));
                if (!ReferenceEquals(first.Repo, repo) && all.Any(item => ReferenceEquals(item.Repo, repo)))
                {
                    Error(at.Field("folder"), $"\"{repo.Folder}\" is also in {(first.Project == null ? "general" : $"projects/{first.Project.Id}")}/repos. List a repository once, and name it in \"sharedRepos\" of the others");
                }
            }

            if (string.IsNullOrWhiteSpace(repo.Url))
            {
                Error(at.Field("url") with { Where = $"repos/{repo.Folder}" }, "url is not set");
            }
        }

        for (int i = 0; i < shared.Count; i++)
        {
            if (!all.Any(item => IsSame(item.Repo.Folder, shared[i])))
            {
                Reference(root.Index("sharedRepos", i) with { Where = "sharedRepos" }, $"\"{shared[i]}\" is not the folder of any repository in the config");
            }
        }

        static bool IsSame(string a, string b) => RepoFolder.Normalize(a).Equals(RepoFolder.Normalize(b), StringComparison.OrdinalIgnoreCase);
    }

    // ---- shared

    private void CheckHost(At at, string? name)
    {
        if (_config.IsLocalHost(name))
        {
            return;
        }

        if (_config.FindHost(name) is not { } host)
        {
            Reference(at, $"host \"{name}\" is not in hosts");
        }
        else if (host.Kind == EHostKind.Git)
        {
            Error(at, $"\"{name}\" is a git server; nothing can run there");
        }
    }

    private void CheckRemotePath(At at, string? host, string? path)
    {
        if (!_config.IsLocalHost(host) && _config.FindHost(host) is { } found && string.IsNullOrEmpty(found.ProjectsRoot)
            && !string.IsNullOrEmpty(path) && !ConfigPaths.IsAbsoluteOnHost(path))
        {
            Reference(at, $"\"{path}\" is relative, but host \"{host}\" has no projectsRoot");
        }
    }

    private void CheckEnv(At owner, Dictionary<string, string> env)
    {
        foreach (string name in env.Keys.Where(name => !EnvNamePattern().IsMatch(name)))
        {
            Error(owner.Field("env"), $"\"{name}\" cannot be the name of an environment variable");
        }
    }

    private void CheckPort(At at, int port)
    {
        if (port is < 1 or > 65535)
        {
            Error(at, $"{port} is not a port");
        }
    }

    private void CheckId(At at, string id)
    {
        if (!IdPattern().IsMatch(id))
        {
            Error(at, $"\"{id}\" may only hold letters, digits, '.', '_' and '-', and begins with a letter or digit");
        }
    }

    private void CheckLabel(At at, string name)
    {
        if (!LabelPattern().IsMatch(name))
        {
            Error(at, $"\"{name}\" cannot hold slashes or line breaks");
        }
    }

    private void Error(At at, string message) => _issues.Add(new ConfigIssue(EIssueSeverity.Error, at.Path, at.Where, message));
    private void Reference(At at, string message) => _issues.Add(new ConfigIssue(EIssueSeverity.Reference, at.Path, at.Where, message));
    private void Warning(At at, string message) => _issues.Add(new ConfigIssue(EIssueSeverity.Warning, at.Path, at.Where, message));
}
