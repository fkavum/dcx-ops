using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.RemoteSessions;
using Main.Features.Scripts;
using Main.Features.Ssh;
using Microsoft.Extensions.Logging.Abstractions;

namespace Main.Tests;

public sealed class ScriptTests : IDisposable
{
    private readonly TestApp _app = new();

    private static readonly ConfigPaths NoRoot = new(null, null, IsRemote: true);

    public void Dispose() => _app.Dispose();

    private static ScriptConfig Script(params ScriptArgConfig[] args) => new() { Id = "s", Name = "S", Path = "tools/s.sh", Args = [.. args] };

    private static ScriptArgConfig Arg(string name, EScriptArgType type, string format, string? value = null, params string[] choices) =>
        new() { Name = name, Type = type, Format = format, Default = value, Choices = [.. choices] };

    [Fact]
    public void Arguments_FollowTheirDefinition()
    {
        ScriptConfig script = Script(
            Arg("branch", EScriptArgType.Text, "{value}", "dev"),
            Arg("yes", EScriptArgType.Fixed, "--yes"),
            Arg("dry", EScriptArgType.Flag, "--dry-run", "true"),
            Arg("fast", EScriptArgType.Flag, "--fast"),
            Arg("only", EScriptArgType.Text, "--only={value}"),
            Arg("target", EScriptArgType.Choice, "--target={value}", null, "a", "b"),
            Arg("more", EScriptArgType.Extra, "{value}"));

        Assert.Equal(["dev", "--yes", "--dry-run"], ScriptArguments.Build(script, new Dictionary<string, string?>()));
        Assert.Equal(
            ["main", "--yes", "--fast", "--only=x y;$(z)", "--target=b", "-v", "two words", "it's", ""],
            ScriptArguments.Build(script, new Dictionary<string, string?>
            {
                ["branch"] = "main", ["dry"] = "false", ["fast"] = "true", ["only"] = "x y;$(z)", ["target"] = "b",
                ["more"] = """-v  "two words" it\'s ''""",
            }));
        // An emptied field passes nothing; it does not fall back to the default.
        Assert.Equal(["--yes", "--dry-run"], ScriptArguments.Build(script, new Dictionary<string, string?> { ["branch"] = "" }));
    }

    [Theory]
    [InlineData("version", "", "required")]
    [InlineData("target", "c", "not one of")]
    [InlineData("dry", "maybe", "true or false")]
    [InlineData("more", "a 'b", "not closed")]
    [InlineData("more", "a\nb", "line breaks")]
    [InlineData("other", "x", "no argument")]
    public void WrongValues_AreRefused(string name, string value, string message)
    {
        ScriptConfig script = Script(
            new ScriptArgConfig { Name = "version", Required = true, Default = "1" },
            Arg("target", EScriptArgType.Choice, "{value}", null, "a", "b"),
            Arg("dry", EScriptArgType.Flag, "--dry-run"),
            Arg("more", EScriptArgType.Extra, "{value}"));

        ApiException e = Assert.Throws<ApiException>(() => ScriptArguments.Build(script, new Dictionary<string, string?> { [name] = value }));
        Assert.Equal(400, e.Status);
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void AFormatWithASpace_IsSeveralArguments_AndTheValueNeverSplits()
    {
        ScriptConfig script = Script(
            Arg("tag", EScriptArgType.Text, "--tag {value}"),
            Arg("note", EScriptArgType.Text, "\"--note=By me: {value}\" -x"),
            Arg("mode", EScriptArgType.Flag, "--mode fast"),
            Arg("retry", EScriptArgType.Fixed, "--retries 3"),
            Arg("mount", EScriptArgType.Extra, "-v {value}"),
            Arg("odd", EScriptArgType.Text, "it's={value}\\"));

        Assert.Equal(
            ["--tag", "a 'b' \"c\" $d", "--note=By me: x y", "-x", "--mode", "fast", "--retries", "3", "-v", "a b", "-v", "c", "it's=1\\"],
            ScriptArguments.Build(script, new Dictionary<string, string?>
            {
                ["tag"] = "a 'b' \"c\" $d", ["note"] = "x y", ["mode"] = "true", ["mount"] = "'a b' c", ["odd"] = "1",
            }));
        Assert.Equal(["--retries", "3"], ScriptArguments.Build(script, new Dictionary<string, string?>()));
    }

    [Fact]
    public void SeveralValues_AreJoinedOrRepeated()
    {
        ScriptArgConfig only = new() { Name = "only", Type = EScriptArgType.Choice, Format = "--only={value}", Choices = ["a", "b", "c"], Multiple = true, Separator = ",", Default = "a\nc" };
        ScriptArgConfig files = new() { Name = "files", Format = "-f {value}", Multiple = true, Required = true };
        ScriptArgConfig ports = new() { Name = "ports", Type = EScriptArgType.Number, Multiple = true, Max = 9 };
        ScriptConfig script = Script(only, files, ports);

        Assert.Equal(["--only=a,c", "-f", "x y", "-f", "z"], ScriptArguments.Build(script, new Dictionary<string, string?> { ["files"] = " x y \n\nz" }));
        Assert.Equal(["-f", "x", "1", "2"], ScriptArguments.Build(script, new Dictionary<string, string?> { ["only"] = "", ["files"] = "x", ["ports"] = "1\r\n2" }));
        Assert.Contains("is required", Refused(new() { ["files"] = "\n" }));
        Assert.Contains("\"d\" is not one of", Refused(new() { ["files"] = "x", ["only"] = "a\nd" }));
        Assert.Contains("at most 9", Refused(new() { ["files"] = "x", ["ports"] = "1\n10" }));
        Assert.Contains("control characters", Refused(new() { ["files"] = "x\ty" }));

        string Refused(Dictionary<string, string?> values) => Assert.Throws<ApiException>(() => ScriptArguments.Build(script, values)).Message;
    }

    [Fact]
    public void Describe_ShowsEveryArgument_AlsoWhenOneIsWrong()
    {
        ScriptConfig script = Script(
            new ScriptArgConfig { Name = "version", Required = true, Format = "--version={value}" },
            Arg("mode", EScriptArgType.Choice, "{value}", null, "--docker", "--source"),
            Arg("dry", EScriptArgType.Flag, "--dry-run"),
            new ScriptArgConfig { Name = "n", Type = EScriptArgType.Number, Format = "-n {value}", Min = 1.5m },
            Arg("name", EScriptArgType.Text, "--name={value}", "it's"));

        IReadOnlyList<ArgumentPreview> arguments = ScriptArguments.Describe(script, new Dictionary<string, string?> { ["dry"] = "true" });

        Assert.Equal(["", "", "--dry-run", "", "'--name=it'\\''s'"], arguments.Select(argument => argument.Text));
        Assert.Equal(["'--version=two words'", "--docker", "--dry-run", "-n 1.5", "'--name=it'\\''s'"], arguments.Select(argument => argument.Example));
        Assert.Equal(["version is required.", null, null, null, null], arguments.Select(argument => argument.Problem));
    }

    [Fact]
    public void ShellCommand_QuotesEverythingButTheHomeFolder()
    {
        ScriptConfig script = new() { Name = "S", Path = "~/my builds/build.sh" };
        ScriptCommand command = ScriptCommand.ForShell(script, NoRoot, ["--name=a b", "$HOME", "it's", "`x`", ""]);

        Assert.Equal("~/my builds", command.WorkingDirectory);
        Assert.Equal("""bash './build.sh' '--name=a b' '$HOME' 'it'\''s' '`x`' ''""", command.ShellText);
        Assert.Equal("""bash ./build.sh '--name=a b' '$HOME' 'it'\''s' '`x`' ''""", command.Display);

        script.WorkingDirectory = "/srv/x";
        Assert.Equal("bash ~/'my builds/build.sh'", ScriptCommand.ForShell(script, NoRoot, []).ShellText);

        script.Path = "relative.sh";
        Assert.Contains("projectsRoot", Assert.Throws<ApiException>(() => ScriptCommand.ForShell(script, NoRoot, [])).Message);
    }

    [Fact]
    public void WindowsCommand_UsesTheCmdTwin_AndRefusesWhatCmdWouldExpand()
    {
        string root = _app.Root;
        var paths = new ConfigPaths(root, root, IsRemote: false);
        ScriptConfig script = new() { Name = "S", Path = "tools/s.sh", WindowsPath = "tools/s.cmd" };

        ScriptCommand cmd = ScriptCommand.Local(script, paths, ["--only=a b"], isWindows: true);
        Assert.Equal(Path.Combine(root, "tools", "s.cmd"), cmd.Program);
        Assert.Equal(["--only=a b"], cmd.Args);
        Assert.Throws<ApiException>(() => ScriptCommand.Local(script, paths, ["a&calc"], isWindows: true));

        script.WindowsPath = null;
        Assert.Equal("bash", ScriptCommand.Local(script, paths, ["a&b"], isWindows: true).Program);
        Assert.Equal("tools", Path.GetFileName(ScriptCommand.Local(script, paths, [], isWindows: false).WorkingDirectory));
    }

    [Fact]
    public async Task LocalScript_RunsInItsFolder_WithExactArguments()
    {
        Directory.CreateDirectory(_app.PathOf("tools"));
        await File.WriteAllTextAsync(_app.PathOf("tools/s.sh"), "pwd; printf '<%s>' \"$@\"; echo \" $TOKEN\"; exit 4\n");
        _app.WriteConfig($$"""
            { "projects": [ { "id": "p", "name": "P", "rootPath": "{{_app.Root}}", "scripts": [
              { "id": "s", "name": "S", "path": "tools/s.sh", "env": { "TOKEN": "t-1" }, "args": [ { "name": "more", "type": "extra" } ] } ] } ] }
            """);
        ScriptService scripts = new(_app.Config, _app.Jobs, Sessions(), _app.NewEditor());
        var request = new ScriptRequest("p", "s", new Dictionary<string, string?> { ["more"] = """'a b' "$HOME" it\'s""" });

        Assert.Equal($"bash {_app.Root}/tools/s.sh 'a b' '$HOME' 'it'\\''s'", scripts.Preview(request).CommandLine);
        ScriptRun run = await scripts.RunAsync(request);
        JobInfo job = await _app.Jobs.WaitAsync(run.Job.Id);

        Assert.Equal(4, job.ExitCode);
        string output = _app.OutputOf(job.Id);
        Assert.Contains("/tools\n", output);
        Assert.Contains("<a b><$HOME><it's> t-1", output);
        Assert.DoesNotContain("t-1", job.CommandLine);

        Assert.Contains("no argument", scripts.Preview(request with { Args = new() { ["x"] = "1" } }).Problem);
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiException>(() => scripts.RunAsync(request with { Script = "nope" }))).Status);
    }

    [Fact]
    public async Task TestRun_RunsTheDraft_AfterTheChecksOfSaving()
    {
        await File.WriteAllTextAsync(_app.PathOf("s.sh"), "printf '<%s>' \"$@\"; echo \" $TOKEN\"\n");
        _app.WriteConfig($$"""
            { "projects": [ { "id": "p", "name": "P", "rootPath": "{{_app.Root}}", "scripts": [ { "id": "s", "path": "other.sh", "env": { "TOKEN": "t-1" } } ] } ] }
            """);
        ScriptService scripts = new(_app.Config, _app.Jobs, Sessions(), _app.NewEditor());
        _ = _app.Config.Current; // converts the file
        string before = await File.ReadAllTextAsync(_app.ProjectPath("p"));
        JsonObject Draft(string json) => (JsonObject)JsonNode.Parse(json)!;

        // Over a stored one: the masked value is the stored one. Nothing is saved.
        ScriptRun run = await scripts.TestRunAsync(new ScriptRequest("p", "s", new() { ["a"] = "x y" }, Draft("""
            { "path": "s.sh", "env": { "TOKEN": "********" }, "args": [ { "name": "a", "format": "--a {value}" } ] }
            """)));
        JobInfo job = await _app.Jobs.WaitAsync(run.Job.Id);
        Assert.Equal((0, "Test: s"), (job.ExitCode, job.Title));
        Assert.Contains("<--a><x y> t-1", _app.OutputOf(job.Id));

        // A new one.
        run = await scripts.TestRunAsync(new ScriptRequest("p", null, null, Draft("""{ "id": "new", "path": "s.sh", "args": [ { "name": "yes", "type": "fixed", "format": "--yes" } ] }""")));
        job = await _app.Jobs.WaitAsync(run.Job.Id);
        Assert.Contains("<--yes>", _app.OutputOf(job.Id));
        Assert.Equal(before, await File.ReadAllTextAsync(_app.ProjectPath("p")));

        // What could not be saved does not run.
        async Task<string> RefusedAsync(string? script, string draft) =>
            string.Join("; ", (await Assert.ThrowsAsync<ApiException>(() => scripts.TestRunAsync(new ScriptRequest("p", script, null, Draft(draft))))).Fields!.Select(field => $"{field.Field}: {field.Message}"));
        Assert.StartsWith("args[0].format: must hold", await RefusedAsync(null, """{ "id": "new", "path": "s.sh", "args": [ { "name": "a", "format": "--a" } ] }"""));
        Assert.StartsWith("id: is already used", await RefusedAsync(null, """{ "id": "s", "path": "s.sh" }"""));
        Assert.StartsWith("host: ", await RefusedAsync("s", """{ "host": "nowhere" }"""));
        Assert.StartsWith("path: The script does not exist", await RefusedAsync("s", """{ "path": "gone.sh" }"""));
    }

    private RemoteSessionService Sessions() =>
        new(new SshCommandBuilder(_app.Config), _app.Runner, new TailService(_app.Runner), _app.Jobs, _app.Config, new RunNotices(_app.Paths, NullLogger<RunNotices>.Instance));
}
