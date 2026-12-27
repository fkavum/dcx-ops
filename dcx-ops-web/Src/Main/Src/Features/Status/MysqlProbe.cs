using System.Diagnostics;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Mysql;
using Main.Features.Mysql.Viewer;
using Main.Features.Ssh;

namespace Main.Features.Status;

/// <summary>
/// The config, then the host, then one query with the target's own login; the first that fails is the answer. Never a bare connection
/// to the port: MySQL counts those as failed logins and blocks the address after a while.
/// </summary>
public sealed class MysqlProbe(IConfigStore configStore, SshProbe ssh, MysqlCommands commands, MysqlInspector inspector, MysqlSessions sessions, IProcessRunner runner)
{
    /// <summary>With the 10 seconds of the host still below the limit of the board.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    public async Task<StatusResult> CheckAsync(MysqlTargetConfig target, CancellationToken cancellationToken)
    {
        AppConfig config = configStore.Config;
        if (TargetFailure.FindMissing(target, config) is { } missing)
        {
            return Of(missing);
        }

        if (!config.IsLocalHost(target.Host))
        {
            HostConfig host = config.FindHost(target.Host)!;
            StatusResult login = await ssh.CheckAsync(host, cancellationToken);
            if (login.State != EStatusState.Online)
            {
                return login with
                {
                    State = login.Problem == EProblem.SshNotSetUp ? EStatusState.NotConfigured : login.State,
                    Message = $"Host \"{host.Name}\": {login.Message}",
                    LatencyMs = null,
                };
            }
        }

        try
        {
            string sql = $"SELECT VERSION(), (SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name = '{MysqlNames.CheckDatabase(target.Database)}')";
            return inspector.CanOnlyBrowse(target)
                ? await AskWithDriverAsync(target, sql, cancellationToken)
                : await AskAsync(target, sql, config, cancellationToken);
        }
        catch (ApiException e)
        {
            return Of(new TargetFailure(e.Problem ?? EProblem.TargetConfig, e.Message.StartsWith($"{target.Name}: ") ? e.Message[(target.Name.Length + 2)..] : e.Message));
        }
    }

    public static StatusResult Classify(CapturedResult result, MysqlTargetConfig target, AppConfig config, long latencyMs)
    {
        if (result.TimedOut)
        {
            return Of(TargetFailure.NoServer(target, config, $"nothing within {Timeout.TotalSeconds:0} seconds"));
        }

        string[] answer = result.StdOut.Trim().Split('\t');
        return result.Succeeded && answer.Length == 2 ? Online(target, answer[0], answer[1] != "0", latencyMs) : Of(TargetFailure.Explain(target, config, result.StdErr));
    }

    private static StatusResult Online(MysqlTargetConfig target, string version, bool exists, long latencyMs) => exists
        ? new StatusResult(EStatusState.Online, $"MySQL {version}, login and database work.", latencyMs)
        : new StatusResult(EStatusState.Degraded, $"MySQL {version} and the login work, but there is no database \"{target.Database}\", or the login may not see it.", latencyMs)
        {
            Problem = EProblem.Database,
        };

    private static StatusResult Of(TargetFailure failure) => new(failure.Problem switch
    {
        EProblem.HostConfig or EProblem.TargetConfig or EProblem.Program or EProblem.SshNotSetUp => EStatusState.NotConfigured,
        EProblem.Login or EProblem.HostNotTrusted or EProblem.HostKeyChanged or EProblem.KeyRefused or EProblem.SshFailed => EStatusState.Degraded,
        _ => EStatusState.Offline,
    }, failure.Message)
    {
        Problem = failure.Problem,
    };

    private async Task<StatusResult> AskAsync(MysqlTargetConfig target, string sql, AppConfig config, CancellationToken cancellationToken)
    {
        inspector.RequireTools(target);
        ProcessSpec query = SshFailure.Quick(commands.Query(target, sql));
        var watch = Stopwatch.StartNew();
        return Classify(await runner.CaptureAsync(query, Timeout, cancellationToken), target, config, watch.ElapsedMilliseconds);
    }

    /// <summary>Without the mysql program on this PC the viewer's way is the only one.</summary>
    private Task<StatusResult> AskWithDriverAsync(MysqlTargetConfig target, string sql, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        return sessions.ReadAsync(target, new SessionLimits(Timeout, 10), async session =>
        {
            (string version, bool exists) = (await session.ListAsync(sql, reader => (reader.GetString(0), reader.GetInt64(1) > 0)))[0];
            return Online(target, version, exists, watch.ElapsedMilliseconds);
        }, cancellationToken);
    }
}
