using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Scripts;

/// <summary>A script with its arguments, ready to run: a program, a folder, and the same as text.</summary>
/// <param name="Args">The script file first.</param>
/// <param name="WorkingDirectory">On a remote host it may start with "~/", which is that host's home folder.</param>
public sealed record ScriptCommand(string WorkingDirectory, string Program, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string> Env)
{
    /// <summary>
    /// Environment variables that were entered for this run, by name. Apart from <see cref="Env"/>, because they must not be written to a
    /// file, not even for a moment, and not reach any program but the script.
    /// </summary>
    public IReadOnlyDictionary<string, string> Secrets { get; init; } = new Dictionary<string, string>();

    /// <summary>For people: what they would type. Of a secret it says that it is set.</summary>
    public string Display => string.Concat(Secrets.Keys.Select(name => $"{name}={SecretMask.Mask} ")) + new ProcessSpec(Program, Args).Display;

    /// <summary>For bash on the host: every value is a literal, only a leading "~/" of a path is expanded.</summary>
    public string ShellText => string.Join(' ', Args.Skip(1).Select(Shell.Quote).Prepend(Shell.QuotePath(Args[0])).Prepend(Program));

    public ProcessSpec ToProcess() => new(Program, Args)
    {
        WorkingDirectory = WorkingDirectory,
        Env = Env.Concat(Secrets).ToDictionary(pair => pair.Key, pair => (string?)pair.Value),
    };

    /// <summary>For a script on this PC that runs as a normal job.</summary>
    /// <param name="paths">For this PC.</param>
    public static ScriptCommand Local(ScriptConfig script, ConfigPaths paths, IReadOnlyList<string> args, bool isWindows)
    {
        args = args.Select(paths.ExpandToken).ToList();
        Dictionary<string, string> env = ExpandEnv(script, paths);
        string configured = isWindows && !string.IsNullOrEmpty(script.WindowsPath) ? script.WindowsPath : script.Path;
        string path = paths.Resolve(configured);
        string directory = string.IsNullOrEmpty(script.WorkingDirectory)
            ? Path.GetDirectoryName(path)!
            : paths.Resolve(script.WorkingDirectory);

        if (!isWindows)
        {
            return new ScriptCommand(directory, Interpreter(path, isWindows), [path, .. args], env);
        }

        if (!IsBatchFile(path))
        {
            // Git Bash takes C:/x/y.sh; a backslash would be an escape as soon as the script handles its own path.
            return new ScriptCommand(directory, Interpreter(path, isWindows), [path.Replace('\\', '/'), .. args], env);
        }

        // cmd.exe expands these even inside quotes, and there is no reliable way to escape them.
        if (args.FirstOrDefault(arg => arg.IndexOfAny(['"', '%', '&', '|', '<', '>', '^', '!']) >= 0) is { } unsafeArg)
        {
            throw ApiException.BadRequest($"A .cmd script cannot be given this argument safely: {unsafeArg}");
        }

        return new ScriptCommand(directory, path, args, env);
    }

    /// <summary>For bash on a host: a remote one, or this PC when the script runs in a screen session.</summary>
    public static ScriptCommand ForShell(ScriptConfig script, ConfigPaths paths, IReadOnlyList<string> args)
    {
        string path = paths.Resolve(script.Path);
        int slash = path.LastIndexOf('/');
        string directory = string.IsNullOrEmpty(script.WorkingDirectory)
            ? path[..Math.Max(slash, 1)]
            : paths.Resolve(script.WorkingDirectory);

        // Called by its name from its own folder, as a person would; the full path only when it runs from elsewhere.
        string file = string.IsNullOrEmpty(script.WorkingDirectory) ? "./" + path[(slash + 1)..] : path;
        return new ScriptCommand(directory, Interpreter(path, isWindows: false), [file, .. args.Select(paths.ExpandToken)], ExpandEnv(script, paths));
    }

    private static Dictionary<string, string> ExpandEnv(ScriptConfig script, ConfigPaths paths) =>
        script.Env.ToDictionary(pair => pair.Key, pair => paths.ExpandToken(pair.Value));

    public static bool IsBatchFile(string path) =>
        path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    private static string Interpreter(string path, bool isWindows)
    {
        if (path.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
        {
            return isWindows ? "python" : "python3";
        }

        return "bash";
    }
}
