using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Logs;
using Main.Features.Ssh;

namespace Main.Tests;

public sealed class LogsTests : IDisposable
{
    private readonly TestApp _app = new();

    private static readonly ConfigPaths NoRoot = new(null, null, IsRemote: true);

    public void Dispose() => _app.Dispose();

    [Fact]
    public void LocalDocker_RunsDockerDirectly()
    {
        ProcessSpec spec = LogCommands.LocalDocker("my-web", 200);

        Assert.Equal("docker", spec.Program);
        Assert.Equal(["logs", "-f", "--tail", "200", "my-web"], spec.Args);
    }

    [Fact]
    public void Remote_QuotesWhatComesFromTheConfig()
    {
        string docker = LogCommands.Remote(new LogSourceConfig { Type = ELogSourceType.Docker, Container = "a'; rm -rf /" }, "a'; rm -rf /", NoRoot, 50);
        Assert.EndsWith(@"exec docker logs -f --tail 50 'a'\''; rm -rf /'", docker);

        string file = LogCommands.Remote(new LogSourceConfig { Type = ELogSourceType.File, Path = "/var/log/my app/*%DATE%.log" }, null, NoRoot, 50);
        Assert.EndsWith("exec tail -n 50 -F '/var/log/my app/'*$(date +%Y%m%d)'.log'", file);
    }

    [Theory]
    [InlineData("~/logs/a?.log", "~/'logs/a'?'.log'")]
    [InlineData("/x/$(reboot).log", "'/x/$(reboot).log'")]
    [InlineData("/x/%DATE%", "'/x/'$(date +%Y%m%d)")]
    [InlineData("/x/%DATE:yyyy-MM-dd%/a_%DATE:yyMMdd%.log", "'/x/'$(date +%Y-%m-%d)'/a_'$(date +%y%m%d)'.log'")]
    [InlineData("/x/100%.log", "'/x/100%.log'")]
    public void QuotePattern_ExpandsOnlyGlobsHomeAndDate(string path, string expected) => Assert.Equal(expected, LogCommands.QuotePattern(path));

    [Fact]
    public void LocalPattern_FillsInDateAndRoot()
    {
        string root = Path.GetTempPath();
        Assert.Equal(Path.GetFullPath("logs/*20260102.log", root), LogCommands.LocalPattern("logs/*%DATE%.log", new ConfigPaths(root, root, IsRemote: false), new DateTime(2026, 1, 2)));
    }

    [Fact]
    public void BuildTail_PicksTheWayByHostAndType()
    {
        _app.WriteConfig($$"""
            {
              "ssh": { "dir": "{{_app.FakeSshDir()}}" },
              "hosts": [ { "name": "pc", "kind": "local" }, { "name": "far", "kind": "remote", "address": "far.example", "user": "me" } ],
              "projects": [ { "id": "p", "name": "P", "rootPath": "/tmp", "services": [ { "name": "web", "logSources": [
                { "name": "file", "type": "file", "host": "pc", "path": "x.log" },
                { "name": "far", "type": "docker", "host": "far", "container": "web-1" },
                { "name": "empty", "type": "docker" } ] } ] } ]
            }
            """);
        ProjectConfig project = _app.Config.Current.Config.Projects[0];
        ServiceConfig service = project.Services[0];
        // The hosts of the sources have become environments.
        Assert.Equal([("local", null), ("far", "far")], project.Environments.Select(environment => (environment.Name, environment.Host)));
        LogService logs = NewLogs();

        TailRequest file = logs.BuildTail(project, service, project.Environments[0], service.Local.LogSources[0], 10);
        Assert.NotNull(file.Body);
        Assert.Null(file.Pipeline);

        ProcessSpec remote = Assert.Single(logs.BuildTail(project, service, project.Environments[1], service.In("far")!.LogSources[0], 10).Pipeline!.Stages);
        Assert.Equal("ssh", remote.Program);
        Assert.Contains("far", remote.Args);
        Assert.Contains("docker logs -f --tail 10", remote.Args[^1]);

        Assert.Throws<ApiException>(() => logs.BuildTail(project, service, project.Environments[0], service.Local.LogSources[1], 10));
        Assert.Throws<ApiException>(() => logs.Open(new OpenLogRequest("p", "web", null, "nope")));
    }

    private LogService NewLogs() => new(_app.Config, new TailService(_app.Runner), _app.Tools, new SshCommandBuilder(_app.Config), _app.Runner);

    [Fact]
    public void Groups_AreTheEnvironments_AndShowWhatIsMissing()
    {
        _app.WriteConfig($$"""
            {
              "ssh": { "dir": "{{_app.FakeSshDir()}}" },
              "hosts": [ { "name": "pc", "kind": "local" }, { "name": "box", "address": "box.example", "user": "me" }, { "name": "unused", "address": "u.example", "user": "me" },
                { "name": "prod", "address": "prod.example", "user": "me" }, { "name": "dev", "address": "CHANGE_ME", "user": "me" } ],
              "projects": [
                { "id": "full", "environments": [ { "name": "Prod" }, { "name": "stage" } ], "services": [
                  { "name": "web", "logSources": [ { "name": "docker", "container": "w" }, { "name": "prod", "host": "prod", "container": "w" }, { "name": "box", "host": "box", "container": "w" } ] },
                  { "name": "db", "logSources": [ { "name": "file", "type": "file", "host": "pc", "path": "x.log" }, { "name": "lost", "host": "nowhere", "container": "d" } ] } ] },
                { "id": "empty" } ]
            }
            """);
        var groups = new LogGroups(_app.Config, new SshCommandBuilder(_app.Config));

        IReadOnlyList<LogGroup> full = groups.GetAll().Single(entry => entry.Project == "full").Groups;
        Assert.Equal(["local", "stage", "Prod", "box", "nowhere"], full.Select(group => group.Name));
        Assert.Equal([null, null, "prod", "box", "nowhere"], full.Select(group => group.Host));
        Assert.Equal([true, false, false, false, false], full.Select(group => group.IsThisPc));
        Assert.Equal([EEnvironmentKind.Local, EEnvironmentKind.Staging, EEnvironmentKind.Production, EEnvironmentKind.Other, EEnvironmentKind.Other], full.Select(group => group.Kind));
        Assert.Equal(["web/docker,db/file", "", "web/prod", "web/box", "db/lost"],
            full.Select(group => string.Join(",", group.Sources.Select(source => $"{source.Service}/{source.Source}"))));
        Assert.Contains("not in the config", full[4].Problem);
        Assert.All(full.Take(4), group => Assert.Null(group.Problem));

        IReadOnlyList<LogGroup> empty = groups.GetAll().Single(entry => entry.Project == "empty").Groups;
        Assert.Equal("local", Assert.Single(empty).Name);
    }

    [Fact]
    public void Groups_TwoEnvironmentsOnOneHost_AndMissingSshIsAProblem()
    {
        _app.WriteConfig($$"""
            { "ssh": { "dir": "{{_app.PathOf("no-ssh-here")}}" }, "hosts": [ { "name": "server", "address": "server.example", "user": "me" } ], "projects": [ { "id": "p" } ] }
            """);
        _app.WriteProject("p", """
            { "id": "p", "environments": [ { "name": "live", "kind": "production", "host": "server" }, { "name": "test", "host": "server" }, { "name": "here", "host": "local" } ],
              "services": [ { "name": "web", "environments": [
                { "environment": "live", "container": "web-live", "logSources": [ { "name": "docker" } ] },
                { "environment": "test", "container": "web-test", "logSources": [ { "name": "docker" } ] },
                { "environment": "here", "container": "web-here", "logSources": [ { "name": "docker" } ] } ] } ] }
            """);
        Assert.Empty(_app.Config.Current.Warnings);
        IReadOnlyList<LogGroup> all = new LogGroups(_app.Config, new SshCommandBuilder(_app.Config)).GetAll()[0].Groups;
        Assert.Equal(["local", "live", "test", "here"], all.Select(group => group.Name));
        Assert.Equal([null, "server", "server", null], all.Select(group => group.Host));
        Assert.Contains("not set up yet", all[1].Problem);

        // Same host, same source name: the container is that of the service there.
        ProjectConfig project = _app.Config.Current.Config.Projects[0];
        ServiceConfig web = project.Services[0];
        Assert.Contains("web-here", NewLogs().BuildTail(project, web, project.FindEnvironment("here")!, web.In("here")!.LogSources[0], 5).Pipeline!.Stages[0].Args);
        _app.WriteConfig(File.ReadAllText(_app.Paths.ConfigFile).Replace(_app.PathOf("no-ssh-here"), _app.FakeSshDir()));
        Assert.Contains("web-test", NewLogs().BuildTail(project, web, project.FindEnvironment("test")!, web.In("test")!.LogSources[0], 5).Pipeline!.Stages[0].Args[^1]);
    }

    [Fact]
    public async Task Test_SaysWhetherTheFileIsThere_AndShowsItsEnd()
    {
        Directory.CreateDirectory(_app.PathOf("logs"));
        _app.WriteConfig($$"""{ "projectsRoot": "{{_app.Root}}", "projects": [ { "id": "p" } ] }""");
        _app.WriteProject("p", """{ "id": "p", "rootPath": "." }""");
        LogService logs = NewLogs();
        var source = new LogSourceConfig { Name = "new", Type = ELogSourceType.File, Path = "logs/*%DATE:yyyy-MM-dd%.log" };

        LogTest missing = await logs.TestAsync(new TestLogRequest("p", null, source), default);
        Assert.False(missing.Ok);
        Assert.Contains($"{DateTime.Now:yyyy-MM-dd}.log on this PC", missing.Where);

        File.WriteAllText(_app.PathOf($"logs/a-{DateTime.Now:yyyy-MM-dd}.log"), "1\n2\n3\n");
        LogTest found = await logs.TestAsync(new TestLogRequest("p", "local", source, Lines: 2), default);
        Assert.True(found.Ok, found.Message);
        Assert.Equal(["2", "3"], found.Lines);
        Assert.Single(found.Files);

        LogTest bad = await logs.TestAsync(new TestLogRequest("p", null, new LogSourceConfig { Type = ELogSourceType.File, Path = "%DATE:hh%" }), default);
        Assert.Contains("a date may only hold", bad.Message);
    }

    [Fact]
    public async Task RemoteLookAndNewest_AreBashThatWorks()
    {
        Directory.CreateDirectory(_app.PathOf("my logs"));
        string old = _app.PathOf("my logs/a.log"), young = _app.PathOf("my logs/b.log");
        File.WriteAllText(old, "ancient\n");
        File.WriteAllText(young, "1\n2\n3\n");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-1));
        var source = new LogSourceConfig { Type = ELogSourceType.File, Path = _app.PathOf("my logs/*.log"), NewestOnly = true };

        CapturedResult look = await _app.Runner.CaptureAsync(TestApp.Bash(LogCommands.RemoteLook(source, null, NoRoot, 2)), TimeSpan.FromSeconds(10));
        Assert.Equal($"@file {old}\n@file {young}\n2\n3\n", look.StdOut);
        CapturedResult follow = await _app.Runner.CaptureAsync(TestApp.Bash("bash -c \"$1\" & sleep 2; kill $!; wait", LogCommands.Remote(source, null, NoRoot, 1)), TimeSpan.FromSeconds(20));
        Assert.Contains("b.log <==\n3\n", follow.StdOut);
        Assert.DoesNotContain("ancient", follow.StdOut);
    }

    [Fact]
    public async Task Follower_NewestOnly_LeavesTheOlderFiles_AndRepeatsNothing()
    {
        Directory.CreateDirectory(_app.PathOf("logs"));
        string a = _app.PathOf("logs/a.log"), b = _app.PathOf("logs/b.log");
        File.WriteAllText(a, "a1\n");
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddHours(-1));
        File.WriteAllText(b, "b1\n");
        var output = new MemoryOutputWriter();
        using var stop = new CancellationTokenSource();
        Task run = new FileFollower(() => _app.PathOf("logs/*.log"), 5, newestOnly: true) { Interval = TimeSpan.FromMilliseconds(20) }.RunAsync(output, stop.Token);
        await TestApp.WaitUntilAsync(() => output.ToString().Contains("b1"));
        Assert.DoesNotContain("a1", output.ToString());

        File.AppendAllText(a, "a2\n");
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddSeconds(5));
        await TestApp.WaitUntilAsync(() => output.ToString().Contains("a2"));
        File.AppendAllText(b, "b2\n");
        File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddSeconds(10));
        await TestApp.WaitUntilAsync(() => output.ToString().Contains("b2"));
        Assert.Equal(1, output.ToString().Split("b1").Length - 1);

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    [Fact]
    public async Task RemoteFollower_EndsWhenItsSessionIsGone()
    {
        // The outer shell plays the ssh session: it dies and leaves the follower without its parent.
        string log = _app.PathOf("quiet.log");
        File.WriteAllText(log, "hello\n");
        string command = LogCommands.Remote(new LogSourceConfig { Type = ELogSourceType.File, Path = log }, null, NoRoot, 10);
        CapturedResult result = await _app.Runner.CaptureAsync(
            TestApp.Bash("""bash -c "$1; exit" >"$2" 2>&1 & echo $!; sleep 1""", command, _app.PathOf("out")), TimeSpan.FromSeconds(10));
        int pid = int.Parse(result.StdOut);

        Assert.Equal("hello\n", File.ReadAllText(_app.PathOf("out")));
        Assert.True(IsAlive());
        await TestApp.WaitUntilAsync(() => !IsAlive());

        bool IsAlive() => _app.Runner.CaptureAsync(TestApp.Bash("kill -0 $1", pid.ToString()), TimeSpan.FromSeconds(5)).GetAwaiter().GetResult().Succeeded;
    }

    [Theory]
    [InlineData("", 5, "")]
    [InlineData("a\nb\nc\n", 2, "b\nc\n")]
    [InlineData("a\nb\nc", 2, "b\nc")]
    [InlineData("a\nb\n", 5, "a\nb\n")]
    [InlineData("a\nb\n", 0, "")]
    public void FindLastLines_CountsLines(string content, int lines, string expected)
    {
        File.WriteAllText(_app.PathOf("f"), content);
        Assert.Equal(expected, content[(int)FileFollower.FindLastLines(_app.PathOf("f"), lines)..]);
    }

    [Fact]
    public void FindLastLines_ReadsBackOverSeveralBlocks()
    {
        string content = string.Concat(Enumerable.Range(0, 30_000).Select(i => $"line {i}\n"));
        File.WriteAllText(_app.PathOf("f"), content);
        Assert.StartsWith("line 10000\n", content[(int)FileFollower.FindLastLines(_app.PathOf("f"), 20_000)..]);
    }

    [Fact]
    public async Task Follower_WaitsForTheFile_ThenFollowsAppendTruncateAndNewFiles()
    {
        Directory.CreateDirectory(_app.PathOf("logs/web"));
        string pattern = _app.PathOf("logs/*/*.log");
        var output = new MemoryOutputWriter();
        using var stop = new CancellationTokenSource();
        Task run = new FileFollower(() => pattern, 1) { Interval = TimeSpan.FromMilliseconds(20) }.RunAsync(output, stop.Token);

        await SeesAsync("waiting");
        string a = _app.PathOf("logs/web/a.log");
        File.WriteAllText(a, "one\n");
        await SeesAsync("one\n");
        File.AppendAllText(a, "two\n");
        await SeesAsync("one\ntwo\n");
        File.WriteAllText(a, "3\n");
        await SeesAsync("two\n3\n");
        File.WriteAllText(_app.PathOf("logs/web/b.log"), "other\nfile\n");
        await SeesAsync("b.log <==\u001b[0m\nother\nfile\n");

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Task SeesAsync(string text) => TestApp.WaitUntilAsync(() => output.ToString().Contains(text));
    }

    [Fact]
    public async Task Follower_GoesOnWithTheNextDaysFile()
    {
        string pattern = _app.PathOf("day1.log");
        File.WriteAllText(pattern, "not wanted\nlast of day 1\n");
        var output = new MemoryOutputWriter();
        using var stop = new CancellationTokenSource();
        Task run = new FileFollower(() => pattern, 1) { Interval = TimeSpan.FromMilliseconds(20) }.RunAsync(output, stop.Token);
        await TestApp.WaitUntilAsync(() => output.ToString().Contains("last of day 1"));

        pattern = _app.PathOf("day2.log");
        File.WriteAllText(pattern, "first of day 2\n");
        await TestApp.WaitUntilAsync(() => output.ToString().Contains("first of day 2"));

        Assert.DoesNotContain("not wanted", output.ToString());
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }
}
