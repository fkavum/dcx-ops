using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Ssh;

namespace Main.Features.Mysql;

/// <summary>Why a target cannot be used, from the error output of ssh, docker, bash or the mysql program, for people. The first layer that fails is the one named.</summary>
/// <param name="Problem">Null when the text is not known; it is then the message.</param>
public sealed partial record TargetFailure(EProblem? Problem, string Message)
{
    public ApiException ToException(MysqlTargetConfig target) => new(StatusCodes.Status502BadGateway, $"{target.Name}: {Message}") { Problem = Problem };

    [GeneratedRegex(@"ERROR 1045 .*")]
    private static partial Regex RefusedLogin();

    /// <summary>What is missing in the config; null when it can be tried.</summary>
    public static TargetFailure? FindMissing(MysqlTargetConfig target, AppConfig config)
    {
        if (!config.IsLocalHost(target.Host))
        {
            HostConfig? host = config.FindHost(target.Host);
            if (host is not { Kind: EHostKind.Remote })
            {
                return new TargetFailure(EProblem.HostConfig, $"\"{target.Host}\" is not a server on General / Hosts / SSH.");
            }

            if (SshHosts.FindProblem(config, host) is { } problem)
            {
                return new TargetFailure(EProblem.HostConfig, $"Host \"{host.Name}\" cannot be used: {problem}.");
            }
        }

        (string Name, string? Value)[] fields = target.Mode == EMysqlMode.Container
            ? [("container", target.Container), ("database", target.Database), ("user", target.User)]
            : [("address", target.Address), ("database", target.Database), ("user", target.User)];
        foreach ((string name, string? value) in fields)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Contains(ConfigValidator.Placeholder))
            {
                return new TargetFailure(EProblem.TargetConfig, $"The {name} of this target is not set in the config yet.");
            }
        }

        return target.Password?.Contains(ConfigValidator.Placeholder) == true ? new TargetFailure(EProblem.TargetConfig, "The password of this target is not set in the config yet.") : null;
    }

    public static TargetFailure Explain(MysqlTargetConfig target, AppConfig config, string error)
    {
        HostConfig? remote = config.IsLocalHost(target.Host) ? null : config.FindHost(target.Host);
        string place = remote?.Name ?? "this PC";
        string container = $"Container {target.Container}";
        return 0 switch
        {
            _ when remote != null && SshFailure.IsIn(error) => OfHost(remote, SshFailure.Explain(error, false, remote)),
            _ when error.Contains("No such container") => new(EProblem.Container, $"There is no container {target.Container} on {place}. Start its service once to create it, or correct the name."),
            _ when error.Contains("is not running") => new(EProblem.Container, $"{container} is stopped on {place}. Start it first."),
            _ when error.Contains("is paused") => new(EProblem.Container, $"{container} is paused on {place}."),
            _ when error.Contains("is restarting") => new(EProblem.Container, $"{container} is restarting on {place}. Look at its log if that does not end."),
            _ when error.Contains("permission denied while trying to connect to the") => new(EProblem.Docker, $"The user on {place} may not use Docker."),
            _ when error.Contains("Cannot connect to the Docker daemon") || error.Contains("failed to connect to the docker API") => new(EProblem.Docker, $"Docker is not running on {place}. Start it first."),
            _ when error.Contains("docker: command not found") => new(EProblem.Docker, $"Docker is not installed on {place}, or not where the app looks for it."),
            _ when error.Contains("command not found") || error.Contains("executable file not found") => new(EProblem.Program, $"A program is missing on {place}: {SshFailure.LastLine(error)}"),
            _ when error.Contains("ERROR 1045") => RefusedBy(target, RefusedLogin().Match(error).Value.Trim()),
            _ when error.Contains("ERROR 2002") || error.Contains("ERROR 2003") || error.Contains("ERROR 2005") || error.Contains("/dev/tcp/") => NoServer(target, config, SshFailure.LastLine(error)),
            _ => new(null, SshFailure.LastLine(error) ?? "It failed without a message."),
        };
    }

    public static TargetFailure OfHost(HostConfig host, SshFailure failure) => new(failure.Problem, $"Host \"{host.Name}\": {failure.Message}");

    /// <param name="answer">What MySQL says; it names the address the login came from.</param>
    public static TargetFailure RefusedBy(MysqlTargetConfig target, string answer) =>
        new(EProblem.Login, $"MySQL answers, but refuses the login. Check user and password of the target. ({answer})");

    public static TargetFailure NoServer(MysqlTargetConfig target, AppConfig config, string? detail)
    {
        string what = target.Mode == EMysqlMode.Container
            ? $"Container {target.Container} runs, but no MySQL answers in it. It may still be starting."
            : $"No MySQL answers at {target.Address}:{target.Port}, seen from {(config.IsLocalHost(target.Host) ? "this PC" : target.Host)}.";
        return new TargetFailure(EProblem.Server, string.IsNullOrWhiteSpace(detail) ? what : $"{what} ({detail.Trim()})");
    }
}
