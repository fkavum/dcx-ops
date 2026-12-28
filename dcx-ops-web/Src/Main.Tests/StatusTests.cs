using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Mysql;
using Main.Features.Mysql.Viewer;
using Main.Features.S3;
using Main.Features.Services;
using Main.Features.Ssh;
using Main.Features.Status;

namespace Main.Tests;

public sealed class StatusTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    // ---- http and tcp ----

    [Theory]
    // status, expected, days left, certificate problem -> state
    [InlineData(200, null, 60, null, EStatusState.Online)]
    [InlineData(204, null, null, null, EStatusState.Online)]
    [InlineData(400, 400, 60, null, EStatusState.Online)]
    [InlineData(200, 400, 60, null, EStatusState.Degraded)]
    [InlineData(302, null, 60, null, EStatusState.Degraded)]
    [InlineData(404, null, 60, null, EStatusState.Degraded)]
    [InlineData(502, null, 60, null, EStatusState.Offline)]
    [InlineData(503, 503, 60, null, EStatusState.Online)]
    [InlineData(200, null, 14, null, EStatusState.Online)]
    [InlineData(200, null, 13, null, EStatusState.Degraded)]
    [InlineData(200, null, 300, "not trusted.", EStatusState.Offline)]
    public void Http_IsClassified(int status, int? expected, int? days, string? problem, EStatusState state)
    {
        StatusResult result = NetworkProbe.Classify(status, null, expected, days == null ? null : Now.AddDays(days.Value), problem, 12, Now);

        Assert.Equal((state, days, 12), (result.State, result.CertificateDays, result.LatencyMs));
        Assert.Contains(status.ToString(), result.Message);
    }

    [Theory]
    [InlineData(48, 2)]
    [InlineData(47.9, 1)]
    [InlineData(1, 0)]
    [InlineData(-1, -1)]
    public void CertificateDays_AreWholeDaysLeft(double hours, int days) => Assert.Equal(days, NetworkProbe.DaysLeft(Now.AddHours(hours), Now));

    [Theory]
    [InlineData(EEndpointKind.Http, null)]
    [InlineData(EEndpointKind.Http, "https://CHANGE_ME.example.com")]
    [InlineData(EEndpointKind.Http, "ftp://example.com")]
    [InlineData(EEndpointKind.Tcp, "example.com")]
    [InlineData(EEndpointKind.Tcp, "example.com:99999")]
    public async Task IncompleteEndpoint_IsNotConfigured(EEndpointKind kind, string? where) =>
        Assert.Equal(EStatusState.NotConfigured, (await NetworkProbe.CheckAsync(new EndpointConfig { Kind = kind, Url = where, Address = where }, default)).State);

    [Fact]
    public async Task RealSockets_OpenClosedAndHttp()
    {
        using var server = new FakeServer("HTTP/1.1 302 Found\r\nLocation: /login\r\nContent-Length: 0\r\n\r\n");
        int closed = FreePort();

        StatusResult open = await CheckAsync(new EndpointConfig { Kind = EEndpointKind.Tcp, Address = $"127.0.0.1:{server.Port}" });
        StatusResult refused = await CheckAsync(new EndpointConfig { Kind = EEndpointKind.Tcp, Address = $"127.0.0.1:{closed}" });
        StatusResult http = await CheckAsync(new EndpointConfig { Url = $"http://127.0.0.1:{server.Port}/health" });
        StatusResult httpRefused = await CheckAsync(new EndpointConfig { Url = $"http://127.0.0.1:{closed}/health" });

        Assert.Equal(EStatusState.Online, open.State);
        Assert.NotNull(open.LatencyMs);
        Assert.Equal(EStatusState.Offline, refused.State);
        Assert.Contains("refused", refused.Message);
        Assert.Equal(EStatusState.Degraded, http.State);
        Assert.Contains("302 to /login", http.Message); // not followed
        Assert.Equal(EStatusState.Offline, httpRefused.State);
        Assert.Contains("refused", httpRefused.Message);

        static Task<StatusResult> CheckAsync(EndpointConfig endpoint) => NetworkProbe.CheckAsync(endpoint, default);
    }

    [Fact]
    public async Task SilentServer_IsOfflineWithinTheTimeout()
    {
        using var server = new FakeServer(answer: null);
        var watch = Stopwatch.StartNew();

        StatusResult result = await NetworkProbe.CheckHttpAsync(new Uri($"http://127.0.0.1:{server.Port}/"), null, TimeSpan.FromMilliseconds(500), default);

        Assert.Equal(EStatusState.Offline, result.State);
        Assert.Contains("0.5 seconds", result.Message);
        Assert.InRange(watch.ElapsedMilliseconds, 400, 3000);
    }

    [Fact]
    public async Task BlackHoleAddress_IsOfflineWithinTheTimeout()
    {
        var watch = Stopwatch.StartNew();

        // 192.0.2.0/24 is reserved for documentation: packets go nowhere. Without a network the error comes at once.
        StatusResult result = await NetworkProbe.CheckTcpAsync("192.0.2.1", 22, TimeSpan.FromSeconds(1), default);

        Assert.Equal(EStatusState.Offline, result.State);
        Assert.InRange(watch.ElapsedMilliseconds, 0, 3000);
    }

    // ---- the board ----

    [Fact]
    public async Task DeadCheck_DoesNotDelayTheOthers_AndIsNotStartedTwice()
    {
        int starts = 0;
        var dead = new TaskCompletionSource<StatusResult>();
        List<StatusCheck> checks =
        [
            Check("dead", () => { Interlocked.Increment(ref starts); return dead.Task; }),
            ..Enumerable.Range(0, 50).Select(i => Check($"ok-{i}", () => Task.FromResult(new StatusResult(EStatusState.Online, "fine")))),
        ];
        using var board = new StatusBoard(() => checks);

        var watch = Stopwatch.StartNew();
        IReadOnlyList<StatusEntry> first = board.Check(new CheckRequest());
        Assert.InRange(watch.ElapsedMilliseconds, 0, 500);
        Assert.True(first.Single(entry => entry.Item.Id == "dead").Checking);

        await TestApp.WaitUntilAsync(() => board.GetAll().Count(entry => entry.Result?.State == EStatusState.Online) == 50);
        Assert.InRange(watch.ElapsedMilliseconds, 0, 2000);

        board.Check(new CheckRequest());
        dead.SetResult(new StatusResult(EStatusState.Offline, "gone"));
        await board.WaitAsync();
        Assert.Equal(1, starts);
        Assert.Equal("gone", board.GetAll()[0].Result!.Message);
    }

    [Fact]
    public async Task CheckThatHangsOrThrows_IsUnknown()
    {
        using var board = new StatusBoard(
            () => [Check("hangs", () => new TaskCompletionSource<StatusResult>().Task), Check("throws", () => throw new InvalidOperationException("oops"))],
            TimeSpan.FromMilliseconds(300));

        board.Check(new CheckRequest());
        await board.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.All(board.GetAll(), entry => Assert.Equal(EStatusState.Unknown, entry.Result!.State));
        Assert.Contains("0", board.GetAll()[0].Result!.Message);
        Assert.Contains("oops", board.GetAll()[1].Result!.Message);
    }

    [Fact]
    public async Task Check_CanBeLimited_ByIdProjectAndAge()
    {
        var runs = new List<string>();
        StatusCheck Counting(string id, string project) => StatusCheck.For(new StatusItem(id, EStatusGroup.Endpoint, id, "x") { Projects = [project] }, _ =>
        {
            lock (runs)
            {
                runs.Add(id);
            }

            return Task.FromResult(new StatusResult(EStatusState.Online, ""));
        });
        using var board = new StatusBoard(() => [Counting("a", "p"), Counting("b", "q")]);

        await RunAsync(new CheckRequest(Ids: ["a"]));
        await RunAsync(new CheckRequest(Project: "q"));
        await RunAsync(new CheckRequest(MaxAgeSeconds: 60));
        Assert.Equal(["a", "b"], runs);

        await RunAsync(new CheckRequest());
        Assert.Equal(4, runs.Count);

        async Task RunAsync(CheckRequest request)
        {
            board.Check(request);
            await board.WaitAsync();
        }
    }

    [Fact]
    public async Task ChangedTarget_ForgetsTheOldAnswer()
    {
        string target = "old";
        using var board = new StatusBoard(() => [StatusCheck.For(new StatusItem("a", EStatusGroup.Host, "a", target), _ => Task.FromResult(new StatusResult(EStatusState.Online, "")))]);
        board.Check(new CheckRequest());
        await board.WaitAsync();
        Assert.NotNull(board.GetAll()[0].Result);

        target = "new";

        Assert.Null(board.GetAll()[0].Result);
    }

    [Fact]
    public async Task RefusedLogin_IsNotTriedAgainByAutomaticChecks()
    {
        int runs = 0;
        StatusResult refused = SshProbe.Classify(new CapturedResult(255, "", "me@host: Permission denied (publickey).", false), new HostConfig { Name = "host" }, 1);
        using var board = new StatusBoard(() => [Check("host", () => { runs++; return Task.FromResult(refused); })]);

        foreach (CheckRequest request in new[] { new CheckRequest(), new CheckRequest(MaxAgeSeconds: 0), new CheckRequest(Ids: ["host"]) })
        {
            board.Check(request);
            await board.WaitAsync();
        }

        Assert.Equal(2, runs);
    }

    // ---- ssh, mysql, s3 ----

    [Theory]
    [InlineData(0, "", false, EStatusState.Online, null, "works")]
    [InlineData(1, "Hi me! You've successfully authenticated", true, EStatusState.Online, null, "Accepts")]
    [InlineData(255, "me@host: Permission denied (publickey).", false, EStatusState.Degraded, EProblem.KeyRefused, "does not have the app's public key")]
    [InlineData(255, "git@github.com: Permission denied (publickey).", true, EStatusState.Degraded, EProblem.KeyRefused, "Paste the key on its website")]
    [InlineData(255, "No ED25519 host key is known\nHost key verification failed.", false, EStatusState.Degraded, EProblem.HostNotTrusted, "not trusted yet")]
    [InlineData(255, "REMOTE HOST IDENTIFICATION HAS CHANGED!\nHost key verification failed.", false, EStatusState.Degraded, EProblem.HostKeyChanged, "another identity")]
    [InlineData(1, "", false, EStatusState.Degraded, EProblem.SshFailed, "no reason")]
    [InlineData(255, "ssh: connect to host 192.0.2.1 port 22: Operation timed out", false, EStatusState.Offline, EProblem.HostOffline, "timed out")]
    [InlineData(255, "ssh: Could not resolve hostname box.example.com: nodename nor servname provided", false, EStatusState.Offline, EProblem.HostOffline, "not known")]
    [InlineData(255, "ssh: Could not resolve hostname box: nodename nor servname provided", false, EStatusState.Degraded, EProblem.SshNotSetUp, "does not know this host")]
    [InlineData(255, "Connection closed by 192.0.2.1 port 22", false, EStatusState.Degraded, EProblem.SshFailed, "Connection closed")]
    public void SshLogin_IsClassified(int exitCode, string error, bool git, EStatusState state, EProblem? problem, string message)
    {
        StatusResult result = SshProbe.Classify(new CapturedResult(exitCode, "", error, false),
            new HostConfig { Name = "box", Address = "box.example.com", Kind = git ? EHostKind.Git : EHostKind.Remote }, 100);

        Assert.Equal((state, problem), (result.State, result.Problem));
        Assert.Contains(message, result.Message);
    }

    [Fact]
    public async Task SshHost_ClosedPort_NotSetUp_AndPlaceholder()
    {
        using var server = new FakeServer(answer: null);
        string sshDir = _app.PathOf("no-ssh-here");
        _app.WriteConfig($$"""
            { "ssh": { "dir": "{{sshDir}}" }, "hosts": [
              { "name": "open", "address": "127.0.0.1", "port": {{server.Port}}, "user": "me" },
              { "name": "git", "kind": "git", "address": "127.0.0.1", "port": {{server.Port}}, "user": "git" },
              { "name": "closed", "address": "127.0.0.1", "port": {{FreePort()}}, "user": "me" },
              { "name": "todo", "address": "CHANGE_ME", "user": "me" } ] }
            """);
        var probe = new SshProbe(_app.Config, new SshCommandBuilder(_app.Config), _app.Runner);
        List<StatusResult> results = [];
        foreach (HostConfig host in _app.Config.Current.Config.Hosts)
        {
            results.Add(await probe.CheckAsync(host, default));
        }

        Assert.Equal([EStatusState.Degraded, EStatusState.Degraded, EStatusState.Offline, EStatusState.NotConfigured], results.Select(result => result.State));
        Assert.All(results.Take(2), result => Assert.Contains("not set up yet", result.Message));
        Assert.False(Directory.Exists(sshDir)); // a check writes nothing
    }

    /// <summary>As after an import without keys: the ssh config is there, the key is not.</summary>
    [Fact]
    public async Task SshHost_WhoseKeyIsMissing_SaysSo_AlsoForAGitServer()
    {
        using var server = new FakeServer(answer: null);
        _app.WriteConfig($$"""
            { "ssh": { "dir": "{{_app.FakeSshDir()}}" }, "hosts": [
              { "name": "box", "address": "127.0.0.1", "port": {{server.Port}}, "user": "me", "key": "gone" },
              { "name": "git", "kind": "git", "address": "127.0.0.1", "port": {{server.Port}}, "user": "git", "key": "gone" } ] }
            """);
        var probe = new SshProbe(_app.Config, new SshCommandBuilder(_app.Config), _app.Runner);
        foreach (HostConfig host in _app.Config.Current.Config.Hosts)
        {
            StatusResult result = await probe.CheckAsync(host, default);
            Assert.Equal((EStatusState.Degraded, EProblem.SshNotSetUp), (result.State, result.Problem));
            Assert.Contains("its key \"gone\" does not exist", result.Message);
        }
    }

    [Fact]
    public void Ssh_GivesUpSooner() =>
        Assert.Equal(["-o", "ConnectTimeout=4", "-F", "x"], SshFailure.Quick(new ProcessSpec("ssh", "-F", "x")).Args);

    [Theory]
    [InlineData(0, "8.0.40\t1\n", "", false, EStatusState.Online, null, "MySQL 8.0.40")]
    [InlineData(0, "8.0.40\t0\n", "", false, EStatusState.Degraded, EProblem.Database, "no database \"shop\"")]
    [InlineData(1, "", "Error response from daemon: container 0a1b is not running", false, EStatusState.Offline, EProblem.Container, "db-1 is stopped on this PC")]
    [InlineData(1, "", "Error response from daemon: No such container: db-1", false, EStatusState.Offline, EProblem.Container, "no container db-1 on this PC")]
    [InlineData(1, "", "Cannot connect to the Docker daemon at unix:///x. Is the docker daemon running?", false, EStatusState.Offline, EProblem.Docker, "Docker is not running")]
    [InlineData(1, "", "permission denied while trying to connect to the Docker daemon socket", true, EStatusState.Offline, EProblem.Docker, "may not use Docker")]
    [InlineData(1, "", "Error response from daemon: Container 0a1b is restarting, wait until the container is running", true, EStatusState.Offline, EProblem.Container, "restarting on far")]
    [InlineData(1, "", "ERROR 1045 (28000): Access denied for user 'root'@'localhost'", false, EStatusState.Degraded, EProblem.Login, "refuses the login")]
    [InlineData(1, "", "ERROR 2002 (HY000): Can't connect to local MySQL server through socket", false, EStatusState.Offline, EProblem.Server, "may still be starting")]
    [InlineData(1, "", "ERROR 2003 (HY000): Can't connect to MySQL server on '127.0.0.1:3306' (61)", false, EStatusState.Offline, EProblem.Server, "Can't connect")]
    [InlineData(255, "", "me@host: Permission denied (publickey).", true, EStatusState.Degraded, EProblem.KeyRefused, "Host \"far\"")]
    [InlineData(127, "", "bash: line 1: docker: command not found", true, EStatusState.Offline, EProblem.Docker, "not installed on far")]
    [InlineData(127, "", "bash: line 1: mysql: command not found", true, EStatusState.NotConfigured, EProblem.Program, "missing on far")]
    public void Mysql_IsClassified(int exitCode, string output, string error, bool remote, EStatusState state, EProblem? problem, string message)
    {
        var target = new MysqlTargetConfig { Name = "db", Mode = EMysqlMode.Container, Container = "db-1", Host = remote ? "far" : null, Database = "shop" };
        var config = new AppConfig { Hosts = [new HostConfig { Name = "far", Address = "far.example.com", User = "me" }] };

        StatusResult result = MysqlProbe.Classify(new CapturedResult(exitCode, output, error, false), target, config, 7);

        Assert.Equal((state, problem), (result.State, result.Problem));
        Assert.Contains(message, result.Message);
    }

    [Theory]
    [InlineData("InvalidAccessKeyId", 403, EStatusState.Degraded)]
    [InlineData("NoSuchBucket", 404, EStatusState.Degraded)]
    [InlineData("InternalError", 500, EStatusState.Offline)]
    public void S3Error_IsClassified(string code, int status, EStatusState state) => Assert.Equal(state, S3Probe.Classify(code, status, "text", "b", 3).State);

    [Fact]
    public async Task S3_NotConfiguredAndOffline()
    {
        var s3 = new S3Config { Endpoint = $"http://127.0.0.1:{FreePort()}", Bucket = "CHANGE_ME", AccessKey = "a", SecretKey = "b" };
        Assert.Equal(EStatusState.NotConfigured, (await S3Probe.CheckAsync(null, default)).State);
        Assert.Equal(EStatusState.NotConfigured, (await S3Probe.CheckAsync(s3, default)).State);

        s3.Bucket = "b";
        Assert.Equal(EStatusState.Offline, (await S3Probe.CheckAsync(s3, default)).State);
    }

    // ---- a database, layer by layer ----

    /// <summary>"ssh" and "docker" are scripts that answer as the files next to them say, and count how often they are asked.</summary>
    [Fact]
    public async Task Database_NamesTheFirstLayerThatFails_AndAsksTheHostOnce()
    {
        using var server = new FakeServer(answer: null);
        string dir = _app.FakeSshDir();
        string docker = WriteTool("docker", "echo x >> docker-calls; cat docker-error >&2; cat docker-out; [ ! -s docker-error ]");
        string ssh = WriteTool("ssh", "echo x >> ssh-calls; if [ -s ssh-error ]; then cat ssh-error >&2; exit 255; fi; case \"$*\" in *docker*) exec bash docker ;; esac");
        void Say(string file, string text) => File.WriteAllText(_app.PathOf(file), text);
        void Write(string sshDir, string more = "") => _app.WriteConfig($$"""
            { "ssh": { "dir": "{{sshDir}}" }, "tools": { "ssh": "{{ssh}}", "docker": "{{docker}}" },
              "hosts": [ { "name": "far", "address": "127.0.0.1", "port": {{server.Port}}, "user": "me" }, { "name": "todo", "address": "CHANGE_ME", "user": "me" } ],
              "projects": [ { "id": "p", "databases": [ "here" ], "services": [ { "name": "db", "container": "c" } ] } ],
              "mysqlTargets": [
                { "name": "here", "mode": "container", "container": "c", "database": "shop" },
                { "name": "far-1", "mode": "container", "container": "c", "host": "far", "database": "shop" },
                { "name": "far-2", "mode": "container", "container": "c", "host": "far", "database": "shop" },
                { "name": "no-host", "mode": "container", "container": "c", "host": "todo", "database": "shop" },
                { "name": "no-address", "mode": "direct", "address": "CHANGE_ME", "database": "shop" } ] }
            """);
        Say("docker-error", "");
        Say("docker-out", "8.0.40\t1\n");
        Say("ssh-error", "");
        using var board = new StatusBoard(NewCatalog().GetChecks);

        Write(_app.PathOf("nothing-here"));
        Assert.Equal((EStatusState.NotConfigured, EProblem.SshNotSetUp), (await CheckAsync())["far-1"]);

        await NextAsync();
        Write(dir);
        Dictionary<string, (EStatusState, EProblem?)> states = await CheckAsync();
        Assert.Equal((EStatusState.Online, null), states["here"]);
        Assert.Equal((EStatusState.Online, null), states["far-1"]);
        Assert.Equal((EStatusState.NotConfigured, EProblem.HostConfig), states["no-host"]);
        Assert.Equal((EStatusState.NotConfigured, EProblem.TargetConfig), states["no-address"]);

        await NextAsync();
        Say("ssh-error", "me@far: Permission denied (publickey).");
        File.Delete(_app.PathOf("ssh-calls"));
        states = await CheckAsync();
        Assert.Equal((EStatusState.Degraded, EProblem.KeyRefused), states["far-1"]);
        Assert.Equal((EStatusState.Degraded, EProblem.KeyRefused), states["far-2"]);
        Assert.Single(File.ReadAllLines(_app.PathOf("ssh-calls"))); // two databases, one refused login

        await NextAsync();
        Say("ssh-error", "");
        Say("docker-error", "Error response from daemon: container 0a1b is not running");
        states = await CheckAsync();
        Assert.Equal((EStatusState.Offline, EProblem.Container), states["here"]);
        Assert.Equal((EStatusState.Offline, EProblem.Container), states["far-2"]);

        Dictionary<string, StatusItem> items = board.GetAll().ToDictionary(entry => entry.Item.Title, entry => entry.Item);
        Assert.Equal((null, "p"), (items["here"].Host, items["here"].ServiceProject));
        Assert.Equal(("far", null), (items["far-1"].Host, items["far-1"].ServiceProject));

        // A login of the host is shared for a second.
        static Task NextAsync() => Task.Delay(1100);

        async Task<Dictionary<string, (EStatusState, EProblem?)>> CheckAsync()
        {
            board.Check(new CheckRequest(Ids: ["mysql/here", "mysql/far-1", "mysql/far-2", "mysql/no-host", "mysql/no-address"]));
            await board.WaitAsync();
            return board.GetAll().Where(entry => entry.Item.Group == EStatusGroup.Database).ToDictionary(entry => entry.Item.Title, entry => (entry.Result!.State, entry.Result.Problem));
        }
    }

    private string WriteTool(string name, string script)
    {
        string path = _app.PathOf(name);
        File.WriteAllText(path, $"#!/usr/bin/env bash\ncd '{_app.Root}'\n{script}\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    // ---- this PC ----

    [Theory]
    [InlineData(EServiceState.Running, EServiceOrigin.Docker, "Up 2 weeks", true, null, EStatusState.Online)]
    [InlineData(EServiceState.Running, EServiceOrigin.Docker, "Up 2 weeks (unhealthy)", true, null, EStatusState.Degraded)]
    [InlineData(EServiceState.Running, EServiceOrigin.Docker, "Up 2 weeks", false, null, EStatusState.Degraded)]
    [InlineData(EServiceState.Running, EServiceOrigin.Outside, null, true, null, EStatusState.Online)]
    [InlineData(EServiceState.Starting, null, null, false, null, EStatusState.Degraded)]
    [InlineData(EServiceState.Stopped, null, "Exited (0) 2 hours ago", false, null, EStatusState.Offline)]
    [InlineData(EServiceState.Stopped, null, null, false, "Docker does not answer.", EStatusState.Offline)]
    public void Service_IsClassified(EServiceState state, EServiceOrigin? origin, string? detail, bool listening, string? dockerError, EStatusState expected)
    {
        var service = new ServiceStatus("web", state, origin) { Container = "web-1", Detail = detail, Ports = [new PortStatus(80, listening)] };

        Assert.Equal(expected, LocalProbe.Classify(service, dockerError).State);
    }

    [Theory]
    [InlineData("mysql", false, false, EStatusState.NotConfigured)]
    [InlineData("mysql", false, true, EStatusState.Offline)]
    [InlineData("ssh", false, false, EStatusState.Offline)]
    [InlineData("ssh", true, false, EStatusState.Online)]
    public void MissingTool_CountsWhenItIsNeeded(string name, bool found, bool needsMysql, EStatusState state) =>
        Assert.Equal(state, LocalProbe.Classify(new ToolInfo(name, found, null, null, "", "hint"), needsMysql).State);

    [Fact]
    public async Task Catalog_ListsEverything_AndLeavesAloneWhatIsNotDeployed()
    {
        _app.WriteConfig("""
            { "hosts": [ { "name": "local", "kind": "local" }, { "name": "far", "address": "CHANGE_ME", "user": "me" } ],
              "mysqlTargets": [ { "name": "db", "mode": "container", "container": "c", "host": "far" } ],
              "projects": [ { "id": "p", "name": "P", "databases": ["db"], "services": [ { "name": "web" } ],
                "environments": [ { "name": "prod", "deployed": false, "endpoints": [ { "name": "api", "kind": "http", "url": "http://127.0.0.1:1/" } ] } ] } ] }
            """);
        using var board = new StatusBoard(NewCatalog().GetChecks);

        board.Check(new CheckRequest(Project: "p"));
        await board.WaitAsync();

        Dictionary<string, StatusEntry> entries = board.GetAll().ToDictionary(entry => entry.Item.Id);
        Assert.Superset(new HashSet<string> { "host/far", "s3", "docker", "tool/ssh" }, entries.Keys.ToHashSet());
        Assert.Contains("Not deployed", entries["endpoint/p/prod/api"].Result!.Message);
        Assert.Equal(EStatusState.NotConfigured, entries["mysql/db"].Result!.State);
        Assert.Equal(["p"], entries["host/far"].Item.Projects);
        Assert.NotNull(entries["service/p/web"].Result);
        Assert.Null(entries["s3"].Result); // not in the config, so no project uses it
    }

    [Fact]
    public void Catalog_TellsWhichProjectsAnItemBelongsTo()
    {
        _app.WriteConfig("""
            { "hosts": [ { "name": "logs", "address": "CHANGE_ME" }, { "name": "scripts", "address": "CHANGE_ME" }, { "name": "data", "address": "CHANGE_ME" }, { "name": "unused", "address": "CHANGE_ME" } ],
              "s3": { "endpoint": "https://s3.example", "bucket": "b" },
              "mysqlTargets": [ { "name": "a-db", "host": "data" }, { "name": "b-db" }, { "name": "nobody" } ],
              "projects": [
                { "id": "a", "databases": ["a-db"], "services": [ { "name": "web", "logSources": [ { "name": "x", "host": "logs", "container": "c" } ] } ],
                  "environments": [ { "name": "prod", "endpoints": [ { "name": "api" } ] }, { "name": "dev", "deployed": false, "endpoints": [ { "name": "api" } ] } ] },
                { "id": "b", "databases": ["b-db"], "scripts": [ { "id": "s", "path": "s.sh", "host": "scripts" } ] },
                { "id": "c", "services": [ { "name": "web" } ] } ] }
            """);
        List<StatusItem> items = NewCatalog().GetChecks().SelectMany(check => check.Items).ToList();

        Assert.Equal(["endpoint/a/dev/api", "endpoint/a/prod/api", "host/logs", "host/data", "mysql/a-db", "s3", "service/a/web"], Of("a"));
        Assert.Equal(["host/scripts", "mysql/b-db", "s3"], Of("b"));
        Assert.Equal(["service/c/web"], Of("c"));

        IEnumerable<string> Of(string project) => items.Where(item => item.Projects.Contains(project)).Select(item => item.Id);
    }

    private StatusCatalog NewCatalog()
    {
        var ssh = new SshCommandBuilder(_app.Config);
        var commands = new MysqlCommands(ssh);
        var inspector = new MysqlInspector(_app.Config, commands, _app.Runner, _app.Tools, ssh);
        var hosts = new SshProbe(_app.Config, ssh, _app.Runner);
        return new StatusCatalog(
            _app.Config,
            hosts,
            new MysqlProbe(_app.Config, hosts, commands, inspector, new MysqlSessions(_app.Config, ssh, _app.Runner), _app.Runner),
            new LocalProbe(_app.Config, _app.Tools, KnownTools.All, _app.Runner, _app.NewServiceManager()),
            inspector);
    }

    private static StatusCheck Check(string id, Func<Task<StatusResult>> run) => StatusCheck.For(new StatusItem(id, EStatusGroup.Endpoint, id, id), _ => run());

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>Accepts everybody, and sends the same answer or nothing at all.</summary>
    private sealed class FakeServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _clients = []; // a forgotten one would be closed by the garbage collector

        public FakeServer(string? answer)
        {
            _listener.Start();
            _ = AcceptAsync(answer);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public void Dispose()
        {
            _listener.Stop();
            _clients.ForEach(client => client.Dispose());
        }

        private async Task AcceptAsync(string? answer)
        {
            try
            {
                while (true)
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync();
                    _clients.Add(client);
                    if (answer != null)
                    {
                        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(answer));
                    }
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or IOException)
            {
                // stopped
            }
        }
    }
}
