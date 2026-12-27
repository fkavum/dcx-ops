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
        string docker = LogCommands.Remote(new LogSourceConfig { Type = ELogSourceType.Docker, Container = "a'; rm -rf /" }, NoRoot, 50);
        Assert.EndsWith(@"exec docker logs -f --tail 50 'a'\''; rm -rf /'", docker);

        string file = LogCommands.Remote(new LogSourceConfig { Type = ELogSourceType.File, Path = "/var/log/my app/*%DATE%.log" }, NoRoot, 50);
        Assert.EndsWith("exec tail -n 50 -F '/var/log/my app/'*$(date +%Y%m%d)'.log'", file);
    }

    [Theory]
    [InlineData("~/logs/a?.log", "~/'logs/a'?'.log'")]
    [InlineData("/x/$(reboot).log", "'/x/$(reboot).log'")]
    [InlineData("/x/%DATE%", "'/x/'$(date +%Y%m%d)")]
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
        var logs = new LogService(_app.Config, new TailService(_app.Runner), _app.Tools, new SshCommandBuilder(_app.Config));

        TailRequest file = logs.BuildTail(project, service, service.LogSources[0], 10);
        Assert.NotNull(file.Body);
        Assert.Null(file.Pipeline);

        ProcessSpec remote = Assert.Single(logs.BuildTail(project, service, service.LogSources[1], 10).Pipeline!.Stages);
        Assert.Equal("ssh", remote.Program);
        Assert.Contains("far", remote.Args);
        Assert.Contains("docker logs -f --tail 10", remote.Args[^1]);

        Assert.Throws<ApiException>(() => logs.BuildTail(project, service, service.LogSources[2], 10));
        Assert.Throws<ApiException>(() => logs.Open(new OpenLogRequest("p", "web", "nope")));
    }

    [Fact]
    public void Groups_FollowTheHost_AndShowWhatIsMissing()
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
        Assert.Equal(["local", "dev", "prod", "stage", "box", "nowhere"], full.Select(group => group.Name));
        Assert.Equal([null, "dev", "prod", null, "box", "nowhere"], full.Select(group => group.Host));
        Assert.Equal(["web/docker,db/file", "", "web/prod", "", "web/box", "db/lost"],
            full.Select(group => string.Join(",", group.Sources.Select(source => $"{source.Service}/{source.Source}"))));
        Assert.Contains("address is not set", full[1].Problem);
        Assert.Contains("not in the config", full[5].Problem);
        Assert.All(new[] { full[0], full[2], full[3], full[4] }, group => Assert.Null(group.Problem));

        IReadOnlyList<LogGroup> empty = groups.GetAll().Single(entry => entry.Project == "empty").Groups;
        Assert.Equal(["local", "dev", "prod"], empty.Select(group => group.Name)); // hosts of these names exist
        Assert.All(empty, group => Assert.Empty(group.Sources));
    }

    [Fact]
    public void Groups_WithoutHostsAndEnvironments_AreOnlyLocal_AndMissingSshIsAProblem()
    {
        _app.WriteConfig("""{ "projects": [ { "id": "p" } ] }""");
        var groups = new LogGroups(_app.Config, new SshCommandBuilder(_app.Config));
        Assert.Equal("local", Assert.Single(groups.GetAll()[0].Groups).Name);

        _app.WriteConfig($$"""
            { "ssh": { "dir": "{{_app.PathOf("no-ssh-here")}}" }, "hosts": [ { "name": "prod", "address": "prod.example", "user": "me" } ],
              "projects": [ { "id": "p", "environments": [ { "name": "dev" } ] } ] }
            """);
        IReadOnlyList<LogGroup> after = groups.GetAll()[0].Groups;
        Assert.Equal(["local", "dev", "prod"], after.Select(group => group.Name));
        Assert.Null(after[1].Host);
        Assert.Contains("not set up yet", after[2].Problem);
    }

    [Fact]
    public async Task RemoteFollower_EndsWhenItsSessionIsGone()
    {
        // The outer shell plays the ssh session: it dies and leaves the follower without its parent.
        string log = _app.PathOf("quiet.log");
        File.WriteAllText(log, "hello\n");
        string command = LogCommands.Remote(new LogSourceConfig { Type = ELogSourceType.File, Path = log }, NoRoot, 10);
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
