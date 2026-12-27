using System.Diagnostics;
using System.Text.Json;
using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Mysql;
using Main.Features.Mysql.Viewer;
using Main.Features.Ssh;
using MySqlConnector;

namespace Main.Tests;

/// <summary>Needs Docker and the image mysql:8.0. Only with DCX_OPS_TEST_DOCKER=1, because it starts (and removes) a server of its own.</summary>
public sealed class DockerFactAttribute : FactAttribute
{
    public DockerFactAttribute() => Skip = MysqlServer.IsWanted ? null : "set DCX_OPS_TEST_DOCKER=1 to run it against a throwaway MySQL container";
}

/// <summary>A throwaway server, so that attempts to write can never meet real data.</summary>
public sealed class MysqlServer : IAsyncLifetime
{
    public const string Password = " t p$w\"1";
    public static readonly bool IsWanted = Environment.GetEnvironmentVariable("DCX_OPS_TEST_DOCKER") == "1";

    private const string Schema =
        """
        CREATE DATABASE awk; USE awk;
        CREATE TABLE parent (id INT PRIMARY KEY, name VARCHAR(50) NOT NULL) COMMENT 'the parents';
        INSERT INTO parent VALUES (1, 'one'), (2, 'two');
        CREATE TABLE `odd ``name` (
          `id` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT, `select` VARCHAR(100) NULL, `a b` TEXT, `tick``s` DECIMAL(65,30), `json` JSON, `bin` BLOB, `fix` BINARY(4),
          `day` DATE, `at` DATETIME(3), `ts` TIMESTAMP(6) NULL, `span` TIME(1), `year` YEAR, `flag` TINYINT(1), `bits` BIT(10), `f` FLOAT, `d` DOUBLE, `kind` ENUM('a','b'), `tags` SET('x','y'),
          `guid` CHAR(36), `parent_id` INT, `calc` INT AS (`flag` * 2) STORED, `place` POINT, `big` LONGTEXT,
          PRIMARY KEY (`id`), UNIQUE KEY `u` (`select`(10) DESC), KEY `two` (`parent_id`, `day`),
          CONSTRAINT `fk` FOREIGN KEY (`parent_id`) REFERENCES `parent` (`id`) ON DELETE CASCADE);
        SET sql_mode = '';
        INSERT INTO `odd ``name` (id, `select`, `a b`, `tick``s`, `json`, bin, fix, day, at, ts, span, `year`, flag, bits, f, d, kind, tags, guid, parent_id, place, big) VALUES
          (1, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL),
          (18446744073709551615, '', 'tab\there\nnew line\r\n"quote" \\ back', 12345678901234567890123456789012345.123456789012345678901234567890, '{"a": [1, null, "ü"]}', x'00ff0a27', x'01',
           '0000-00-00', '2026-12-31 23:59:58.120', '2026-01-02 03:04:05.000001', '-838:59:59.0', 2026, 2, b'1000000001', 1.1, 0.1, 'b', 'x,y', '00000000-0000-0000-0000-000000000001', 1, POINT(1,2), REPEAT('é', 20000)),
          (3, 'NULL', '😀 emoji', -0.000000000000000000000000000001, '"text"', x'', x'00000000', '2024-00-00', '1000-01-01', NULL, '00:00:00.5', 1901, 0, b'0', -3.4e38, 1.7976931348623157e308, 'a', '', 'x', 2, NULL, '');
        CREATE VIEW `v one` AS SELECT id, `select` FROM `odd ``name`;
        CREATE TABLE log (id INT); CREATE TRIGGER trg AFTER INSERT ON parent FOR EACH ROW INSERT INTO log VALUES (NEW.id);
        CREATE TABLE my (id INT) ENGINE = MyISAM; INSERT INTO my VALUES (1);
        CREATE TABLE many (id INT PRIMARY KEY, n INT, s VARCHAR(20)); SET cte_max_recursion_depth = 10000;
        INSERT INTO many WITH RECURSIVE x (i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM x WHERE i < 5000) SELECT i, i % 7, CONCAT('row_', i, IF(i % 2, '%', '')) FROM x;
        CREATE TABLE t (id INT PRIMARY KEY, v VARCHAR(20)); INSERT INTO t VALUES (1, 'a'), (2, 'b');
        CREATE FUNCTION f_write() RETURNS INT DETERMINISTIC MODIFIES SQL DATA BEGIN INSERT INTO t VALUES (99, 'f'); RETURN 1; END;
        CREATE FUNCTION f_off() RETURNS INT DETERMINISTIC BEGIN SET SESSION transaction_read_only = 0; RETURN 1; END;
        CREATE PROCEDURE p() BEGIN COMMIT; SET SESSION transaction_read_only = 0; INSERT INTO t VALUES (98, 'p'); END;
        CREATE EVENT ev ON SCHEDULE EVERY 1 DAY DISABLE DO INSERT INTO t VALUES (97, 'e');
        """;

    public string Container { get; } = $"dcx-ops-test-{Guid.NewGuid():N}"[..24];
    public int Port { get; private set; }

    public async Task InitializeAsync()
    {
        if (!IsWanted)
        {
            return;
        }

        await DockerAsync("run", "-d", "--name", Container, "-e", $"MYSQL_ROOT_PASSWORD={Password}", "-p", "127.0.0.1::3306", "mysql:8.0", "--log-bin-trust-function-creators=1", "--secure-file-priv=");
        Port = int.Parse((await DockerAsync("port", Container, "3306/tcp")).Trim().Split(':')[^1]);
        for (int i = 0; ; i++)
        {
            try
            {
                await using MySqlConnection connection = await AdminAsync();
                break;
            }
            catch (MySqlException) when (i < 120)
            {
                await Task.Delay(500);
            }
        }

        await using MySqlConnection admin = await AdminAsync();
        await ExecuteAsync(admin, Schema);
    }

    public async Task DisposeAsync()
    {
        if (IsWanted)
        {
            await DockerAsync("rm", "-f", "-v", Container);
        }
    }

    public async Task<MySqlConnection> AdminAsync()
    {
        var connection = new MySqlConnection(new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1", Port = (uint)Port, UserID = "root", Password = Password, AllowUserVariables = true, Pooling = false,
        }.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    public static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using MySqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Everything a write could change: databases, tables with their content, routines, users, settings.</summary>
    public async Task<string> FingerprintAsync()
    {
        await using MySqlConnection connection = await AdminAsync();
        List<string> lines = [];
        foreach (string sql in new[]
                 {
                     "SELECT table_schema, table_name, create_time FROM information_schema.tables WHERE table_schema NOT IN ('information_schema', 'performance_schema') ORDER BY 1, 2",
                     "SELECT schema_name FROM information_schema.schemata ORDER BY 1", "SELECT routine_name, last_altered FROM information_schema.routines WHERE routine_schema = 'awk' ORDER BY 1",
                     "SELECT user, host, authentication_string FROM mysql.user ORDER BY 1, 2", "SELECT trigger_name FROM information_schema.triggers ORDER BY 1",
                     "CHECKSUM TABLE awk.parent, awk.`odd ``name`, awk.log, awk.my, awk.many, awk.t", "SELECT @@GLOBAL.max_connections, @@GLOBAL.transaction_read_only", "SHOW MASTER STATUS",
                 })
        {
            await using MySqlCommand command = connection.CreateCommand();
            command.CommandText = sql;
            await using MySqlDataReader reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                lines.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "NULL" : Convert.ToString(reader.GetValue(i)))));
            }
        }

        return string.Join('\n', lines);
    }

    public static async Task<string> DockerAsync(params string[] args)
    {
        using Process process = Process.Start(new ProcessStartInfo("docker", args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        string output = await process.StandardOutput.ReadToEndAsync();
        string error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode == 0 ? output : throw new InvalidOperationException(error);
    }
}

/// <summary>The viewer against a real MySQL.</summary>
public sealed class MysqlViewerTests : IClassFixture<MysqlServer>, IAsyncLifetime
{
    private const string Odd = "odd `name";

    private readonly MysqlServer _server;
    private readonly TestApp _app = new();
    private readonly MysqlInspector _inspector;
    private readonly MysqlSessions _sessions;
    private readonly ViewerService _viewer;
    private readonly TargetSettings _settings;

    public MysqlViewerTests(MysqlServer server)
    {
        _server = server;
        var ssh = new SshCommandBuilder(_app.Config);
        var commands = new MysqlCommands(ssh);
        _inspector = new MysqlInspector(_app.Config, commands, _app.Runner, _app.Tools, ssh);
        _sessions = new MysqlSessions(_app.Config, ssh, _app.Runner);
        _viewer = new ViewerService(_app.Config, _inspector, _sessions);
        _settings = new TargetSettings(_app.Config, _inspector, commands, _sessions, _app.Runner);
        _app.WriteConfig(JsonSerializer.Serialize(new
        {
            mysqlTargets = new object[]
            {
                new { name = "c", mode = "container", container = server.Container, database = "awk", password = MysqlServer.Password },
                new { name = "d", mode = "direct", address = "127.0.0.1", port = server.Port, database = "awk", password = MysqlServer.Password },
                new { name = "wrong", mode = "container", container = server.Container, database = "awk", password = "no" },
                new { name = "gone", mode = "container", container = "dcx-ops-no-such-container", database = "awk" },
            },
            databaseViewer = new { pageSize = 50, maxRows = 1000, timeoutSeconds = 2 },
        }));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _sessions.DisposeAsync();
        _app.Dispose();
    }

    private Task<QueryResult> SqlAsync(string sql, string target = "c", int? limit = null) => _viewer.RunSqlAsync(target, new SqlRequest("awk", sql, limit), default);
    private Task<QueryResult> RowsAsync(RowsRequest request) => _viewer.GetRowsAsync("c", request, default);

    // ---- nothing can be changed

    /// <summary>Past the statement check on purpose: what the server refuses by itself.</summary>
    [DockerFact]
    public async Task ReadOnlySession_RefusesEveryWrite_AndNothingHasChanged()
    {
        string before = await _server.FingerprintAsync();
        string[] writes =
        [
            "INSERT INTO t VALUES (3, 'x')", "UPDATE t SET v = 'x'", "DELETE FROM t", "REPLACE INTO t VALUES (1, 'x')", "INSERT INTO my VALUES (2)", "DELETE FROM my", "LOAD DATA INFILE '/etc/hostname' INTO TABLE t",
            "WITH c AS (SELECT 1) DELETE FROM t", "WITH c AS (SELECT 1 a) UPDATE t, c SET t.v = 'x'", "EXPLAIN ANALYZE DELETE FROM t", "EXPLAIN ANALYZE UPDATE t JOIN my SET v = 'x'", "/*!50000 DELETE FROM t */",
            "SELECT f_write()", "SELECT * FROM t WHERE f_write() = 1", "CALL p2()", "SELECT * FROM t FOR UPDATE",
            "TRUNCATE TABLE t", "DROP TABLE t", "ALTER TABLE t ADD c INT", "CREATE TABLE n (id INT)", "CREATE TABLE n AS SELECT * FROM t", "CREATE TEMPORARY TABLE n (id INT)", "RENAME TABLE t TO u", "CREATE INDEX i ON t (v)",
            "CREATE DATABASE n", "DROP DATABASE awk", "ALTER DATABASE awk CHARACTER SET latin1", "CREATE VIEW n AS SELECT 1", "DROP VIEW `v one`", "DROP TRIGGER trg", "DROP FUNCTION f_write", "DROP PROCEDURE p", "DROP EVENT ev",
            "CREATE USER n", "DROP USER root@localhost", "ALTER USER root@localhost IDENTIFIED BY 'x'", "GRANT ALL ON *.* TO root@localhost", "SET PASSWORD FOR root@localhost = 'x'", "OPTIMIZE TABLE t", "REPAIR TABLE my", "LOCK TABLES t WRITE",
        ];
        await using (MySqlConnection admin = await _server.AdminAsync())
        {
            await MysqlServer.ExecuteAsync(admin, "CREATE PROCEDURE awk.p2() BEGIN INSERT INTO awk.t VALUES (96, 'p2'); END");
            before = await _server.FingerprintAsync();
        }

        List<string> ran = [];
        foreach (string sql in writes)
        {
            try
            {
                await _sessions.ReadAsync(_inspector.Get("c"), new SessionLimits(TimeSpan.FromSeconds(5), 100), async session =>
                {
                    await session.UseAsync("awk");
                    return await session.QueryAsync(sql, 100, 100);
                }, default);
                ran.Add(sql);
            }
            catch (ApiException e)
            {
                Assert.True(e.Message.StartsWith("ERROR 1792 "), $"{sql}: {e.Message}");
            }
        }

        Assert.Empty(ran);
        Assert.Equal(before, await _server.FingerprintAsync());
    }

    [DockerFact]
    public async Task RefusedStatements_NeverReachTheServer()
    {
        string before = await _server.FingerprintAsync();
        foreach (string sql in SqlGuardTests.Refused)
        {
            await Assert.ThrowsAsync<ApiException>(() => SqlAsync(sql));
        }

        Assert.Equal(before, await _server.FingerprintAsync());
    }

    /// <summary>A function that is already in the database may switch the setting off; the next use must not notice.</summary>
    [DockerFact]
    public async Task EachUse_StartsReadOnly_WithoutWhatTheLastOneLeftBehind()
    {
        long id = await IdAsync();
        await SqlAsync("SELECT f_off(), @a := 5");
        await Task.Delay(300);
        Assert.Equal(id, await IdAsync()); // the same connection

        QueryResult state = await SqlAsync("SELECT @@SESSION.transaction_read_only, @a, @@SESSION.sql_mode LIKE '%ANSI%', @@SESSION.sql_select_limit, @@SESSION.max_execution_time");
        Assert.Equal(["1", null, "0", "51", "2000"], state.Rows[0]);
        await Assert.ThrowsAsync<ApiException>(() => SqlAsync("SELECT f_write()"));

        async Task<long> IdAsync()
        {
            string text = (string)(await SqlAsync("SELECT CONNECTION_ID()")).Rows[0][0]!;
            await Task.Delay(300); // given back in the background
            return long.Parse(text);
        }
    }

    [DockerFact]
    public async Task QuotesMeanTheSame_WhateverTheServersModeIs()
    {
        await using MySqlConnection admin = await _server.AdminAsync();
        await MysqlServer.ExecuteAsync(admin, "SET @old = @@GLOBAL.sql_mode; SET GLOBAL sql_mode = 'ANSI,NO_BACKSLASH_ESCAPES'");
        try
        {
            QueryResult result = await SqlAsync("SELECT \"it\\\"s\", 'a\\'b'", "d");
            Assert.Equal(["it\"s", "a'b"], result.Rows[0]);
        }
        finally
        {
            await MysqlServer.ExecuteAsync(admin, "SET GLOBAL sql_mode = @old");
        }
    }

    // ---- limits

    [DockerFact]
    public async Task Rows_AreLimited_AlsoWithALimitOfTheirOwn()
    {
        QueryResult page = await SqlAsync("SELECT * FROM many");
        Assert.Equal((50, true), (page.Rows.Count, page.More));

        QueryResult most = await SqlAsync("SELECT * FROM many LIMIT 4000", limit: 999_999);
        Assert.Equal((1000, true), (most.Rows.Count, most.More));

        QueryResult exact = await SqlAsync("SELECT * FROM many LIMIT 50");
        Assert.Equal((50, false), (exact.Rows.Count, exact.More));
        Assert.Equal("5000", (await SqlAsync("SELECT COUNT(*) FROM many")).Rows[0][0]);
    }

    [DockerFact]
    public async Task SlowStatements_AreStopped_OnTheServerToo()
    {
        var watch = Stopwatch.StartNew();
        ApiException e = await Assert.ThrowsAsync<ApiException>(() => SqlAsync("SELECT SUM(a.n * b.n + c.n) FROM many a, many b, many c"));
        Assert.StartsWith("ERROR 3024 (HY000): ", e.Message);
        Assert.InRange(watch.Elapsed.TotalSeconds, 1.5, 5);

        // SHOW knows no time limit, and a query may be left by closing the page: then the app stops it.
        using var leave = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _viewer.RunSqlAsync("c", new SqlRequest("awk", "SELECT /* left */ SUM(a.n * b.n + c.n) + 77 FROM many a, many b, many c"), leave.Token));
        await using MySqlConnection admin = await _server.AdminAsync();
        await TestApp.WaitUntilAsync(() =>
        {
            using MySqlCommand command = admin.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM information_schema.processlist WHERE info LIKE '%77 FROM many%' AND id <> CONNECTION_ID()";
            return Convert.ToInt32(command.ExecuteScalar()) == 0;
        });
        Assert.Single((await SqlAsync("SELECT 1")).Rows); // and the next one works
    }

    // ---- values

    [DockerFact]
    public async Task Values_ArriveAsTheyAre()
    {
        QueryResult result = await RowsAsync(new RowsRequest("awk", Odd));
        Dictionary<string, int> at = result.Columns.Select((column, i) => (column.Name, i)).ToDictionary(pair => pair.Name, pair => pair.i);
        Assert.Equal(23, result.Columns.Count);
        Assert.All(result.Rows[0].Skip(1), Assert.Null);

        object?[] three = result.Rows[1];
        object?[] big = result.Rows[2];
        Assert.Equal("18446744073709551615", big[at["id"]]);
        Assert.Equal("", big[at["select"]]);
        Assert.Equal("NULL", three[at["select"]]);
        Assert.Equal("tab\there\nnew line\r\n\"quote\" \\ back", big[at["a b"]]);
        Assert.Equal("😀 emoji", three[at["a b"]]);
        Assert.Equal("12345678901234567890123456789012345.123456789012345678901234567890", big[at["tick`s"]]);
        Assert.Equal("-0.000000000000000000000000000001", three[at["tick`s"]]);
        Assert.Equal("{\"a\": [1, null, \"ü\"]}", big[at["json"]]);
        Assert.Equal(new SpecialCell("0x00FF0A27", 4, false, true), big[at["bin"]]);
        Assert.Equal(new SpecialCell("0x", 0, false, true), three[at["bin"]]);
        Assert.Equal(new SpecialCell("0x01000000", 4, false, true), big[at["fix"]]);
        Assert.Equal(("0000-00-00", "2024-00-00"), (big[at["day"]], three[at["day"]]));
        Assert.Equal(("2026-12-31 23:59:58.120", "1000-01-01 00:00:00.000"), (big[at["at"]], three[at["at"]]));
        Assert.Equal("2026-01-02 03:04:05.000001", big[at["ts"]]);
        Assert.Equal(("-838:59:59.0", "00:00:00.5"), (big[at["span"]], three[at["span"]]));
        Assert.Equal(("2026", "1901"), (big[at["year"]], three[at["year"]]));
        Assert.Equal(("2", "0"), (big[at["flag"]], three[at["flag"]]));
        Assert.Equal("513", big[at["bits"]]);
        Assert.Equal(("1.1", "0.1"), (big[at["f"]], big[at["d"]]));
        Assert.Equal("1.7976931348623157E+308", three[at["d"]]);
        Assert.Equal(("b", "x,y", ""), (big[at["kind"]], big[at["tags"]], three[at["tags"]]));
        Assert.Equal("00000000-0000-0000-0000-000000000001", big[at["guid"]]);
        Assert.Equal("4", big[at["calc"]]);
        Assert.True(Assert.IsType<SpecialCell>(big[at["place"]]).Binary);
        SpecialCell cut = Assert.IsType<SpecialCell>(big[at["big"]]);
        Assert.Equal((16_000, 20_000L, true), (cut.Text.Length, cut.Length, cut.Cut));

        // The same through a statement, where nothing is known about the table; and through the other way to the server.
        foreach (string target in new[] { "c", "d" })
        {
            QueryResult sql = await SqlAsync("SELECT * FROM `odd ``name` ORDER BY id", target);
            Assert.Equal(result.Rows[1], sql.Rows[1]);
            Assert.Equal(new string('é', 20_000), sql.Rows[2][at["big"]]);
        }
    }

    [DockerFact]
    public async Task Rows_ArePaged_Sorted_AndFiltered()
    {
        QueryResult second = await RowsAsync(new RowsRequest("awk", "many", Offset: 50));
        Assert.Equal(("51", "100", true), (second.Rows[0][0], second.Rows[^1][0], second.More));

        // Many equal values: every row must show up exactly once.
        HashSet<object?> seen = [];
        for (int offset = 0; offset < 5000; offset += 1000)
        {
            QueryResult page = await RowsAsync(new RowsRequest("awk", "many", offset, 1000, "n", true));
            Assert.Equal(offset < 4000, page.More);
            Assert.All(page.Rows, row => Assert.True(seen.Add(row[0])));
        }

        Assert.Equal(5000, seen.Count);
        Assert.Equal("10", (await CountAsync("many", new RowFilter("id", EFilterOperator.LessOrEqual, "10"))).ToString());
        Assert.Equal(5000, await CountAsync("many"));
        Assert.Equal(2500, await CountAsync("many", new RowFilter("s", EFilterOperator.Contains, "%"))); // not a wildcard
        Assert.Equal(1, await CountAsync("many", new RowFilter("s", EFilterOperator.Equal, "row_7%"), new RowFilter("n", EFilterOperator.Equal, "0")));
        Assert.Equal(0, await CountAsync("many", new RowFilter("s", EFilterOperator.Equal, "x' OR 1=1 -- ")));
        Assert.Equal(1, await CountAsync(Odd, new RowFilter("select", EFilterOperator.IsNull)));
        Assert.Equal(1, await CountAsync(Odd, new RowFilter("select", EFilterOperator.Equal, "")));
        Assert.Equal(1, await CountAsync(Odd, new RowFilter("bin", EFilterOperator.Equal, "0x00ff0a27")));
        Assert.Equal(1, await CountAsync(Odd, new RowFilter("a b", EFilterOperator.Contains, "\\ back")));
        Assert.Equal(1, await CountAsync(Odd, new RowFilter("json", EFilterOperator.Contains, "\"a\"")));
        Assert.Equal("3", (await RowsAsync(new RowsRequest("awk", Odd, Sort: "tick`s", Filters: [new RowFilter("id", EFilterOperator.Greater, "1")]))).Rows[0][0]);

        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => RowsAsync(new RowsRequest("awk", "many", Sort: "id` DESC, SLEEP(9) -- ")))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiException>(() => RowsAsync(new RowsRequest("awk", "many` WHERE 1 -- ")))).Status);
        Assert.Equal("shown", (await RowsAsync(new RowsRequest("awk", "v one"))).Rows.Count == 3 ? "shown" : "");

        async Task<long> CountAsync(string table, params RowFilter[] filters) => (await _viewer.CountAsync("c", new CountRequest("awk", table, [..filters]), default)).Rows;
    }

    [DockerFact]
    public async Task Objects_AndStructure()
    {
        ViewerServer server = await _viewer.GetServerAsync("c", default);
        Assert.StartsWith("8.0.", server.Version);
        Assert.Equal((50, 1000, 2), (server.PageSize, server.MaxRows, server.TimeoutSeconds));
        Assert.Equal("awk", server.Databases[0].Name);
        Assert.True(server.Databases[^1].IsSystem);

        ViewerObjects objects = await _viewer.GetObjectsAsync("c", "awk", default);
        Assert.Equal(["log", "many", "my", Odd, "parent", "t", "v one"], objects.Tables.Select(table => table.Name));
        Assert.Equal("the parents", objects.Tables.Single(table => table.Name == "parent").Comment);
        Assert.Equal((true, (long?)null), (objects.Tables[^1].IsView, objects.Tables[^1].Rows));
        Assert.Contains(new ViewerRoutine(ERoutineKind.Trigger, "trg", "AFTER INSERT on parent"), objects.Routines);
        Assert.Contains(objects.Routines, routine => routine is { Kind: ERoutineKind.Event, Name: "ev" });

        ViewerStructure structure = await _viewer.GetStructureAsync("c", "awk", Odd, default);
        Assert.Equal(["PRIMARY", "two", "u"], structure.Indexes.Select(index => index.Name));
        Assert.Equal(["select(10) DESC"], structure.Indexes[2].Columns);
        ViewerForeignKey key = Assert.Single(structure.ForeignKeys);
        Assert.Equal(("parent", "CASCADE"), (key.Table, key.OnDelete));
        Assert.StartsWith("CREATE TABLE `odd ``name`", structure.CreateSql);
        Assert.StartsWith("CREATE ", (await _viewer.GetStructureAsync("c", "awk", "v one", default)).CreateSql);
        foreach (ViewerRoutine routine in objects.Routines)
        {
            Assert.Contains(routine.Name, await _viewer.GetRoutineAsync("c", "awk", routine.Kind, routine.Name, default));
        }

        ChecksumResult one = await _viewer.ChecksumAsync("c", new ChecksumRequest("awk", Odd), default);
        ChecksumResult other = await _viewer.ChecksumAsync("d", new ChecksumRequest("awk", Odd), default);
        Assert.NotNull(one.Checksum);
        Assert.Equal(one.Checksum, other.Checksum);
    }

    // ---- what goes wrong

    [DockerFact]
    public async Task Errors_AreTheServersOwn()
    {
        Assert.Equal("ERROR 1054 (42S22): Unknown column 'nope' in 'field list'", (await Assert.ThrowsAsync<ApiException>(() => SqlAsync("SELECT nope FROM t"))).Message);
        ApiException refused = await Assert.ThrowsAsync<ApiException>(() => SqlAsync("SELECT 1", "wrong"));
        Assert.Equal(EProblem.Login, refused.Problem);
        Assert.Contains("ERROR 1045 (28000): Access denied", refused.Message);
        Assert.Contains("There is no container", (await Assert.ThrowsAsync<ApiException>(() => SqlAsync("SELECT 1", "gone"))).Message);
    }

    [DockerFact]
    public async Task ClosedConnections_AreReplaced_AndNoneStayBehind()
    {
        await SqlAsync("SELECT 1");
        await Task.Delay(300);
        await using MySqlConnection admin = await _server.AdminAsync();
        await using MySqlCommand list = admin.CreateCommand();
        list.CommandText = "SELECT GROUP_CONCAT(id) FROM information_schema.processlist WHERE user = 'root' AND id <> CONNECTION_ID()";
        foreach (string id in ((string)(await list.ExecuteScalarAsync())!).Split(','))
        {
            await MysqlServer.ExecuteAsync(admin, $"KILL {id}");
        }

        Assert.Single((await SqlAsync("SELECT 1")).Rows);
        await Task.Delay(300);
        await _sessions.DisposeAsync();
        await TestApp.WaitUntilAsync(() => list.ExecuteScalar() is DBNull);
        Assert.DoesNotContain("/dev/tcp", await MysqlServer.DockerAsync("top", _server.Container));
    }

    [DockerFact]
    public async Task Test_TriesTheValuesOfTheForm()
    {
        var form = new TargetForm("c", [], null, EMysqlMode.Container, null, _server.Container, null, 0, "awk", "root", null, false);
        IReadOnlyList<TargetCheck> checks = await _settings.TestAsync(new TestTargetRequest("c", form), default);
        Assert.True(checks.All(check => check.Ok), string.Join('\n', checks));
        Assert.Equal(["Browse", "Database", "Dump and restore"], checks.Select(check => check.Name));

        checks = await _settings.TestAsync(new TestTargetRequest("c", form with { Database = "nope", Password = "no" }), default);
        Assert.Contains("Access denied", checks[0].Message);
        checks = await _settings.TestAsync(new TestTargetRequest("c", form with { Database = "nope" }), default);
        Assert.False(checks.Single(check => check.Name == "Database").Ok);
    }
}
