using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Services;

namespace Main.Tests;

public sealed class ServicesTests : IDisposable
{
    private const string DockerPane = """
        #!/usr/bin/env bash
        # generated
        . /tools/out/env.sh
        trap 'trap - HUP TERM; kill 0' HUP TERM
        trap ':' INT
        echo "───── web ─────"
        "$WAIT_FOR" mysql 127.0.0.1 3306 || true
        cd '/app/Docker'
        COMPOSE_MENU=false docker compose --env-file '.env.local' up --build
        # --- window ---
        echo
        exec bash -i
        """;

    private static readonly LauncherConfig Launcher = new() { EndLine = "# --- window ---", WindowsEndLine = "rem --- window ---", DropLines = ["trap "] };

    private readonly TestApp _app = new();
    private readonly ServiceManager _services;

    public ServicesTests() => _services = _app.NewServiceManager();

    public void Dispose()
    {
        _app.Jobs.StopAsync(default).GetAwaiter().GetResult();
        _app.Dispose();
    }

    [Fact]
    public void DockerPane_IsDetached_AndLosesItsTerminalParts()
    {
        string script = LauncherScripts.ToJobScript(Launcher, DockerPane, windows: false);

        Assert.DoesNotContain("trap", script);
        Assert.DoesNotContain("exec bash", script);
        Assert.Contains("\"$WAIT_FOR\" mysql 127.0.0.1 3306 || true\ncd '/app/Docker'\n", script);
        const string compose = "COMPOSE_MENU=false docker compose --env-file '.env.local'";
        Assert.Equal($"{compose} up --build -d && {compose} logs -f --tail 200", LauncherScripts.MainCommand(script));
    }

    [Theory]
    [InlineData("dotnet run --launch-profile local", "dotnet run --launch-profile local")]
    [InlineData("docker compose  up ", "docker compose up -d && docker compose logs -f --tail 200")]
    public void MainCommand_OnlyComposeUpChanges(string command, string expected) =>
        Assert.Equal(expected, LauncherScripts.MainCommand(LauncherScripts.ToJobScript(Launcher, $"cd /x\n{command}\n# --- window ---\n", windows: false)));

    [Fact]
    public void WindowsPane_EndsBeforeTheInteractivePrompt()
    {
        string pane = "@echo off\r\ncall \"C:\\t\\out\\env.cmd\"\r\ncd /d \"C:\\app\"\r\ndocker compose --env-file \".env.local\" up --build\r\n"
                      + "rem --- window ---\r\necho [web] stopped\r\ncmd /k doskey r=call \"x\"\r\n";

        Assert.Equal(
            "@echo off\r\ncall \"C:\\t\\out\\env.cmd\"\r\ncd /d \"C:\\app\"\r\n"
            + "docker compose --env-file \".env.local\" up --build -d && docker compose --env-file \".env.local\" logs -f --tail 200\r\n",
            LauncherScripts.ToJobScript(Launcher, pane, windows: true));
    }

    [Fact]
    public void WithoutAnEndLine_TheWholeScriptIsUsed() =>
        Assert.Equal("trap x\ncd /x\n./run\n", LauncherScripts.ToJobScript(new LauncherConfig(), "trap x\ncd /x\n\n./run\n", windows: false));

    [Fact]
    public void UnknownPane_IsRefused() =>
        Assert.Throws<InvalidOperationException>(() => LauncherScripts.ToJobScript(Launcher, "trap 'kill 0' TERM\nsleep 1\n", windows: false));

    [Fact]
    public void DockerPs_IsParsed_WithPortRanges()
    {
        Dictionary<string, ContainerInfo> containers = ServiceStates.ParseDockerPs(
            "game\trunning\tUp 2 minutes\t0.0.0.0:9001-9002->9001-9002/tcp, [::]:9001-9002->9001-9002/tcp, 7000/tcp\nold\texited\tExited (0) 8 days ago\t\n");

        Assert.Equal([9001, 9002], containers["game"].PublishedPorts.Order());
        Assert.Equal("exited", containers["old"].State);
    }

    [Theory]
    // container state, port listening, job mode -> state, origin
    [InlineData("running", true, null, EServiceState.Running, EServiceOrigin.Docker)]
    [InlineData("running", true, EServiceRuntime.Docker, EServiceState.Running, EServiceOrigin.Docker)]
    [InlineData("restarting", false, null, EServiceState.Starting, EServiceOrigin.Docker)]
    [InlineData("exited", false, null, EServiceState.Stopped, null)]
    [InlineData(null, false, null, EServiceState.Stopped, null)]
    [InlineData(null, false, EServiceRuntime.Docker, EServiceState.Starting, null)]
    [InlineData(null, false, EServiceRuntime.Process, EServiceState.Starting, null)]
    [InlineData("exited", true, EServiceRuntime.Process, EServiceState.Running, EServiceOrigin.Process)]
    [InlineData(null, true, null, EServiceState.Running, EServiceOrigin.Outside)]
    public void State_ComesFromContainerPortAndJob(string? container, bool listening, EServiceRuntime? job, EServiceState state, EServiceOrigin? origin)
    {
        var service = Web("web-1");
        Dictionary<string, ContainerInfo> containers = container == null
            ? []
            : new() { ["web-1"] = new ContainerInfo("web-1", container, "text", new HashSet<int>()) };

        ServiceStatus status = ServiceStates.Get(
            service, containers, listening ? new HashSet<int> { 8080 } : [], job == null ? null : new ServiceJob("job", job));

        Assert.Equal((state, origin), (status.State, status.Origin));
    }

    [Theory]
    [InlineData(null, EServiceState.Stopped, null)]
    [InlineData(EServiceRuntime.Process, EServiceState.Running, EServiceOrigin.Process)]
    [InlineData(EServiceRuntime.Docker, EServiceState.Starting, null)]
    public void State_WithoutContainerAndPort_IsThatOfItsProcess(EServiceRuntime? job, EServiceState state, EServiceOrigin? origin)
    {
        ServiceStatus status = ServiceStates.Get(new ServiceConfig { Name = "worker" }, new Dictionary<string, ContainerInfo>(), new HashSet<int>(), job == null ? null : new ServiceJob("job", job));

        Assert.Equal((state, origin), (status.State, status.Origin));
    }

    private static ServiceConfig Web(string? container) =>
        new() { Name = "web", Environments = [new ServiceEnvironmentConfig { Environment = "local", Container = container, Ports = [8080] }] };

    [Fact]
    public void State_PortOfAnotherContainer_IsNotThisService()
    {
        var other = new ContainerInfo("other", "running", "Up", new HashSet<int> { 8080 });
        ServiceStatus status = ServiceStates.Get(
            Web(null), new Dictionary<string, ContainerInfo> { ["other"] = other }, new HashSet<int> { 8080 }, null);

        Assert.Equal(EServiceState.Stopped, status.State);
        Assert.Contains("other", status.Detail);
    }

    [Fact]
    public async Task Launcher_ItsPanesBecomeJobs_AndStopEndsThemAndRunsTheScript()
    {
        WriteLauncher();

        JobInfo start = await _app.Jobs.WaitAsync((await _services.StartAsync("p", new StartRequest("source"))).Id);

        Assert.Equal(0, start.ExitCode);
        Assert.Contains("--write-only", start.CommandLine);
        List<JobInfo> running = Running();
        Assert.Equal(["base", "web"], running.Select(job => job.Meta["service"]).Order());
        await TestApp.WaitUntilAsync(() => running.All(job => _app.OutputOf(job.Id).Contains("up " + job.Meta["service"])));

        JobInfo stop = await _app.Jobs.WaitAsync((await _services.StopAsync("p", new StopRequest())).Id);

        Assert.Equal(0, stop.ExitCode);
        Assert.Contains("stop script ran", _app.OutputOf(stop.Id));
        Assert.Equal("base", Assert.Single(Running()).Meta["service"]); // shared with other projects
        Assert.Equal(ERunState.Cancelled, _app.Jobs.Get(running.Single(job => job.Meta["service"] == "web").Id)!.State);
    }

    [Fact]
    public async Task OneService_BringsOnlyWhatItNeeds_AndStopsAlone()
    {
        WriteLauncher();

        await _app.Jobs.WaitAsync((await _services.StartAsync("p", new StartRequest("source", "db"))).Id);
        Assert.Equal("base", Assert.Single(Running()).Meta["service"]);

        await _app.Jobs.WaitAsync((await _services.StartAsync("p", new StartRequest("source", "web"))).Id);
        Assert.Equal(["base", "web"], Running().Select(job => job.Meta["service"]).Order());

        await _app.Jobs.WaitAsync((await _services.StopAsync("p", new StopRequest("web"))).Id);
        Assert.Equal("base", Assert.Single(Running()).Meta["service"]);
        await Assert.ThrowsAsync<ApiException>(() => _services.StopAsync("p", new StopRequest("web")));
    }

    [Fact]
    public async Task FailedLauncher_StartsNothing_AndBadRequestsAreRefused()
    {
        WriteLauncher();
        File.WriteAllText(_app.PathOf("launch.sh"), "echo port taken; exit 1");

        JobInfo start = await _app.Jobs.WaitAsync((await _services.StartAsync("p", new StartRequest("source"))).Id);

        Assert.Equal(1, start.ExitCode);
        Assert.Empty(Running());
        await Assert.ThrowsAsync<ApiException>(() => _services.StartAsync("p", new StartRequest("docker"))); // no such script
        await Assert.ThrowsAsync<ApiException>(() => _services.StartAsync("p", new StartRequest("source", "nope")));
        await Assert.ThrowsAsync<ApiException>(() => _services.StartAsync("nope", new StartRequest("source")));
    }

    [Fact]
    public async Task Launcher_OfItsOwnContract_NamesAndFoldersAreConfig()
    {
        File.WriteAllText(_app.PathOf("up.sh"), """
            cd "$(dirname "$0")"; mkdir -p out/parts; echo "args: $*"
            echo 'echo hello from web; sleep 60' > out/parts/web.part.sh
            echo 'echo not wanted' > out/parts/other.sh
            """);
        _app.WriteConfig($$"""{ "projectsRoot": "{{_app.Root}}", "projects": [ { "id": "p" } ] }""");
        _app.WriteProject("p", """
            { "id": "p", "name": "P", "rootPath": ".", "services": [ { "name": "web" } ],
              "modes": [ { "id": "all", "runsIn": "process", "start": { "kind": "launcher", "script": "up", "omitArgs": ["window"],
                "launcher": { "runArgs": ["--write-only", "yes"], "outputFolder": "out/parts", "files": "{service}.part" } } } ],
              "scripts": [ { "id": "up", "path": "up.sh", "args": [ { "name": "window", "type": "fixed", "format": "--window" }, { "name": "fast", "type": "flag", "format": "--fast", "default": "true" } ] } ] }
            """);

        ServicePreview preview = _services.Preview("p", new PreviewRequest(Mode: "all"));
        Assert.EndsWith("up.sh --fast --write-only yes", Assert.Single(preview.Steps).CommandLine);
        Assert.Contains("out/parts", preview.Steps[0].Note);
        JobInfo start = await _app.Jobs.WaitAsync((await _services.StartAsync("p", new StartRequest("all"))).Id);

        Assert.Contains("args: --fast --write-only yes", _app.OutputOf(start.Id));
        JobInfo job = Assert.Single(Running());
        Assert.Equal("web", job.Meta["service"]);
        await TestApp.WaitUntilAsync(() => _app.OutputOf(job.Id).Contains("hello from web"));
        Assert.Equal((EServiceState.Running, "all"), ((await _services.GetStatusAsync("p")).Services[0].State, job.Meta["mode"]));
    }

    // ---- what each service says for itself

    [Fact]
    public void Compose_CommandLines()
    {
        Directory.CreateDirectory(_app.PathOf("app/docker"));
        WriteOwn("""
            "start": [ { "mode": "docker", "kind": "compose", "compose": { "files": ["base.yml", "dev.yml"], "projectName": "shop", "service": "api", "envFile": ".env.dev",
              "profiles": ["db"], "build": true, "workingDirectory": "docker", "env": { "ROOT": "{projectsRoot}/x" } } } ]
            """);

        ServicePreview start = _services.Preview("p", new PreviewRequest(Mode: "docker", Service: "web"));
        const string compose = "docker compose -f base.yml -f dev.yml -p shop --env-file .env.dev --profile db";
        Assert.Null(start.Problem);
        Assert.Equal([$"{compose} up -d --build api", $"{compose} logs -f --tail 200 api"], start.Steps.Select(step => step.CommandLine));
        Assert.All(start.Steps, step => Assert.Equal(_app.PathOf("app/docker"), step.WorkingDirectory));
        ProjectConfig project = _app.Config.Current.Config.Projects[0];
        ServiceCommand command = new ServiceCommands(_app.Config.Current.Config, project).Start(project.Services[0], project.Services[0].Start[0]);
        Assert.Equal($"{_app.Root}/x", command.Run.Env["ROOT"]);

        foreach ((string stop, string expected) in new[] { ("composeStop", $"{compose} stop api"), ("composeDown", $"{compose} down api"), ("job", "docker stop web-c") })
        {
            ServicePreview preview = _services.Preview("p", new PreviewRequest(Stop: true, Service: "web",
                Services: new Dictionary<string, JsonObject> { ["web"] = JsonNode.Parse($$"""{ "stop": { "kind": "{{stop}}" } }""")!.AsObject() }));
            Assert.Equal(expected, preview.Steps[0].CommandLine);
        }
    }

    [Fact]
    public async Task Command_ProgramOrShell_RunsAsAJob_WaitsForItsPort_AndStops()
    {
        Directory.CreateDirectory(_app.PathOf("app"));
        int port = FreePort();
        File.WriteAllText(_app.PathOf("app/serve.sh"), $"echo \"$1 $NAME $PWD\"; exec python3 -c \"{Listen(port)}\"");
        WriteOwn($$"""
            "start": [ { "mode": "source", "kind": "command", "command": { "program": "bash", "args": ["serve.sh", "a b"], "env": { "NAME": "n" } }, "readyPort": {{port}} } ],
            "stop": { "kind": "command", "command": { "shell": "echo cleaned > cleaned.txt" } }
            """, more: """, { "name": "after", "start": [ { "mode": "source", "kind": "command", "command": { "shell": "echo second; sleep 60" } } ] }""", port: port);

        Assert.Equal(["bash serve.sh 'a b'", "bash -c 'echo second; sleep 60'"], _services.Preview("p", new PreviewRequest(Mode: "source")).Steps.Select(step => step.CommandLine.Replace('"', '\'')));
        JobInfo start = await _app.Jobs.WaitAsync((await _services.StartAsync("p", new StartRequest("source"))).Id);

        Assert.True(start.ExitCode == 0, _app.OutputOf(start.Id));
        Assert.Equal(["after", "web"], Running().Select(job => job.Meta["service"]).Order());
        JobInfo web = Running().Single(job => job.Meta["service"] == "web");
        Assert.Contains("a b n ", _app.OutputOf(web.Id));
        ServiceStatus status = (await _services.GetStatusAsync("p")).Services[0];
        Assert.Equal((EServiceState.Running, EServiceOrigin.Process), (status.State, status.Origin));
        Assert.Equal(["source"], status.Modes);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => _services.StartAsync("p", new StartRequest("source", "web")))).Status);

        JobInfo stop = await _app.Jobs.WaitAsync((await _services.StopAsync("p", new StopRequest("web"))).Id);
        Assert.Equal(0, stop.ExitCode);
        Assert.True(File.Exists(_app.PathOf("app/cleaned.txt")));
        Assert.Equal("after", Assert.Single(Running()).Meta["service"]);
        await _app.Jobs.WaitAsync((await _services.StopAsync("p", new StopRequest())).Id);
        Assert.Empty(Running());
    }

    [Fact]
    public async Task Command_ThatEndsBeforeItIsReady_StopsTheStart()
    {
        Directory.CreateDirectory(_app.PathOf("app"));
        WriteOwn($$""" "start": [ { "mode": "source", "kind": "command", "command": { "shell": "exit 3" }, "readyPort": {{FreePort()}} } ] """,
            more: """, { "name": "after", "start": [ { "mode": "source", "kind": "command", "command": { "shell": "sleep 60" } } ] }""");

        JobInfo start = await _app.Jobs.WaitAsync((await _services.StartAsync("p", new StartRequest("source"))).Id);

        Assert.Equal(1, start.ExitCode);
        Assert.Contains("ended before port", _app.OutputOf(start.Id));
        Assert.Empty(Running());
    }

    [Fact]
    public async Task FreePorts_EndsWhatWasStartedOutside()
    {
        Directory.CreateDirectory(_app.PathOf("app"));
        int port = FreePort();
        WriteOwn(""" "stop": { "kind": "job", "freePorts": true } """, port: port);
        using var stopOutside = new CancellationTokenSource();
        Task<int> outside = _app.Runner.RunAsync(new ProcessSpec("python3", "-c", Listen(port)), new MemoryOutputWriter(), stopOutside.Token);
        await TestApp.WaitUntilAsync(() => _services.GetStatusAsync("p").GetAwaiter().GetResult().Services[0].Origin == EServiceOrigin.Outside);

        JobInfo stop = await _app.Jobs.WaitAsync((await _services.StopAsync("p", new StopRequest("web"))).Id);

        Assert.True(stop.ExitCode == 0, _app.OutputOf(stop.Id));
        Assert.Contains($"Port {port}: ending", _app.OutputOf(stop.Id));
        await TestApp.WaitUntilAsync(() => outside.IsCompleted);
    }

    [Fact]
    public void Preview_SaysWhatIsMissing_AndTakesUnsavedForms()
    {
        Directory.CreateDirectory(_app.PathOf("app"));
        WriteOwn(""" "start": [] """);
        Assert.Contains("no start for the mode", _services.Preview("p", new PreviewRequest(Mode: "source")).Problem);
        Assert.Contains("no mode", _services.Preview("p", new PreviewRequest(Mode: "nope")).Problem);

        JsonObject form = JsonNode.Parse("""{ "start": [ { "mode": "source", "kind": "command", "command": { "program": "./go", "args": ["{projectsRoot}/x"] } } ] }""")!.AsObject();
        ServicePreview preview = _services.Preview("p", new PreviewRequest(Mode: "source", Service: "web", Services: new Dictionary<string, JsonObject> { ["web"] = form }));
        Assert.Equal($"{_app.PathOf("app/go")} {_app.Root}/x", Assert.Single(preview.Steps).CommandLine);
        Assert.DoesNotContain("./go", File.ReadAllText(_app.ProjectPath("p")));
    }

    private static string Listen(int port) => $"import socket, time; s = socket.socket(); s.bind(('127.0.0.1', {port})); s.listen(); time.sleep(60)";

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>One service "web" with these fields, in a project with the modes docker and source.</summary>
    private void WriteOwn(string fields, string more = "", int port = 1)
    {
        _app.WriteConfig($$"""{ "projectsRoot": "{{_app.Root}}", "projects": [ { "id": "p" } ] }""");
        _app.WriteProject("p", $$"""
            { "id": "p", "name": "P", "rootPath": "app", "modes": [ { "id": "docker", "runsIn": "docker" }, { "id": "source" } ],
              "services": [ { "name": "web", "environments": [ { "environment": "local", "container": "web-c", "ports": [{{port}}] } ], {{fields}} }{{more}} ] }
            """);
        Assert.Null(_app.Config.Current.ProjectFiles[0].Error);
    }

    // ---- a script for all

    [Fact]
    public async Task OtherRunScript_IsOneJob()
    {
        WriteLauncher();
        File.Delete(_app.PathOf("launch.marker"));
        File.WriteAllText(_app.PathOf("launch.sh"), "echo \"args: $*\"");

        JobInfo job = await _app.Jobs.WaitAsync((await _services.StartAsync("p", new StartRequest("source"))).Id);

        Assert.Equal(ServiceManager.ServiceKind, job.Kind);
        Assert.Contains("args: --window=auto", _app.OutputOf(job.Id));
    }

    private List<JobInfo> Running() => _app.Jobs.List(new JobQuery(Kind: ServiceManager.ServiceKind, Active: true)).ToList();

    /// <summary>A launcher that writes one script per service and opens nothing.</summary>
    private void WriteLauncher()
    {
        File.WriteAllText(_app.PathOf("launch.marker"), "");
        File.WriteAllText(_app.PathOf("launch.sh"), """
            cd "$(dirname "$0")"; mkdir -p out
            n=0
            for name in base web; do
              n=$((n+1))
              printf '%s\n' "trap 'trap - HUP TERM; kill 0' HUP TERM" "echo up $name" 'sleep 60' '# --- window ---' 'exec bash -i' > "out/part-$n-$name.sh"
            done
            """);
        File.WriteAllText(_app.PathOf("stop.sh"), "echo stop script ran");
        _app.WriteConfig("""{ "projects": [ { "id": "p" } ] }""");
        _app.WriteProject("p", $$"""
            { "id": "p", "name": "P", "rootPath": "{{_app.Root}}", "services": [ { "name": "web" }, { "name": "db" } ],
              "modes": [ { "id": "source", "start": { "kind": "launcher", "script": "run", "ownTerminal": true, "launcher": {
                "runArgs": ["--write-only"], "outputFolder": "out", "files": "part-{number}-{service}", "endLine": "# --- window ---", "dropLines": ["trap "],
                "sharedService": "base", "markerFiles": ["launch.marker"] } } } ],
              "stop": { "kind": "script", "script": "stop" },
              "scripts": [
                { "id": "run", "name": "Run", "path": "launch.sh", "args": [ { "name": "window", "type": "choice", "choices": ["auto"], "format": "--window={value}", "default": "auto" } ] },
                { "id": "stop", "name": "Stop", "path": "stop.sh" } ] }
            """);
    }
}
