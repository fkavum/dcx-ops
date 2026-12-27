using System.Diagnostics;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Mysql;

namespace Main.Features.Status;

/// <summary>
/// SELECT 1 with the target's own login. Never a bare connection to the port: MySQL counts those as failed logins and blocks
/// the address after a while.
/// </summary>
public sealed class MysqlProbe(IConfigStore configStore, MysqlCommands commands, MysqlInspector inspector, IProcessRunner runner)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task<StatusResult> CheckAsync(MysqlTargetConfig target, CancellationToken cancellationToken)
    {
        ProcessSpec query;
        try
        {
            inspector.RequireTools(target);
            query = SshProbe.Quick(commands.Query(target, "SELECT 1"));
        }
        catch (ApiException e)
        {
            return new StatusResult(EStatusState.NotConfigured, e.Message);
        }

        var watch = Stopwatch.StartNew();
        CapturedResult result = await runner.CaptureAsync(query, Timeout, cancellationToken);
        return Classify(result, target, !configStore.Config.IsLocalHost(target.Host), watch.ElapsedMilliseconds);
    }

    public static StatusResult Classify(CapturedResult result, MysqlTargetConfig target, bool remote, long latencyMs)
    {
        string error = result.StdErr;
        return 0 switch
        {
            _ when result.Succeeded && result.StdOut.Trim() == "1" => new StatusResult(EStatusState.Online, "Login and query work.", latencyMs),
            _ when result.TimedOut => new StatusResult(EStatusState.Offline, $"No answer within {Timeout.TotalSeconds:0} seconds."),
            // ssh's own failure: nothing is known about the database.
            _ when remote && result.ExitCode == 255 => new StatusResult(EStatusState.Unknown, $"Host \"{target.Host}\" cannot be used. {SshProbe.ExplainLogin(result)}")
            {
                AutomaticPause = SshProbe.PauseAfter(result),
            },
            _ when error.Contains("command not found") => new StatusResult(EStatusState.NotConfigured, $"The check needs a program that is missing on {target.Host ?? "this PC"}. {SshProbe.LastLine(error)}"),
            _ when error.Contains("is not running") => new StatusResult(EStatusState.Offline, $"Container {target.Container} is stopped."),
            _ when error.Contains("No such container") => new StatusResult(EStatusState.Offline, $"There is no container {target.Container}."),
            _ when error.Contains("Cannot connect to the Docker daemon") => new StatusResult(EStatusState.Offline, "Docker does not run there."),
            _ when error.Contains("Access denied") => new StatusResult(EStatusState.Degraded, $"MySQL answers, but refuses the login. {SshProbe.LastLine(error)}"),
            _ => new StatusResult(EStatusState.Offline, SshProbe.LastLine(error) ?? $"Exit code {result.ExitCode}."),
        };
    }
}
