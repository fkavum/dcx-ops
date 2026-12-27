using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Services;

namespace Main.Tests;

public sealed class ServicesTests : IDisposable
{
    private const string DockerPane = """
        #!/usr/bin/env bash
        # generated
        . /tools/.run/env.sh
        trap 'trap - HUP TERM; kill 0' HUP TERM
        trap ':' INT
        echo "───── web ─────"
        "$GM_WAIT" mysql 127.0.0.1 20010 || true
        cd '/app/Docker'
        COMPOSE_MENU=false docker compose --env-file '.env.local' up --build
        __st=$?
        echo
        exec bash -i
        """;

    private readonly TestApp _app = new();
    private readonly ServiceManager _services;

    public ServicesTests() => _services = new ServiceManager(_app.Config, _app.Jobs, _app.Runner, _app.Tools);

    public void Dispose()
    {
        _app.Jobs.StopAsync(default).GetAwaiter().GetResult();
        _app.Dispose();
    }

    [Fact]
    public void DockerPane_IsDetached_AndLosesItsTerminalParts()
    {
        string script = LauncherPanes.ToJobScript(DockerPane, windows: false);

        Assert.DoesNotContain("trap", script);
        Assert.DoesNotContain("exec bash", script);
        Assert.Contains("\"$GM_WAIT\" mysql 127.0.0.1 20010 || true\ncd '/app/Docker'\n", script);
        const string compose = "COMPOSE_MENU=false docker compose --env-file '.env.local'";
        Assert.Equal($"{compose} up --build -d && {compose} logs -f --tail 200", LauncherPanes.MainCommand(script));
    }

    [Theory]
    [InlineData("dotnet run --launch-profile local", "dotnet run --launch-profile local")]
    [InlineData("docker compose  up ", "docker compose up -d && docker compose logs -f --tail 200")]
    public void MainCommand_OnlyComposeUpChanges(string command, string expected) =>
        Assert.Equal(expected, LauncherPanes.MainCommand(LauncherPanes.ToJobScript($"cd /x\n{command}\n__st=$?\n", windows: false)));

    [Fact]
    public void WindowsPane_EndsBeforeTheInteractivePrompt()
    {
        string pane = "@echo off\r\ncall \"C:\\t\\.run\\env.cmd\"\r\ncd /d \"C:\\app\"\r\ndocker compose --env-file \".env.local\" up --build\r\n"
                      + "echo.\r\necho [web] stopped\r\ncmd /k doskey r=call \"x\"\r\n";

        Assert.Equal(
            "@echo off\r\ncall \"C:\\t\\.run\\env.cmd\"\r\ncd /d \"C:\\app\"\r\n"
            + "docker compose --env-file \".env.local\" up --build -d && docker compose --env-file \".env.local\" logs -f --tail 200\r\n",
            LauncherPanes.ToJobScript(pane, windows: true));
    }

    [Fact]
    public void UnknownPane_IsRefused() =>
        Assert.Throws<InvalidOperationException>(() => LauncherPanes.ToJobScript("trap 'kill 0' TERM\nsleep 1\n", windows: false));

    [Fact]
    public void DockerPs_IsParsed_WithPortRanges()
    {
        Dictionary<string, ContainerInfo> containers = ServiceStates.ParseDockerPs(
            "game\trunning\tUp 2 minutes\t0.0.0.0:20601-20602->20601-20602/tcp, [::]:20601-20602->20601-20602/tcp, 9000/tcp\nold\texited\tExited (0) 8 days ago\t\n");

        Assert.Equal([20601, 20602], containers["game"].PublishedPorts.Order());
        Assert.Equal("exited", containers["old"].State);
    }

    [Theory]
    // container state, port listening, job mode -> state, origin
    [InlineData("running", true, null, EServiceState.Running, EServiceOrigin.Docker)]
    [InlineData("running", true, EStartMode.Docker, EServiceState.Running, EServiceOrigin.Docker)]
    [InlineData("restarting", false, null, EServiceState.Starting, EServiceOrigin.Docker)]
    [InlineData("exited", false, null, EServiceState.Stopped, null)]
    [InlineData(null, false, null, EServiceState.Stopped, null)]
    [InlineData(null, false, EStartMode.Docker, EServiceState.Starting, null)]
    [InlineData(null, false, EStartMode.Manual, EServiceState.Starting, null)]
    [InlineData("exited", true, EStartMode.Manual, EServiceState.Running, EServiceOrigin.Source)]
    [InlineData(null, true, null, EServiceState.Running, EServiceOrigin.Outside)]
    public void State_ComesFromContainerPortAndJob(string? container, bool listening, EStartMode? job, EServiceState state, EServiceOrigin? origin)
    {
        var service = new ServiceConfig { Name = "web", Container = "web-1", Ports = [8080] };
        Dictionary<string, ContainerInfo> containers = container == null
            ? []
            : new() { ["web-1"] = new ContainerInfo("web-1", container, "text", new HashSet<int>()) };

        ServiceStatus status = ServiceStates.Get(
            service, containers, listening ? new HashSet<int> { 8080 } : [], job == null ? null : new ServiceJob("job", job));

        Assert.Equal((state, origin), (status.State, status.Origin));
    }

    [Fact]
    public void State_PortOfAnotherContainer_IsNotThisService()
    {
        var other = new ContainerInfo("other", "running", "Up", new HashSet<int> { 8080 });
        ServiceStatus status = ServiceStates.Get(
            new ServiceConfig { Name = "web", Ports = [8080] }, new Dictionary<string, ContainerInfo> { ["other"] = other }, new HashSet<int> { 8080 }, null);

        Assert.Equal(EServiceState.Stopped, status.State);
        Assert.Contains("other", status.Detail);
    }

    [Fact]
    public async Task Launcher_ItsPanesBecomeJobs_AndStopEndsThemAndRunsTheScript()
    {
        WriteLauncher();

        JobInfo start = await _app.Jobs.WaitAsync((await _services.StartAsync("p", new StartRequest(EStartMode.Manual))).Id);

        Assert.Equal(0, start.ExitCode);
        Assert.Contains("--terminal=none", start.CommandLine);
        List<JobInfo> running = Running();
        Assert.Equal(["infra", "web"], running.Select(job => job.Meta["service"]).Order());
        await TestApp.WaitUntilAsync(() => running.All(job => _app.OutputOf(job.Id).Contains("up " + job.Meta["service"])));

        JobInfo stop = await _app.Jobs.WaitAsync((await _services.StopAsync("p", new StopRequest())).Id);

        Assert.Equal(0, stop.ExitCode);
        Assert.Contains("stop script ran", _app.OutputOf(stop.Id));
        Assert.Equal("infra", Assert.Single(Running()).Meta["service"]); // shared with other projects
        Assert.Equal(ERunState.Cancelled, _app.Jobs.Get(running.Single(job => job.Meta["service"] == "web").Id)!.State);
    }

    [Fact]
    public async Task OneService_BringsOnlyWhatItNeeds_AndStopsAlone()
    {
        WriteLauncher();

        await _app.Jobs.WaitAsync((await _services.StartAsync("p", new StartRequest(EStartMode.Manual, "db"))).Id);
        Assert.Equal("infra", Assert.Single(Running()).Meta["service"]);

        await _app.Jobs.WaitAsync((await _services.StartAsync("p", new StartRequest(EStartMode.Manual, "web"))).Id);
        Assert.Equal(["infra", "web"], Running().Select(job => job.Meta["service"]).Order());

        await _app.Jobs.WaitAsync((await _services.StopAsync("p", new StopRequest("web"))).Id);
        Assert.Equal("infra", Assert.Single(Running()).Meta["service"]);
        await Assert.ThrowsAsync<ApiException>(() => _services.StopAsync("p", new StopRequest("web")));
    }

    [Fact]
    public async Task FailedLauncher_StartsNothing_AndBadRequestsAreRefused()
    {
        WriteLauncher();
        File.WriteAllText(_app.PathOf("run-manual.sh"), "echo port taken; exit 1");

        JobInfo start = await _app.Jobs.WaitAsync((await _services.StartAsync("p", new StartRequest(EStartMode.Manual))).Id);

        Assert.Equal(1, start.ExitCode);
        Assert.Empty(Running());
        await Assert.ThrowsAsync<ApiException>(() => _services.StartAsync("p", new StartRequest(EStartMode.Docker))); // no such script
        await Assert.ThrowsAsync<ApiException>(() => _services.StartAsync("p", new StartRequest(EStartMode.Manual, "nope")));
        await Assert.ThrowsAsync<ApiException>(() => _services.StartAsync("nope", new StartRequest(EStartMode.Manual)));
    }

    [Fact]
    public async Task OtherRunScript_IsOneJob()
    {
        WriteLauncher();
        File.Delete(_app.PathOf("project.sh"));
        File.WriteAllText(_app.PathOf("run-manual.sh"), "echo \"args: $*\"");

        JobInfo job = await _app.Jobs.WaitAsync((await _services.StartAsync("p", new StartRequest(EStartMode.Manual))).Id);

        Assert.Equal(ServiceManager.ServiceKind, job.Kind);
        Assert.Contains("args: --terminal=auto", _app.OutputOf(job.Id));
    }

    private List<JobInfo> Running() => _app.Jobs.List(new JobQuery(Kind: ServiceManager.ServiceKind, Active: true)).ToList();

    /// <summary>The shape of the shared launcher: writes the pane scripts, opens nothing.</summary>
    private void WriteLauncher()
    {
        File.WriteAllText(_app.PathOf("project.sh"), "");
        File.WriteAllText(_app.PathOf("run-manual.sh"), """
            cd "$(dirname "$0")"; mkdir -p .run
            n=0
            for name in infra web; do
              n=$((n+1))
              printf '%s\n' "trap 'trap - HUP TERM; kill 0' HUP TERM" "echo up $name" 'sleep 60' '__st=$?' 'exec bash -i' > ".run/manual-$n-$name.sh"
            done
            """);
        File.WriteAllText(_app.PathOf("stop.sh"), "echo stop script ran");
        _app.WriteConfig($$"""
            { "projects": [ { "id": "p", "name": "P", "rootPath": "{{_app.Root}}",
              "services": [ { "name": "web" }, { "name": "db" } ],
              "scripts": [
                { "id": "run", "name": "Run", "role": "runManual", "path": "run-manual.sh",
                  "args": [ { "name": "terminal", "type": "choice", "choices": ["auto"], "format": "--terminal={value}", "default": "auto" } ] },
                { "id": "stop", "name": "Stop", "role": "stop", "path": "stop.sh" } ] } ] }
            """);
    }
}
