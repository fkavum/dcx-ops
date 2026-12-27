using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh;
using Main.Features.Ssh.Contracts;
using MySqlConnector;

namespace Main.Features.Mysql.Viewer;

/// <param name="MaxRows">sql_select_limit: how many rows a SELECT without its own LIMIT returns.</param>
public sealed record SessionLimits(TimeSpan Time, int MaxRows);

/// <summary>
/// Connections for reading only. Every use gets a session in which the server itself refuses changes, with limits on time and rows.
/// Connections are kept for a minute, because opening one means starting docker or ssh.
/// </summary>
public sealed partial class MysqlSessions(IConfigStore configStore, ISshCommandBuilder ssh, IProcessRunner runner) : IAsyncDisposable
{
    private const int MaxPerServer = 4;
    private static readonly TimeSpan IdleTime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ConnectTime = TimeSpan.FromSeconds(10);

    /// <summary>The server stops a SELECT itself when its time is up; this is for everything else.</summary>
    private static readonly TimeSpan GraceTime = TimeSpan.FromSeconds(3);

    /// <summary>With these MySQL would read strings differently from <see cref="SqlGuard"/>. The last ones contain ANSI_QUOTES.</summary>
    private static readonly string[] RefusedModes = ["ANSI_QUOTES", "NO_BACKSLASH_ESCAPES", "ANSI", "DB2", "MAXDB", "MSSQL", "ORACLE", "POSTGRESQL"];

    private readonly object _lock = new();
    private readonly Dictionary<string, Server> _servers = [];
    private bool _isDisposed;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*\z")]
    private static partial Regex ContainerPattern();

    [GeneratedRegex(@"^[A-Za-z0-9:][A-Za-z0-9_.:-]*\z")]
    private static partial Regex AddressPattern();

    /// <summary>Null when these can be used on a command line.</summary>
    public static string? FindProblem(MysqlTargetConfig target) => target.Mode switch
    {
        EMysqlMode.Container when !ContainerPattern().IsMatch(target.Container ?? "") => $"\"{target.Container}\" cannot be the name of a container.",
        EMysqlMode.Direct when !AddressPattern().IsMatch(target.Address) => $"\"{target.Address}\" cannot be an address.",
        EMysqlMode.Direct when target.Port is < 1 or > 65535 => $"{target.Port} is not a port.",
        _ => null,
    };

    /// <param name="read">Must be done with the session when it returns.</param>
    public async Task<T> ReadAsync<T>(MysqlTargetConfig target, SessionLimits limits, Func<MysqlSession, Task<T>> read, CancellationToken cancellationToken)
    {
        Server server = ServerOf(target);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await server.Slots.WaitAsync(cancellationToken);
        Connection? connection = null;
        Task? work = null;
        bool isFinished = false;
        try
        {
            connection = await PrepareAsync(server, target, limits, cancellationToken);
            timer.CancelAfter(limits.Time + GraceTime);
            var session = new MysqlSession(connection.Driver, connection.Version);
            Task<T> reading = read(session);
            work = reading;
            T result = await reading.WaitAsync(timer.Token);
            isFinished = !session.IsAbandoned;
            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ApiException(StatusCodes.Status504GatewayTimeout,
                $"{target.Name}: stopped after {limits.Time.TotalSeconds:0} seconds. The limit is databaseViewer.timeoutSeconds in the config.");
        }
        catch (MySqlException e) when (connection != null)
        {
            isFinished = connection.Driver.State == System.Data.ConnectionState.Open;
            throw Explain(target, e, limits);
        }
        catch (Exception e) when (e is not OperationCanceledException && connection?.Driver.State == System.Data.ConnectionState.Open && work is { IsCompleted: true })
        {
            isFinished = true;
            throw;
        }
        finally
        {
            if (connection == null)
            {
                server.Slots.Release();
            }
            else
            {
                // The answer does not wait for the clean-up, but the next use of this slot does.
                _ = ReleaseAsync(server, target, connection, work, isFinished);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<Connection> idle;
        lock (_lock)
        {
            _isDisposed = true;
            idle = _servers.Values.SelectMany(server => server.Idle).ToList();
            _servers.Clear();
        }

        await Task.WhenAll(idle.Select(connection => connection.DisposeAsync().AsTask()));
    }

    // ---- one use of a connection

    private async Task<Connection> PrepareAsync(Server server, MysqlTargetConfig target, SessionLimits limits, CancellationToken cancellationToken)
    {
        while (TakeIdle(server) is { } idle)
        {
            try
            {
                await MakeReadOnlyAsync(idle, limits).WaitAsync(ConnectTime, cancellationToken);
                return idle;
            }
            catch (Exception e)
            {
                await idle.DisposeAsync();
                if (e is OperationCanceledException)
                {
                    throw;
                }

                // It was closed while nobody used it (server restarted, container replaced): try the next, or a new one.
            }
        }

        Connection connection = await OpenAsync(target, cancellationToken);
        try
        {
            await MakeReadOnlyAsync(connection, limits).WaitAsync(ConnectTime, cancellationToken);
            return connection;
        }
        catch (Exception e)
        {
            await connection.DisposeAsync();
            throw e switch
            {
                MySqlException failure => Explain(target, failure, limits),
                TimeoutException => new ApiException(StatusCodes.Status504GatewayTimeout, $"{target.Name}: no answer within {ConnectTime.TotalSeconds:0} seconds"),
                _ => e,
            };
        }
    }

    /// <summary>
    /// The session setting alone is not enough: a stored function can switch it off for the next statement. So each use is a read-only
    /// transaction, started after a reset. The answer is checked: a server that ignores any of this is not used.
    /// </summary>
    private static async Task MakeReadOnlyAsync(Connection connection, SessionLimits limits)
    {
        string statistics = connection.Version.Major >= 8 ? ", SESSION information_schema_stats_expiry = 0" : ""; // else sizes may be a day old
        await using MySqlCommand command = connection.Driver.CreateCommand();
        command.CommandText =
            $"SET SESSION sql_mode = @mode, SESSION max_execution_time = {(long)limits.Time.TotalMilliseconds}, SESSION sql_select_limit = {limits.MaxRows}, "
            + $"SESSION lock_wait_timeout = 5{statistics}; "
            + "SET SESSION TRANSACTION READ ONLY; START TRANSACTION READ ONLY; SELECT @@SESSION.transaction_read_only";
        command.Parameters.AddWithValue("@mode", connection.SqlMode);
        if (Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture) != 1)
        {
            throw new ApiException(StatusCodes.Status502BadGateway, "The server did not start a read-only session, so nothing was run.");
        }
    }

    private async Task ReleaseAsync(Server server, MysqlTargetConfig target, Connection connection, Task? work, bool isFinished)
    {
        try
        {
            if (isFinished)
            {
                // Rolls back, and forgets variables, locks and temporary tables.
                await connection.Driver.ResetConnectionAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                if (PutIdle(server, connection))
                {
                    return;
                }
            }
            else
            {
                await KillAsync(target, connection);
                await (work ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        catch
        {
            // The connection is thrown away in any case.
        }
        finally
        {
            server.Slots.Release();
        }

        await connection.DisposeAsync();
    }

    /// <summary>Closing the connection alone does not stop a query: MySQL notices only when it sends the result.</summary>
    private async Task KillAsync(MysqlTargetConfig target, Connection connection)
    {
        await using Connection other = await OpenAsync(target, CancellationToken.None);
        await using MySqlCommand kill = other.Driver.CreateCommand();
        kill.CommandText = $"KILL {connection.Driver.ServerThread}";
        await kill.ExecuteNonQueryAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    // ---- opening

    private async Task<Connection> OpenAsync(MysqlTargetConfig target, CancellationToken cancellationToken)
    {
        if (FindProblem(target) is { } problem)
        {
            throw ApiException.BadRequest($"{target.Name}: {problem}");
        }

        if (TargetFailure.FindMissing(target, configStore.Config) is { } missing)
        {
            throw missing.ToException(target);
        }

        MysqlBridge? bridge = BridgeSpec(target) is { } spec ? MysqlBridge.Open(runner, SshFailure.Quick(spec)) : null;
        var settings = new MySqlConnectionStringBuilder
        {
            Server = bridge == null ? target.Address : "127.0.0.1",
            Port = (uint)(bridge?.Port ?? target.Port),
            UserID = target.User,
            Password = target.Password ?? "",
            Pooling = false,
            ConnectionTimeout = (uint)ConnectTime.TotalSeconds,
            DefaultCommandTimeout = 0, // MysqlSessions stops them
            AllowUserVariables = true,
            AllowPublicKeyRetrieval = bridge != null, // the way there is ours
            AllowZeroDateTime = true,
            TreatTinyAsBoolean = false,
            GuidFormat = MySqlGuidFormat.None,
        };
        var driver = new MySqlConnection(settings.ConnectionString);
        var connection = new Connection(driver, bridge);
        try
        {
            await driver.OpenAsync(cancellationToken).WaitAsync(ConnectTime, cancellationToken);
            connection.Version = driver.ServerVersion is var text && Version.TryParse(new string(text.TakeWhile(c => char.IsAsciiDigit(c) || c == '.').ToArray()).TrimEnd('.'), out Version? version)
                ? version
                : new Version(0, 0);
            await using MySqlCommand command = driver.CreateCommand();
            command.CommandText = "SELECT @@SESSION.sql_mode";
            string mode = (string)(await command.ExecuteScalarAsync(cancellationToken))!;
            connection.SqlMode = string.Join(',', mode.Split(',').Where(item => !RefusedModes.Contains(item, StringComparer.OrdinalIgnoreCase)));
            return connection;
        }
        catch (Exception e)
        {
            // The program knows better why nobody answers than the driver does.
            string reason = bridge != null && e is not OperationCanceledException && !IsAnswer(e) ? await bridge.ExplainAsync() : "";
            await connection.DisposeAsync();
            if (e is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw reason.Length > 0 ? TargetFailure.Explain(target, configStore.Config, reason).ToException(target)
                : e is MySqlException { Number: 1045 } refused ? TargetFailure.RefusedBy(target, $"ERROR 1045 ({refused.SqlState}): {refused.Message}").ToException(target)
                : e is MySqlException failure && IsAnswer(e) ? Explain(target, failure, null)
                : TargetFailure.NoServer(target, configStore.Config, e is TimeoutException ? $"nothing within {ConnectTime.TotalSeconds:0} seconds" : (e.InnerException ?? e).Message).ToException(target);
        }
    }

    private ProcessSpec? BridgeSpec(MysqlTargetConfig target)
    {
        bool isLocal = ssh.IsLocal(target.Host);
        if (target.Mode == EMysqlMode.Direct)
        {
            return isLocal ? null : ssh.BuildCommand(target.Host, MysqlBridge.ScriptFor(target.Address, target.Port.ToString(CultureInfo.InvariantCulture)));
        }

        // The images set MYSQL_TCP_PORT only when it is another one.
        string[] command = ["docker", "exec", "-i", target.Container!, "bash", "-c", MysqlBridge.ScriptFor("127.0.0.1", "${MYSQL_TCP_PORT:-3306}")];
        return isLocal ? new ProcessSpec(command[0], command[1..]) : ssh.BuildCommand(target.Host, $"exec {Shell.Join(command)}");
    }

    private static bool IsAnswer(Exception e) => e is MySqlException { SqlState: { Length: > 0 }, Number: > 0 and < 2000 or >= 3000 };

    /// <summary>The server's message as the mysql program shows it.</summary>
    private static ApiException Explain(MysqlTargetConfig target, MySqlException e, SessionLimits? limits)
    {
        if (!IsAnswer(e))
        {
            return new ApiException(StatusCodes.Status502BadGateway, $"{target.Name}: {(e.InnerException is { } inner and not EndOfStreamException ? $"{e.Message} ({inner.Message})" : e.Message)}");
        }

        string hint = e.Number == 3024 && limits != null ? $" (after {limits.Time.TotalSeconds:0} seconds: databaseViewer.timeoutSeconds in the config)" : "";
        return ApiException.BadRequest($"ERROR {e.Number} ({e.SqlState}): {e.Message}{hint}");
    }

    // ---- the connections that are kept

    private Server ServerOf(MysqlTargetConfig target)
    {
        // Everything that decides where a connection ends up and as whom: a changed config gets new ones.
        string key = JsonSerializer.Serialize(new object?[]
        {
            target.Mode, target.Container, target.Address, target.Port, target.User, target.Password,
            ssh.IsLocal(target.Host) ? null : configStore.Config.FindHost(target.Host),
        });
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (!_servers.TryGetValue(key, out Server? server))
            {
                _servers[key] = server = new Server();
            }

            return server;
        }
    }

    private Connection? TakeIdle(Server server)
    {
        lock (_lock)
        {
            return server.Idle.TryPop(out Connection? connection) ? connection : null;
        }
    }

    private bool PutIdle(Server server, Connection connection)
    {
        lock (_lock)
        {
            if (_isDisposed)
            {
                return false;
            }

            connection.IdleSince = Environment.TickCount64;
            server.Idle.Push(connection);
        }

        _ = CloseWhenIdleAsync();
        return true;

        async Task CloseWhenIdleAsync()
        {
            await Task.Delay(IdleTime + TimeSpan.FromSeconds(1));
            List<Connection> old;
            lock (_lock)
            {
                long limit = Environment.TickCount64 - (long)IdleTime.TotalMilliseconds;
                old = server.Idle.Where(item => item.IdleSince <= limit).ToList();
                if (old.Count > 0)
                {
                    List<Connection> kept = server.Idle.Except(old).Reverse().ToList();
                    server.Idle.Clear();
                    kept.ForEach(server.Idle.Push);
                }
            }

            foreach (Connection item in old)
            {
                await item.DisposeAsync();
            }
        }
    }

    private sealed class Server
    {
        public SemaphoreSlim Slots { get; } = new(MaxPerServer);
        public Stack<Connection> Idle { get; } = [];
    }

    private sealed class Connection(MySqlConnection driver, MysqlBridge? bridge) : IAsyncDisposable
    {
        public MySqlConnection Driver { get; } = driver;
        public Version Version { get; set; } = new(0, 0);
        public string SqlMode { get; set; } = "";
        public long IdleSince { get; set; }

        public async ValueTask DisposeAsync()
        {
            try
            {
                // Says goodbye to the server when that is still possible, but does not wait for an answer.
                await Driver.CloseAsync().WaitAsync(TimeSpan.FromSeconds(1));
            }
            catch (Exception e) when (e is MySqlException or DbException or IOException or TimeoutException or InvalidOperationException)
            {
            }

            if (bridge != null)
            {
                await bridge.DisposeAsync();
            }
        }
    }
}
