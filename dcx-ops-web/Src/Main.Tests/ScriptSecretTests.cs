using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.RemoteSessions;
using Main.Features.Scripts;
using Main.Features.Services;
using Main.Features.Ssh;
using Main.Features.Ssh.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Main.Tests;

/// <summary>Values that must reach a script and nothing else: secret arguments, and what is typed into a run.</summary>
public sealed class ScriptSecretTests : IDisposable
{
    private const string Sentinel = "s3ntinel-7f19c2";

    /// <summary>What a shell, screen or printf could take apart.</summary>
    private const string Awkward = "  -n \"a\" 'b' $HOME `x` \\n \\\\ ^C ^ %s %% é😀 #;&|<> ~ ! ";

    /// <summary>Uses the variable when it is set, else asks. Says how long the answer is and its checksum.</summary>
    private const string AskingScript = """
        if [ -n "${BUILD_PASSWORD+x}" ]; then echo "from the variable"; p="$BUILD_PASSWORD"
        else IFS= read -r -s -p "Password: " p; echo; fi
        printf 'got %s characters, ' "$(printf %s "$p" | wc -c | tr -d ' ')"
        printf %s "$p" | openssl dgst -sha256 | sed 's/.* //'
        env | grep -c DCX_OPS_ || true

        """;

    private readonly TestApp _app = new();
    private readonly string _home;

    public ScriptSecretTests()
    {
        _home = Directory.CreateDirectory(_app.PathOf("a home")).FullName;
        File.WriteAllText(Path.Combine(_home, "ask.sh"), AskingScript);
    }

    public void Dispose() => _app.Dispose();

    private static ScriptArgConfig Secret(string name = "password", string? variable = "BUILD_PASSWORD", bool required = false) =>
        new() { Name = name, Type = EScriptArgType.Secret, Variable = variable, Required = required };

    private static string Sum(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private RemoteSessionService Sessions(ISshCommandBuilder? ssh = null) => new(ssh ?? new RemoteSessionTests.OtherHome(_home), _app.Runner, new TailService(_app.Runner), _app.Jobs, _app.Config, new RunNotices(_app.Paths, NullLogger<RunNotices>.Instance));

    // ---- the argument

    [Fact]
    public void ASecret_IsAVariable_AndNeverAnArgument()
    {
        ScriptConfig script = new() { Name = "S", Args = [Secret(), new() { Name = "v", Format = "-v {value}" }, Secret("token", "TOKEN")] };
        var values = new Dictionary<string, string?> { ["password"] = Awkward, ["v"] = "1", ["token"] = "" };

        Assert.Equal(["-v", "1"], ScriptArguments.Build(script, values));
        // Exactly as entered, also the spaces around it. An empty one is not set, so that the script can ask.
        Assert.Equal([new("BUILD_PASSWORD", Awkward)], ScriptArguments.Secrets(script, values));

        IReadOnlyList<ArgumentPreview> arguments = ScriptArguments.Describe(script, values);
        Assert.Equal(["BUILD_PASSWORD=********", "-v 1", ""], arguments.Select(argument => argument.Text));
        Assert.Equal("TOKEN=********", arguments[2].Example);

        script.Args[2].Required = true;
        Assert.Equal("token is required.", Assert.Throws<ApiException>(() => ScriptArguments.Build(script, values)).Message);
        foreach (string refused in new[] { Sentinel + "\nx", Sentinel + new string('x', 10_000) })
        {
            values["token"] = refused;
            Assert.DoesNotContain(Sentinel, Assert.Throws<ApiException>(() => ScriptArguments.Build(script, values)).Message);
        }
    }

    [Fact]
    public void Definitions_AreChecked()
    {
        Assert.Empty(Issues("""{ "name": "a", "type": "secret", "variable": "BUILD_PASSWORD" }"""));
        Assert.Equal(["variable"], Issues("""{ "name": "a", "type": "secret" }"""));
        foreach (string name in new[] { "A B", "1A", "A=B", "DCX_OPS_RUN", "PATH", "BASH_ENV", "TAKEN" })
        {
            Assert.Equal(["variable"], Issues($$"""{ "name": "a", "type": "secret", "variable": "{{name}}" }"""));
        }

        Assert.Equal(["default", "format", "multiple"], Issues("""{ "name": "a", "type": "secret", "variable": "A", "default": "x", "format": "--p={value}", "multiple": true }"""));
        Assert.Equal(["variable"], Issues("""{ "name": "a", "variable": "A" }"""));
        Assert.Equal(["variable"], Issues("""{ "name": "a", "type": "secret", "variable": "A" }, { "name": "b", "type": "secret", "variable": "A" }"""));

        List<string> Issues(string args)
        {
            _app.WriteConfig("""{ "projectsRoot": "/tmp", "projects": [ { "id": "p" } ] }""");
            _app.WriteProject("p", $$"""{ "scripts": [ { "id": "s", "path": "s.sh", "env": { "TAKEN": "1" }, "args": [ {{args}} ] } ] }""");
            AppConfig config = new ConfigStore(_app.Paths).Current.Config;
            return ProjectValidator.Validate(config, config.FindProject("p")!).Select(issue => issue.Path[(issue.Path.LastIndexOf('.') + 1)..]).ToList();
        }
    }

    [Theory]
    [InlineData("process", null)]
    [InlineData("process", "box")]
    [InlineData("screen", "box")]
    [InlineData("screen", null)]
    public void NothingShown_HoldsTheValue(string runner, string? host)
    {
        ScriptService scripts = Configure(runner, host, _app.FakeSshDir());
        var request = new ScriptRequest("p", "s", new() { ["password"] = Sentinel });

        string preview = JsonSerializer.Serialize(scripts.Preview(request), AppJson.Options);
        Assert.Contains("BUILD_PASSWORD=******** bash ", preview);
        Assert.DoesNotContain(Sentinel, preview);
        Assert.DoesNotContain("BUILD_PASSWORD", scripts.Preview(request with { Args = [] }).CommandLine);

        var command = new ScriptCommand("/x", "bash", ["./ask.sh"], new Dictionary<string, string>()) { Secrets = new Dictionary<string, string> { ["BUILD_PASSWORD"] = Sentinel } };
        ProcessSpec[] specs =
        [
            command.ToProcess(), Sessions(new SshCommandBuilder(_app.Config)).BashOn(host, SessionScripts.Direct(command)),
            Sessions(new SshCommandBuilder(_app.Config)).BashOn(host, SessionScripts.Start("p-s-1", command, "{}")),
        ];
        Assert.All(specs, spec =>
        {
            Assert.DoesNotContain(Sentinel, spec.Display);
            Assert.DoesNotContain(spec.Args, arg => arg.Contains(Sentinel));
        });

        // On a host it is there once: as a variable of the program that comes through the input. No command names it, and no file gets it.
        foreach (string program in new[] { specs[1].StdinText!, specs[2].StdinText! })
        {
            string line = Assert.Single(program.Split('\n'), line => line.Contains(Sentinel));
            Assert.Equal($"DCX_OPS_SECRET_0='{Sentinel}'", line);
            Assert.DoesNotContain("export DCX_OPS_SECRET_0", program);
        }
    }

    [Fact]
    public async Task LocalJob_And_BashOverSsh_GetIt_AndKeepNothing()
    {
        ScriptService scripts = Configure("process", null, null);
        foreach (string value in new[] { Sentinel, Awkward })
        {
            ScriptRun run = await scripts.RunAsync(new ScriptRequest("p", "s", new() { ["password"] = value }));
            JobInfo job = await _app.Jobs.WaitAsync(run.Job.Id);
            Assert.Contains($"from the variable\ngot {Encoding.UTF8.GetByteCount(value)} characters, {Sum(value)}\n0\n", _app.OutputOf(job.Id));

            // The same program as over ssh, without ssh.
            var command = new ScriptCommand(_home, "bash", ["./ask.sh"], new Dictionary<string, string>()) { Secrets = new Dictionary<string, string> { ["BUILD_PASSWORD"] = value } };
            CapturedResult result = await _app.Runner.CaptureAsync(Sessions().BashOn(null, SessionScripts.Direct(command)), TimeSpan.FromSeconds(20));
            Assert.Contains($"{Sum(value)}\n0\n", result.StdOut);
        }

        // Without one the script asks, and a job has nobody to answer.
        JobInfo asked = await _app.Jobs.WaitAsync((await scripts.RunAsync(new ScriptRequest("p", "s", []))).Job.Id);
        Assert.Contains("got 0 characters", _app.OutputOf(asked.Id));
        AssertNowhere(Sentinel, _app.Paths.DataDir);
    }

    [Fact]
    public void AStartScript_GetsItToo()
    {
        Configure("process", null, null);
        ProjectConfig project = _app.Store.Config.FindProject("p")!;
        ProcessSpec spec = new ServiceCommands(_app.Store.Config, project).Script(project.Scripts[0], new Dictionary<string, string> { ["password"] = Sentinel });
        Assert.Equal(Sentinel, spec.Env["BUILD_PASSWORD"]);
        Assert.DoesNotContain(Sentinel, spec.Display);
    }

    /// <summary>bash says which command was killed, with its text.</summary>
    [Fact]
    public async Task AKilledScript_DoesNotShowTheValue()
    {
        await File.WriteAllTextAsync(Path.Combine(_home, "die.sh"), "kill -9 $$\n");
        var command = new ScriptCommand(_home, "bash", ["./die.sh"], new Dictionary<string, string>()) { Secrets = new Dictionary<string, string> { ["BUILD_PASSWORD"] = Sentinel } };
        CapturedResult result = await _app.Runner.CaptureAsync(Sessions().BashOn(null, SessionScripts.Direct(command)), TimeSpan.FromSeconds(20));
        Assert.Equal(137, result.ExitCode);
        Assert.DoesNotContain(Sentinel, result.StdOut + result.StdErr);
    }

    // ---- screen: the real thing on this PC

    [Theory]
    [InlineData(Sentinel)]
    [InlineData(Awkward)]
    public async Task Screen_TakesASecret_AndLeavesNoTrace(string value)
    {
        if (_app.Tools.Find("screen") == null)
        {
            return;
        }

        string session = await StartAsync("ask.sh", value);
        string log = await LogUntilAsync(session, "[exit code 0]");
        Assert.Contains($"from the variable\r\ngot {Encoding.UTF8.GetByteCount(value)} characters, {Sum(value)}\r\n0\r\n", log);
        Assert.Contains("$ BUILD_PASSWORD=******** bash ./ask.sh", log);
        Assert.False(File.Exists(Path.Combine(RunFolder(session), "secrets")));
        AssertNowhere(value, _home, _app.Paths.DataDir);
    }

    [Theory]
    [InlineData(Sentinel)]
    [InlineData(Awkward)]
    public async Task Screen_AsksForWhatIsNotSet_AndTakesTheAnswer(string value)
    {
        if (_app.Tools.Find("screen") == null)
        {
            return;
        }

        string session = await StartAsync("ask.sh", "");
        await LogUntilAsync(session, "Password: ");
        await Sessions().SendInputAsync(new SessionInputRequest(null, session, value, Hidden: true));
        string log = await LogUntilAsync(session, "[exit code 0]");

        Assert.DoesNotContain("from the variable", log);
        Assert.Contains($"got {Encoding.UTF8.GetByteCount(value)} characters, {Sum(value)}", log);
        AssertNowhere(value, _home, _app.Paths.DataDir);
        Assert.Equal(502, (await Assert.ThrowsAsync<ApiException>(() => Sessions().SendInputAsync(new SessionInputRequest(null, session, "x")))).Status);
    }

    [Fact]
    public async Task Screen_HiddenInput_WaitsForAQuestion_AndKeysAreKeys()
    {
        if (_app.Tools.Find("screen") == null)
        {
            return;
        }

        await File.WriteAllTextAsync(Path.Combine(_home, "talk.sh"), "read -r -p 'Name? ' n; echo \"<$n>\"; cat; echo 'end of input'; sleep 60\n");
        string session = await StartAsync("talk.sh", "");
        await LogUntilAsync(session, "Name? ");

        // The terminal would show it, so it does not get there.
        ApiException refused = await Assert.ThrowsAsync<ApiException>(() => Sessions().SendInputAsync(new SessionInputRequest(null, session, Sentinel, Hidden: true)));
        Assert.Equal(409, refused.Status);
        Assert.DoesNotContain(Sentinel, refused.Message);

        await Sessions().SendInputAsync(new SessionInputRequest(null, session, "in two ", Enter: false));
        await Sessions().SendInputAsync(new SessionInputRequest(null, session, "parts", Enter: false));
        await Sessions().SendInputAsync(new SessionInputRequest(null, session, Key: ESessionKey.Enter));
        await LogUntilAsync(session, "<in two parts>");
        await Sessions().SendInputAsync(new SessionInputRequest(null, session, Key: ESessionKey.CtrlD));
        await LogUntilAsync(session, "end of input");
        await Sessions().SendInputAsync(new SessionInputRequest(null, session, Key: ESessionKey.CtrlC));
        // And how it ended is known.
        await LogUntilAsync(session, "[exit code 130]");
        AssertNowhere(Sentinel, _home);
    }

    /// <summary>It ends before it takes the secret: nobody may be left waiting with it.</summary>
    [Fact]
    public async Task Screen_WithoutTheFolder_LeavesNothing()
    {
        if (_app.Tools.Find("screen") == null)
        {
            return;
        }

        var command = new ScriptCommand(Path.Combine(_home, "gone"), "bash", ["./ask.sh"], new Dictionary<string, string>()) { Secrets = new Dictionary<string, string> { ["BUILD_PASSWORD"] = Sentinel } };
        (JobInfo job, string session) = await Sessions().StartAsync(null, "gone", "p", "S", command);
        Assert.Equal(ERunState.Succeeded, job.State);
        await LogUntilAsync(session, "[exit code 1]");
        Assert.False(File.Exists(Path.Combine(RunFolder(session), "secrets")));
        AssertNowhere(Sentinel, _home, _app.Paths.DataDir);
    }

    [Fact]
    public async Task Input_IsOneLineOfText()
    {
        RemoteSessionService sessions = Sessions();
        foreach (SessionInputRequest request in new SessionInputRequest[]
        {
            new(null, "../x", "a"), new(null, "p-s-1", Sentinel + "\nb"), new(null, "p-s-1", Sentinel + "\u0003"), new(null, "p-s-1", Sentinel + new string('é', 500)), new(null, "p-s-1", "", Enter: false),
        })
        {
            ApiException e = await Assert.ThrowsAsync<ApiException>(() => sessions.SendInputAsync(request));
            Assert.Equal(400, e.Status);
            Assert.DoesNotContain(Sentinel, e.Message);
            Assert.DoesNotContain(Sentinel, request.ToString());
        }

        // Nothing readable on its way, and nothing in the arguments of a program that "ps" could show.
        string program = SessionScripts.Input("p-s-1", Encoding.UTF8.GetBytes("a-%é\r"), hidden: true);
        Assert.Contains(@"printf '\141\055\045\303\251\015' > ""$dir/keys""", program);
        ProcessSpec spec = sessions.BashOn(null, SessionScripts.Input("p-s-1", Encoding.UTF8.GetBytes(Sentinel), hidden: false));
        Assert.DoesNotContain(Sentinel, spec.Display + spec.StdinText);
    }

    [Fact]
    public async Task TheEndpoint_AnswersOnlyItsOwnPage()
    {
        using WebApplicationFactory<Program> factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            foreach ((string key, string? value) in _app.Settings)
            {
                builder.UseSetting(key, value);
            }
        });
        HttpClient client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync("http://localhost", "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync("http://evil.example", null)).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await client.GetAsync($"/api/remote-sessions/input?session=p-s-1&text={Sentinel}")).StatusCode);

        // Its own page gets as far as this PC, which has no such run.
        HttpResponseMessage answer = await PostAsync("http://localhost", "http://localhost");
        Assert.Equal(HttpStatusCode.BadGateway, answer.StatusCode);
        Assert.DoesNotContain(Sentinel, await answer.Content.ReadAsStringAsync());

        Task<HttpResponseMessage> PostAsync(string host, string? origin)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"{host}/api/remote-sessions/input") { Content = JsonContent.Create(new { session = "no-such-run-1", text = Sentinel }) };
            if (origin != null)
            {
                request.Headers.Add("Origin", origin);
            }

            return client.SendAsync(request);
        }
    }

    // ---- helpers

    private ScriptService Configure(string runner, string? host, string? sshDir)
    {
        var script = new JsonObject
        {
            ["id"] = "s", ["path"] = "ask.sh", ["runner"] = runner, ["host"] = host,
            ["args"] = new JsonArray(new JsonObject { ["name"] = "password", ["type"] = "secret", ["variable"] = "BUILD_PASSWORD" }),
        };
        var config = new JsonObject
        {
            ["projectsRoot"] = _home,
            ["hosts"] = new JsonArray(new JsonObject { ["name"] = "box", ["address"] = "192.0.2.1", ["user"] = "u", ["projectsRoot"] = "/srv" }),
            ["ssh"] = sshDir == null ? null : new JsonObject { ["dir"] = sshDir, ["defaultKey"] = "id_dcx_ops" },
            ["projects"] = new JsonArray(new JsonObject { ["id"] = "p" }),
        };
        _app.WriteConfig(config.ToJsonString());
        _app.WriteProject("p", new JsonObject { ["rootPath"] = ".", ["scripts"] = new JsonArray(script) }.ToJsonString());
        return new ScriptService(_app.Config, _app.Jobs, Sessions(new SshCommandBuilder(_app.Config)), _app.NewEditor());
    }

    private async Task<string> StartAsync(string file, string secret)
    {
        var command = new ScriptCommand(_home, "bash", [$"./{file}"], new Dictionary<string, string>())
        {
            Secrets = secret.Length == 0 ? new Dictionary<string, string>() : new Dictionary<string, string> { ["BUILD_PASSWORD"] = secret },
        };
        string id = $"secret-{Guid.NewGuid().ToString("N")[..6]}";
        (JobInfo job, string session) = await Sessions().StartAsync(null, id, "p", "S", command);
        Assert.True(job.State == ERunState.Succeeded, _app.OutputOf(job.Id));
        return session;
    }

    private string RunFolder(string session) => Path.Combine(_home, ".dcx-ops", "runs", session);

    private async Task<string> LogUntilAsync(string session, string text)
    {
        string Log() => File.ReadAllText(Path.Combine(RunFolder(session), "output.log"));
        for (int i = 0; i < 200 && !Log().Contains(text); i++)
        {
            await Task.Delay(50);
        }

        Assert.Contains(text, Log());
        return Log();
    }

    private static void AssertNowhere(string value, params string[] folders) => Assert.All(
        folders.SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)),
        file => Assert.DoesNotContain(value, File.ReadAllText(file)));
}
