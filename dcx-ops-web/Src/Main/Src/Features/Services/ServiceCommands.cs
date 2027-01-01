using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Scripts;

namespace Main.Features.Services;

/// <summary>How one service is run: the program, or for containers what brings them up and then what follows them.</summary>
public sealed record ServiceCommand(EServiceRuntime RunsIn, ProcessSpec Run, ProcessSpec? Follow)
{
    public string Display => Follow == null ? Run.Display : $"{Run.Display} && {Follow.Display}";
}

/// <summary>Builds the programs of starting and stopping from the config. Runs nothing, so a preview shows what a run does.</summary>
public sealed class ServiceCommands(AppConfig config, ProjectConfig project)
{
    private readonly ConfigPaths _paths = ConfigPaths.For(config, project, null);

    public ServiceCommand Start(ServiceConfig service, ServiceStartConfig start)
    {
        string what = $"{service.Name}, start in {start.Mode}";
        if (start.Kind == EServiceStartKind.Command)
        {
            return new ServiceCommand(EServiceRuntime.Process, Command(start.Command, what), null);
        }

        ComposeConfig compose = start.Compose ?? throw ApiException.BadRequest($"{what}: no compose settings in the config.");
        return new ServiceCommand(EServiceRuntime.Docker,
            Compose(compose, what, ["up", "-d", ..compose.Build ? new[] { "--build" } : []]), Compose(compose, what, ["logs", "-f", "--tail", "200"]));
    }

    /// <summary>What a service's own stop runs after its job has ended; null when that is all.</summary>
    public ProcessSpec? Stop(ServiceConfig service)
    {
        string what = $"{service.Name}, stop";
        return service.Stop?.Kind switch
        {
            EServiceStopKind.Command => Command(service.Stop.Command, what),
            EServiceStopKind.ComposeStop or EServiceStopKind.ComposeDown => Compose(
                service.Stop.Compose ?? service.Start.FirstOrDefault(start => start.Compose != null)?.Compose ?? throw ApiException.BadRequest($"{what}: no compose settings in the config."),
                what, [service.Stop.Kind == EServiceStopKind.ComposeStop ? "stop" : "down"]),
            _ => null,
        };
    }

    public static ProcessSpec StopContainer(string container) => new("docker", "stop", container);

    /// <param name="omitted">Names of arguments that are left out; with one of the type host also the labels of its machine.</param>
    /// <param name="added">Passed after the others.</param>
    public ProcessSpec Script(ScriptConfig script, IReadOnlyDictionary<string, string>? values, IReadOnlyCollection<string>? omitted = null, IReadOnlyCollection<string>? added = null)
    {
        ScriptPath(script); // says so when it is missing
        var used = new ScriptConfig { Name = script.Name, Args = script.Args.Where(arg => !IsOmitted(arg.Name) && !(arg.Type == EScriptArgType.HostLabel && IsOmitted(arg.Host))).ToList() };
        Dictionary<string, string?> given = (values ?? new Dictionary<string, string>()).ToDictionary(item => item.Key, item => (string?)item.Value);
        List<string> args = [..ScriptArguments.Build(used, given, config.Hosts, project.Lists), ..added ?? []];
        return (ScriptCommand.Local(script, _paths, args, OperatingSystem.IsWindows()) with { Secrets = ScriptArguments.Secrets(used, given) }).ToProcess();

        bool IsOmitted(string? name) => name != null && omitted?.Contains(name) == true;
    }

    /// <summary>A script of the project that runs on this PC.</summary>
    public ScriptConfig FindScript(string? id)
    {
        ScriptConfig script = project.FindScript(id) ?? throw ApiException.BadRequest($"{project.Name} has no script \"{id}\" in the config.");
        return config.HostOf(project, script) is not { } host || config.IsLocalHost(host) ? script : throw ApiException.BadRequest($"The script \"{id}\" runs on {host}; starting and stopping is for this PC.");
    }

    public string ScriptPath(ScriptConfig script)
    {
        string path = OperatingSystem.IsWindows() && !string.IsNullOrEmpty(script.WindowsPath) ? script.WindowsPath : script.Path;
        string full = _paths.Resolve(path);
        return File.Exists(full) ? full : throw ApiException.BadRequest($"Script does not exist: {full}");
    }

    public ProcessSpec Command(CommandConfig? command, string what)
    {
        string? program = string.IsNullOrWhiteSpace(command?.Program) ? null : _paths.ExpandToken(command.Program.Trim());
        if (command == null || (program == null && string.IsNullOrWhiteSpace(command.Shell)))
        {
            throw ApiException.BadRequest($"{what}: no command in the config.");
        }

        string directory = Folder(command.WorkingDirectory, what);
        ProcessSpec spec = program == null
            ? new ProcessSpec("bash", "-c", _paths.ExpandToken(command.Shell!))
            : new ProcessSpec(program.Contains('/') || program.Contains('\\') ? AppPaths.Expand(program, directory) : program, command.Args.Select(_paths.ExpandToken).ToList());
        return spec with { WorkingDirectory = directory, Env = ExpandEnv(command.Env) };
    }

    private ProcessSpec Compose(ComposeConfig compose, string what, IEnumerable<string> action)
    {
        List<string> args = ["compose"];
        foreach (string file in compose.Files)
        {
            args.AddRange(["-f", _paths.ExpandToken(file)]);
        }

        Add("-p", compose.ProjectName);
        Add("--env-file", compose.EnvFile);
        compose.Profiles.ForEach(profile => Add("--profile", profile));
        args.AddRange(action);
        if (!string.IsNullOrWhiteSpace(compose.Service))
        {
            args.Add(compose.Service.Trim());
        }

        return new ProcessSpec("docker", args) { WorkingDirectory = Folder(compose.WorkingDirectory, what), Env = ExpandEnv(compose.Env) };

        void Add(string option, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                args.AddRange([option, _paths.ExpandToken(value.Trim())]);
            }
        }
    }

    private string Folder(string? configured, string what)
    {
        string folder = string.IsNullOrWhiteSpace(configured) ? _paths.Root! : _paths.Resolve(_paths.ExpandToken(configured.Trim()));
        return Directory.Exists(folder) ? folder : throw ApiException.BadRequest($"{what}: there is no folder {folder}");
    }

    private Dictionary<string, string?> ExpandEnv(Dictionary<string, string> env) => env.ToDictionary(item => item.Key, item => (string?)_paths.ExpandToken(item.Value));
}
