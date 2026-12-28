using System.IO.Compression;
using System.Text;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Mysql;
using Main.Features.S3;
using Main.Features.Ssh;

namespace Main.Tests;

public sealed class MysqlTests : IDisposable
{
    private const string Password = "p'w $1";

    private const string CompleteDump =
        """
        -- MySQL dump 10.13  Distrib 8.0.46
        DROP TABLE IF EXISTS `player`;
        CREATE TABLE `player` (
          `id` int NOT NULL
        );
        INSERT INTO `player` VALUES (1),(2);
        /*!50001 CREATE VIEW `v_player` AS SELECT
         1 AS `id`*/;
        -- Dump completed on 2026-12-27 10:00:00

        """;

    private readonly TestApp _app = new();
    private readonly SshCommandBuilder _ssh;
    private readonly MysqlCommands _commands;
    private readonly MysqlInspector _inspector;
    private readonly DumpStore _store;
    private readonly DumpBucket _bucket;
    private readonly DumpService _dumps;
    private readonly RestoreService _restores;

    public MysqlTests()
    {
        _ssh = new SshCommandBuilder(_app.Config);
        _commands = new MysqlCommands(_ssh);
        _inspector = new MysqlInspector(_app.Config, _commands, _app.Runner, _app.Tools, _ssh);
        _store = new DumpStore(_app.Paths);
        _bucket = new DumpBucket(new S3Storage(_app.Config), _store, _app.Jobs, _inspector);
        _dumps = new DumpService(_inspector, _commands, _store, _bucket, _app.Jobs);
        _restores = new RestoreService(_app.Config, _inspector, _commands, _store, _bucket, _dumps, _app.Jobs);
        WriteConfig();
    }

    public void Dispose() => _app.Dispose();

    // ---- command lines ----

    private const string DumpOptions =
        "--single-transaction --quick --triggers --hex-blob --no-tablespaces --default-character-set=utf8mb4 "
        + "--loose-set-gtid-purged=OFF --loose-column-statistics=0";

    private const string RestoreOptions = "--binary-mode --default-character-set=utf8mb4 --max-allowed-packet=1G --database=shop";
    private const string Direct = "--no-defaults --host=192.0.2.5 --port=3307 --protocol=TCP --user=root";
    private const string RemoteStart =
        "set -o pipefail; PATH=\"$PATH:/usr/local/mysql/bin:/opt/homebrew/opt/mysql-client/bin\"; IFS= read -r MYSQL_PWD; export MYSQL_PWD; ";

    [Theory]
    [InlineData("container-local", $"docker exec -e MYSQL_PWD db mysqldump --user=root {DumpOptions} --routines --events shop")]
    [InlineData("direct-local", $"mysqldump {Direct} {DumpOptions} --routines --events shop")]
    [InlineData("container-remote", $"{RemoteStart}docker exec -e MYSQL_PWD db mysqldump --user=root {DumpOptions} --routines --events shop | gzip -c")]
    [InlineData("direct-remote", $"{RemoteStart}mysqldump {Direct} {DumpOptions} --routines --events shop | gzip -c")]
    public void Dump_CommandLine(string target, string expected)
    {
        ProcessPipeline pipeline = _commands.Dump(_inspector.Get(target), "shop", [], false, "/dumps/x.sql.gz");

        Check(pipeline, target, expected);
        Assert.Equal("/dumps/x.sql.gz", pipeline.OutputFile);
        Assert.Equal(target.EndsWith("local"), pipeline.GzipOutput); // a remote host has zipped it already
    }

    [Theory]
    [InlineData("container-local", $"docker exec -i -e MYSQL_PWD db mysql --user=root {RestoreOptions}")]
    [InlineData("direct-local", $"mysql {Direct} {RestoreOptions}")]
    [InlineData("container-remote", $"{RemoteStart}gunzip -c | docker exec -i -e MYSQL_PWD db mysql --user=root {RestoreOptions}")]
    [InlineData("direct-remote", $"{RemoteStart}gunzip -c | mysql {Direct} {RestoreOptions}")]
    public void Restore_CommandLine(string target, string expected)
    {
        ProcessPipeline pipeline = _commands.Restore(_inspector.Get(target), "shop", "/dumps/x.sql.gz");

        Check(pipeline, target, expected);
        Assert.Equal("/dumps/x.sql.gz", pipeline.InputFile);
        Assert.Equal(target.EndsWith("local"), pipeline.GunzipInput);
    }

    [Fact]
    public void Dump_OfChosenTables_LeavesOutRoutines_AndSchemaOnlyLeavesOutData()
    {
        string line = _commands.Dump(_inspector.Get("container-local"), "shop", ["player", "order item"], true, "/x.sql.gz").Display;

        Assert.Contains("--no-data shop player 'order item'", line);
        Assert.DoesNotContain("--routines", line);
        Assert.DoesNotContain("--events", line);
    }

    /// <summary>The password reaches the program through the environment or the first input line, and shows up nowhere else.</summary>
    private void Check(ProcessPipeline pipeline, string target, string expected)
    {
        ProcessSpec stage = Assert.Single(pipeline.Stages);
        Assert.DoesNotContain(Password, pipeline.Display);
        Assert.All(stage.Args, arg => Assert.DoesNotContain("p'w", arg));
        if (target.EndsWith("local"))
        {
            Assert.Equal(expected, stage.Display);
            Assert.Equal(Password, stage.Env["MYSQL_PWD"]);
            Assert.Null(stage.StdinText);
        }
        else
        {
            Assert.Equal("ssh", stage.Program);
            Assert.Equal("far", stage.Args[^2]);
            Assert.Contains($"bash -c {Features.Ssh.Contracts.Shell.Quote(expected)}", stage.Args[^1]);
            Assert.Equal(Password + "\n", stage.StdinText);
            Assert.Empty(stage.Env);
        }
    }

    // ---- dumping, with stand-ins for docker and ssh ----

    [Theory]
    [InlineData("container-local")]
    [InlineData("container-remote")]
    public async Task Dump_IsStoredWithDetails(string target)
    {
        JobInfo job = await RunAsync(_dumps.Start(new DumpRequest(target)));

        Assert.True(job.State == ERunState.Succeeded, _app.OutputOf(job.Id) + job.Error);
        LocalDump dump = Assert.Single(_store.List());
        Assert.Matches($@"^mysql/db/shop/shop_{(target.EndsWith("local") ? "local" : "far")}_\d{{8}}_\d{{6}}Z\.sql\.gz$", dump.File);
        Assert.Equal((target, "db", target.EndsWith("local") ? "local" : "far"), (dump.Details!.Target, dump.Details.Server, dump.Details.Environment));
        Assert.Equal(["player"], dump.Details!.Tables);
        Assert.Equal(["v_player"], dump.Details.Views);
        Assert.Equal("8.0.46", dump.Details.ServerVersion);
        Assert.Equal(CompleteDump, Unzip(_store.PathOf(dump.File)));
        Assert.DoesNotContain("p'w", File.ReadAllText(Path.Combine(_app.Paths.JobsDir, job.Id, "job.json")) + _app.OutputOf(job.Id));
    }

    [Theory]
    [InlineData("container-local", "FAIL", "exit code 2")]
    [InlineData("container-remote", "FAIL", "exit code 2")] // not hidden by the gzip behind it
    [InlineData("container-local", "CUT", "cut off")] // exit code 0, but the end is missing
    [InlineData("container-remote", "CUT", "cut off")]
    public async Task Dump_ThatFails_FailsTheJob_AndLeavesNoFile(string target, string mode, string message)
    {
        File.WriteAllText(_app.PathOf("mode"), mode);

        JobInfo job = await RunAsync(_dumps.Start(new DumpRequest(target)));

        Assert.Equal(ERunState.Failed, job.State);
        Assert.Contains(message, job.Error);
        Assert.Empty(Directory.EnumerateFiles(_store.Root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Dump_RefusesBadNames_AndMissingTools()
    {
        foreach (string name in new[] { "a b", "-x", "x';--", "mysql", "../x", "shop\n" })
        {
            Assert.Throws<ApiException>(() => _dumps.Start(new DumpRequest("container-local", name)));
        }

        Assert.Throws<ApiException>(() => _dumps.Start(new DumpRequest("container-local", Tables: ["--result-file=x"])));
        ApiException missing = Assert.Throws<ApiException>(() => _dumps.Start(new DumpRequest("direct-local")));
        Assert.Contains("mysqldump and mysql not found", missing.Message);
        Assert.Contains("container", missing.Message);
        ApiException noBucket = Assert.Throws<ApiException>(() => _dumps.Start(new DumpRequest("container-local", Upload: true)));
        Assert.Contains("S3 is not set up", noBucket.Message);
    }

    // ---- restore ----

    [Theory]
    [InlineData("container-local")]
    [InlineData("container-remote")]
    public async Task Restore_SavesTheDestinationFirst_ThenSendsTheWholeFile(string target)
    {
        string file = AddDump("container-local/shop_20260101_000000.sql.gz", CompleteDump);

        JobInfo job = await RunAsync(_restores.Start(NewRestore(file) with { Target = target }));

        Assert.True(job.State == ERunState.Succeeded, _app.OutputOf(job.Id) + job.Error);
        Assert.Equal(CompleteDump, File.ReadAllText(_app.PathOf("restored")));
        Assert.True(Assert.Single(_store.List(), dump => dump.File != file).Details!.BeforeRestore);
        Assert.Contains("1 tables and views are replaced, 1 that are not in the dump stay", _app.OutputOf(job.Id));
        Assert.Equal(["dump", "restore"], File.ReadAllLines(_app.PathOf("calls")));
    }

    [Fact]
    public async Task Restore_WhenSavingTheDestinationFails_ChangesNothing()
    {
        string file = AddDump("x/shop.sql.gz", CompleteDump);
        File.WriteAllText(_app.PathOf("mode"), "FAIL");

        JobInfo job = await RunAsync(_restores.Start(NewRestore(file)));

        Assert.Equal(ERunState.Failed, job.State);
        Assert.False(File.Exists(_app.PathOf("restored")));
    }

    [Fact]
    public async Task Restore_ThatFails_FailsTheJob_AndSaysWhereTheOldContentIs()
    {
        string file = AddDump("x/shop.sql.gz", CompleteDump);
        File.WriteAllText(_app.PathOf("mode"), "FAIL-RESTORE");

        JobInfo job = await RunAsync(_restores.Start(NewRestore(file)));

        Assert.Equal(ERunState.Failed, job.State);
        Assert.Contains("only partly restored", job.Error);
        Assert.Contains("mysql/db/shop/shop_local_", job.Error);
    }

    [Fact]
    public async Task Restore_RefusesDamagedFiles_BeforeTouchingAnything()
    {
        string cut = AddDump("x/cut.sql.gz", CompleteDump[..^60]);
        string twoDatabases = AddDump("x/two.sql.gz", "USE `a`;\nUSE `b`;\n");
        string unclear = AddDump("x/unclear.sql.gz", "USE a; DROP TABLE x;\n");
        string broken = AddDump("x/broken.sql.gz", CompleteDump);
        string brokenPath = _store.PathOf(broken);
        byte[] bytes = File.ReadAllBytes(brokenPath);
        File.WriteAllBytes(brokenPath, bytes[..(bytes.Length / 2)]);

        foreach (string file in new[] { cut, twoDatabases, unclear, broken })
        {
            JobInfo job = await RunAsync(_restores.Start(NewRestore(file)));
            Assert.Equal(ERunState.Failed, job.State);
            Assert.Contains("Nothing was changed", job.Error);
        }

        Assert.False(File.Exists(_app.PathOf("calls")));
    }

    [Fact]
    public async Task Restore_OfADumpThatNamesItsDatabase_StaysInTheDestination()
    {
        string file = AddDump("x/shop.sql.gz",
            """
            -- MySQL dump 10.13
            /*!40000 DROP DATABASE IF EXISTS `live`*/;
            CREATE DATABASE /*!32312 IF NOT EXISTS*/ `live` /*!40100 DEFAULT CHARACTER SET utf8mb4 */ /*!80016 DEFAULT ENCRYPTION='N' */;
            USE `live`;
            CREATE TABLE `t` (
              `use` int
            );
            INSERT INTO `t` VALUES (1);
            SELECT * FROM t
            USE INDEX (x);
            ALTER DATABASE `live` CHARACTER SET latin1 COLLATE latin1_swedish_ci ;
            ALTER DATABASE `live` CHARACTER SET latin1 COLLATE latin1_bin ;;
            -- Dump completed

            """);

        JobInfo job = await RunAsync(_restores.Start(NewRestore(file)));

        Assert.True(job.State == ERunState.Succeeded, _app.OutputOf(job.Id) + job.Error);
        string restored = File.ReadAllText(_app.PathOf("restored"));
        Assert.DoesNotContain("live", restored);
        Assert.Contains("ALTER DATABASE `shop` CHARACTER SET", restored);
        Assert.Contains("USE INDEX (x);", restored);
        Assert.Contains("INSERT INTO `t` VALUES (1);", restored);
    }

    [Fact]
    public void Restore_Guards()
    {
        string file = AddDump("x/shop.sql.gz", CompleteDump);
        RestoreRequest request = NewRestore(file);

        Assert.Equal(400, Refused(request with { Confirm = "" }));
        Assert.Equal(400, Refused(request with { Confirm = "SHOP" }));
        Assert.Equal(400, Refused(request with { Database = "mysql", Confirm = "mysql" }));
        Assert.Equal(403, Refused(request with { Target = "locked" }));
        Assert.Equal(403, Refused(request with { Target = "locked", Database = "other", Confirm = "other" }));
        Assert.Equal(403, Refused(request with { Target = "alias-of-locked" })); // same server and database, not marked itself
        Assert.Equal(404, Refused(request with { Target = "nope" }));
        Assert.Equal(404, Refused(request with { File = "x/nope.sql.gz" }));
        foreach (string name in new[] { "../secret.sql", "/etc/x.sql", "x/../../y.sql.gz", "x\\y.sql", "x/shop.sql.gz.json", "" })
        {
            Assert.Equal(400, Refused(request with { File = name }));
        }

        Assert.Empty(_app.Jobs.List());

        int Refused(RestoreRequest refused) => Assert.Throws<ApiException>(() => _restores.Start(refused)).Status;
    }

    // ---- files and names ----

    [Fact]
    public void Inspect_HandlesLinesLongerThanItsBuffer()
    {
        string data = "INSERT INTO `t` VALUES ('" + new string('x', 3_000_000) + "');\n";
        string file = AddDump("x/long.sql.gz", "-- MySQL dump\nCREATE TABLE `a` (\n" + data + "CREATE TABLE `b` (\n" + data + "-- Dump completed\n");
        string copy = _app.PathOf("copy.sql.gz");

        SqlFileReport report = SqlFile.Inspect(_store.PathOf(file), _ => { }, default);
        SqlFile.Redirect(_store.PathOf(file), copy, "other", default);

        Assert.Null(report.Problem);
        Assert.Equal(["a", "b"], report.Tables);
        Assert.Equal(Unzip(_store.PathOf(file)), Unzip(copy));
        Assert.Equal(report.SqlSize, Unzip(copy).Length);
    }

    [Fact]
    public void Names()
    {
        var time = new DateTime(2026, 12, 31, 23, 59, 1, DateTimeKind.Utc);
        Assert.Equal("mysql/shop/orders_archive/orders_archive_prod_20261231_235901Z.sql.gz", MysqlNames.DumpName("shop", "orders_archive", "prod", time));
        Assert.Equal("mysql/shop/orders/orders_build_box_1_20261231_235901Z.sql.gz", MysqlNames.DumpName("shop", "orders", "build/box 1", time));
        Assert.Equal(MysqlNames.DumpName("shop", "orders", "dev", time), MysqlNames.DumpName("shop", "orders", "dev", time.ToLocalTime()));
        foreach (string server in new[] { "", "..", "a/b", ".x", "a b" })
        {
            Assert.Throws<ApiException>(() => MysqlNames.DumpName(server, "orders", "dev", time));
        }

        Assert.Equal(("shop", "my_db", "prod"), MysqlNames.OriginOf("mysql/shop/my_db/my_db_prod_20261231_235901Z_2.sql.gz"));
        Assert.Equal(("shop", "my_db", ""), MysqlNames.OriginOf("mysql/shop/my_db/by-hand.sql"));
        Assert.Null(MysqlNames.OriginOf("shop-local/my_db_20261231_235901.sql.gz"));
        Assert.Equal("my_db", MysqlNames.DatabaseOf("mysql/shop/my_db/my_db_prod_20261231_235901Z.sql.gz"));
        Assert.Equal("my_db", MysqlNames.DatabaseOf("t/my_db_20261231_235901.sql.gz"));
        Assert.Equal("my_db", MysqlNames.DatabaseOf("t/my_db_20261231_235901_2.sql.gz"));
        Assert.Equal("by-hand", MysqlNames.DatabaseOf("by-hand.sql"));
    }

    [Theory]
    [InlineData(null, EMysqlMode.Container, "shop-mysql-container", "", null, "shop")]
    [InlineData(null, EMysqlMode.Container, "shop-mysql", "", "prod", "shop")]
    [InlineData(null, EMysqlMode.Container, "db", "", null, "db")]
    [InlineData(null, EMysqlMode.Container, "mysql", "", null, "mysql")]
    [InlineData(null, EMysqlMode.Container, "mysql-container", "", null, "mysql")]
    [InlineData(null, EMysqlMode.Direct, null, "db.example.com", "prod", "db.example.com")]
    [InlineData(null, EMysqlMode.Direct, null, "127.0.0.1", "prod", "prod")]
    [InlineData(null, EMysqlMode.Direct, null, "localhost", null, "localhost")]
    [InlineData(" main ", EMysqlMode.Container, "shop-mysql-container", "", null, "main")]
    public void ServerName(string? configured, EMysqlMode mode, string? container, string address, string? host, string expected) =>
        Assert.Equal(expected, MysqlNames.ServerNameOf(configured, mode, container, address, host));

    /// <summary>The bucket is used for other things too.</summary>
    [Theory]
    [InlineData("other/x.sql.gz")]
    [InlineData("mysql/x.sql.gz")]
    [InlineData("mysqlx/a/b/c.sql.gz")]
    [InlineData("mysql/a/b/c/d.sql.gz")]
    [InlineData("mysql/../b/c.sql.gz")]
    [InlineData("container-local/shop_20260101_000000.sql.gz")]
    public async Task Bucket_OnlyOurFolder(string file)
    {
        _app.WriteConfig("""{ "s3": { "endpoint": "http://127.0.0.1:1", "bucket": "b", "accessKey": "a", "secretKey": "s" } }""");
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => _bucket.DeleteAsync(file, default))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => _bucket.DownloadAsync(new MemoryOutputWriter(), file, default))).Status);
        Assert.Equal(400, Assert.Throws<ApiException>(() => _bucket.StartUpload(file)).Status);
        Assert.Equal(400, Assert.Throws<ApiException>(() => _bucket.StartDownload(file)).Status);
    }

    [Fact]
    public void OldDumps_AreStillListed_WithTheirTarget()
    {
        string old = AddDump("container-local/shop_20260101_000000.sql.gz", CompleteDump);
        string prod = AddDump("mysql/live/shop/shop_local_20260101_000000Z.sql.gz", CompleteDump);
        Assert.Equal(2, _store.List().Count);
        Assert.Equal(new DumpOrigin("container-local", "db", "local"), _inspector.OriginOf(old, null));
        Assert.Equal(new DumpOrigin("locked", "live", "local"), _inspector.OriginOf(prod, null)); // the target whose database it is
        Assert.Equal(new DumpOrigin(null, "live", "prod"), _inspector.OriginOf("mysql/live/shop/shop_prod_20260101_000000Z.sql.gz", null));
    }

    [Theory]
    [InlineData("", "mysql/t/x.sql.gz", "mysql/t/x.sql.gz")]
    [InlineData("mysql-dumps/", "t/x.sql.gz", "mysql-dumps/t/x.sql.gz")]
    [InlineData("/a/b", "t/x.sql.gz", "a/b/t/x.sql.gz")]
    public void S3Key(string prefix, string name, string expected) => Assert.Equal(expected, S3Storage.KeyOf(prefix, name));

    [Theory]
    [InlineData("../x")]
    [InlineData("a//x")]
    [InlineData("")]
    public void S3Key_StaysBelowThePrefix(string name) => Assert.Throws<ApiException>(() => S3Storage.KeyOf("p", name));

    [Fact]
    public async Task Runner_SendsTheTextBeforeTheFile_AndReportsProgress()
    {
        string file = _app.PathOf("input");
        File.WriteAllText(file, "second\nthird\n");
        long read = 0;
        var output = new MemoryOutputWriter();
        var pipeline = new ProcessPipeline(TestApp.Bash("read -r first; echo \"[$first]\"; cat") with { StdinText = "one\n" })
        {
            InputFile = file, InputProgress = count => read = count,
        };

        Assert.Equal(0, await _app.Runner.RunAsync(pipeline, output, default));
        Assert.Equal("[one]\nsecond\nthird\n", output.ToString());
        Assert.Equal(13, read);
    }

    // ---- helpers ----

    private static RestoreRequest NewRestore(string file) => new(EDumpSource.Local, file, "container-local", "shop", "shop");

    private async Task<JobInfo> RunAsync(JobInfo job) => await _app.Jobs.WaitAsync(job.Id).WaitAsync(TimeSpan.FromSeconds(30));

    private string AddDump(string name, string sql)
    {
        string path = _store.PathOf(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new GZipStream(File.Create(path), CompressionLevel.Fastest);
        stream.Write(Encoding.UTF8.GetBytes(sql));
        return name;
    }

    private static string Unzip(string path)
    {
        using var reader = new StreamReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
        return reader.ReadToEnd();
    }

    [Theory]
    [InlineData("container-local")]
    [InlineData("container-remote")]
    public async Task StoppedContainer_IsNamed(string target)
    {
        File.WriteAllText(_app.PathOf("mode"), "DOWN");
        ApiException e = await Assert.ThrowsAsync<ApiException>(() => _inspector.DescribeAsync(_inspector.Get(target), default));
        Assert.Equal($"{target}: Container db is stopped on {(target == "container-remote" ? "far" : "this PC")}. Start it first.", e.Message);
        Assert.Equal(EProblem.Container, e.Problem);
    }

    /// <summary>"docker" answers like the MySQL tools in a container; "ssh" runs its last argument on this PC.</summary>
    private void WriteConfig()
    {
        File.WriteAllText(_app.PathOf("dump.sql"), CompleteDump);
        string docker = WriteTool("docker",
            $$"""
            cd '{{_app.Root}}'
            mode=$(cat mode 2>/dev/null)
            [ "$mode" != DOWN ] || { echo "Error response from daemon: container 0542af is not running" >&2; exit 1; }
            [ "$MYSQL_PWD" = "p'w \$1" ] || { echo "Access denied" >&2; exit 1; }
            case "$*" in
              *mysqldump*)
                echo dump >> calls
                if [ "$mode" = FAIL ]; then head -c 40 dump.sql; echo "mysqldump: Got error" >&2; exit 2; fi
                if [ "$mode" = CUT ]; then head -c 40 dump.sql; exit 0; fi
                cat dump.sql ;;
              *table_rows*)
                printf 'player\tBASE TABLE\t2\t16384\nold\tBASE TABLE\t0\t16384\n' ;;
              *--execute=*)
                printf 'version\t8.0.46\ndatabase\tshop\tutf8mb4\tutf8mb4_0900_ai_ci\t2\t0\t16384\n' ;;
              *)
                echo restore >> calls
                if [ "$mode" = FAIL-RESTORE ]; then echo "ERROR 1064 at line 3" >&2; exit 1; fi
                cat > restored ;;
            esac
            """);
        string ssh = WriteTool("ssh", "for last; do :; done; exec sh -c \"$last\"");
        _app.WriteConfig(
            $$"""
            {
              "hosts": [ { "name": "far", "kind": "remote", "address": "far.example.com", "user": "me" } ],
              "ssh": { "dir": "{{_app.FakeSshDir()}}" },
              "tools": { "docker": "{{docker}}", "ssh": "{{ssh}}", "mysqldump": "/nope", "mysql": "/nope" },
              "mysqlTargets": [
                { "name": "container-local", "mode": "container", "container": "db", "database": "shop", "password": "{{Password}}" },
                { "name": "container-remote", "mode": "container", "host": "far", "container": "db", "database": "shop", "password": "{{Password}}" },
                { "name": "direct-local", "mode": "direct", "address": "192.0.2.5", "port": 3307, "database": "shop", "password": "{{Password}}" },
                { "name": "direct-remote", "mode": "direct", "host": "far", "address": "192.0.2.5", "port": 3307, "database": "shop", "password": "{{Password}}" },
                { "name": "locked", "mode": "container", "container": "live", "database": "shop", "protected": true },
                { "name": "alias-of-locked", "mode": "container", "container": "live", "database": "other" }
              ]
            }
            """);
    }

    private string WriteTool(string name, string script)
    {
        string path = _app.PathOf(name);
        // The remote command calls "docker" by name, so the folder is put on the PATH there.
        File.WriteAllText(path, $"#!/usr/bin/env bash\nexport PATH='{_app.Root}':\"$PATH\"\n{script}\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }
}
