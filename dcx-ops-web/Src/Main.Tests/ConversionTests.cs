using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;

namespace Main.Tests;

/// <summary>A config of the version that kept everything in one file.</summary>
public sealed class ConversionTests : IDisposable
{
    private const string Old = """
        {
          // about this PC
          "projectsRoot": "/work", // stays
          "hosts": [ { "name": "pc", "kind": "local" }, { "name": "prod", "address": "p.example", "user": "me", "projectsRoot": "/srv" }, { "name": "box", "address": "b.example", "user": "me" } ],
          "later": { "x": 1 },
          "projects": [
            { "id": "shop", "name": "Shop", "rootPath": "shop", "futureProjectField": [1],
              "services": [
                { "name": "web", "container": "web-c", "ports": [1, 2], "futureServiceField": true, "logSources": [
                  { "name": "docker", "container": "web-c", "futureSourceField": "s" }, { "name": "file", "type": "file", "host": "pc", "path": "a/%DATE%.log" },
                  { "name": "live", "host": "prod", "container": "web-c" }, { "name": "extra", "host": "box", "container": "w" } ] },
                { "name": "db" } ],
              "scripts": [
                { "id": "up", "name": "Up", "role": "runDocker", "path": "up.sh", "args": [
                  { "name": "window", "type": "choice", "choices": ["auto"], "format": "--window={value}", "default": "auto" }, { "name": "dry", "type": "flag", "format": "--dry-run" }, { "name": "x", "format": "--x={value}" } ] },
                { "id": "down", "name": "Down", "role": "stop", "path": "down.sh", "group": "Mine" },
                { "id": "pull", "name": "Pull", "role": "sync", "path": "pull.sh" }, { "id": "tool", "role": "tool", "path": "t.sh" },
                { "id": "far", "host": "prod", "runner": "screen", "path": "far.sh", "env": { "TOKEN": "tk" } } ],
              "databases": ["shop-prod", "shop-local"],
              "environments": [ { "name": "prod", "futureEnvironmentField": 1, "endpoints": [ { "name": "api", "url": "https://x.example" } ] }, { "name": "dev", "deployed": false } ],
              "repos": [ { "folder": "shop", "url": "u" } ] },
            { "id": "empty" } ],
          "general": { "scripts": [ { "id": "g", "role": "logs", "path": "g.sh" } ] },
          "mysqlTargets": [ { "name": "shop-prod", "mode": "container", "host": "prod", "container": "m", "password": "pw" }, { "name": "shop-local", "mode": "container", "container": "m" } ]
        }
        """;

    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public void OldFile_IsConvertedOnce_AndNothingIsLost()
    {
        _app.WriteConfig(Old, asItIs: true);

        ConfigSnapshot snapshot = _app.Config.Current;

        Assert.Equal((EConfigStatus.Ok, null), (snapshot.Status, snapshot.Error));
        ProjectConfig shop = snapshot.Config.FindProject("shop")!;
        Assert.Equal([("local", EEnvironmentKind.Local, null), ("dev", EEnvironmentKind.Development, null), ("prod", EEnvironmentKind.Production, "prod"), ("box", EEnvironmentKind.Other, "box")],
            shop.Environments.Select(item => (item.Name, item.Kind, item.Host)));
        ServiceConfig web = shop.Services[0];
        Assert.Equal(("web-c", 2), (web.Local.Container, web.Local.Ports.Count));
        Assert.Equal(["docker", "file"], web.Local.LogSources.Select(source => source.Name));
        Assert.Equal(("live", "extra"), (web.In("prod")!.LogSources[0].Name, web.In("box")!.LogSources[0].Name));
        Assert.False(shop.FindEnvironment("dev")!.Deployed);
        Assert.Equal(["Run and stop", "Mine", "Repos", null, null], shop.Scripts.Select(script => script.Group));

        StartModeConfig mode = Assert.Single(shop.Modes);
        Assert.Equal(("docker", EServiceRuntime.Docker, EModeStartKind.Script, "up"), (mode.Id, mode.RunsIn, mode.Start!.Kind, mode.Start.Script));
        Assert.Null(mode.Start.Launcher); // the old file does not say how it is called
        Assert.Empty(mode.Start.OmitArgs);
        Assert.Equal((EProjectStopKind.Script, "down"), (shop.Stop!.Kind, shop.Stop.Script));
        Assert.Equal("prod", snapshot.Config.FindMysqlTarget("shop-prod")!.Environment);
        Assert.Null(snapshot.Config.FindMysqlTarget("shop-local")!.Environment);
        Assert.Equal("Run and stop", snapshot.Config.General.Scripts[0].Group);
        Assert.Single(snapshot.Config.FindProject("empty")!.Environments);

        // The rest of the main file is as the user wrote it; secrets and unknown fields are where they belong.
        string main = File.ReadAllText(_app.Paths.ConfigFile), project = File.ReadAllText(_app.ProjectPath("shop"));
        Assert.Contains("\"projectsRoot\": \"/work\", // stays", main);
        Assert.Contains("\"later\": { \"x\": 1 }", main);
        Assert.DoesNotContain("services", main);
        Assert.All(new[] { "futureProjectField", "futureServiceField", "futureSourceField", "futureEnvironmentField", "\"TOKEN\": \"tk\"" }, text => Assert.Contains(text, project));
        Assert.DoesNotContain("role", project);

        ConversionReport report = _app.Config.LastConversion!;
        ConvertedProject counts = report.Projects.Single(item => item.Id == "shop");
        Assert.Equal((4, 2, 4, 1, 5, 3, 1, 2), (counts.Environments, counts.Services, counts.LogSources, counts.Endpoints, counts.Scripts, counts.Arguments, counts.Repos, counts.Databases));
        Assert.Equal(["local", "box"], counts.EnvironmentsAdded.OrderDescending());
        Assert.Equal(Old, File.ReadAllText(Path.Combine(report.Backup!, "local.config.json")));

        DateTime written = File.GetLastWriteTimeUtc(_app.ProjectPath("shop"));
        _ = new ConfigStore(_app.Paths).Current;
        Assert.Equal(written, File.GetLastWriteTimeUtc(_app.ProjectPath("shop")));
        Assert.Single(Directory.GetDirectories(_app.PathOf("backups"), "before-conversion-*"));
    }

    [Fact]
    public void AgainWithTheOldFile_GivesTheSame_AndKeepsWhatWasThere()
    {
        _app.WriteConfig(Old);
        _ = _app.Config.Current;
        string first = File.ReadAllText(_app.ProjectPath("shop"));
        File.WriteAllText(_app.ProjectPath("shop"), first.Replace("\"Shop\"", "\"Changed since\""));

        Thread.Sleep(5);
        _app.WriteConfig(Old); // somebody puts the backup back
        Assert.Equal("Shop", _app.Config.Current.Config.FindProject("shop")!.Name);

        Assert.Equal(first, File.ReadAllText(_app.ProjectPath("shop")));
        Assert.Contains("Changed since", File.ReadAllText(Path.Combine(_app.Config.LastConversion!.Backup!, "projects", "shop.json")));
    }

    [Fact]
    public void OnlyTheEntriesOfTheOldKindAreConverted()
    {
        _app.WriteConfig("""{ "projects": [ { "id": "new" }, { "id": "old", "rootPath": "o", "services": [ { "name": "s", "container": "c" } ] }, { "id": "also", "databases": [] } ] }""");
        _app.WriteProject("new", """{ "id": "new", "name": "New" } // mine""");
        _app.WriteProject("also", """{ "id": "also", "name": "Also" }""");

        Assert.Equal(["New", "old", "Also"], _app.Config.Current.Config.Projects.Select(project => project.Name));
        Assert.Contains("// mine", File.ReadAllText(_app.ProjectPath("new")));
        Assert.Equal("c", _app.Config.Current.Config.FindProject("old")!.Services[0].Local.Container);
    }

    [Fact]
    public void AnUnusableOldFile_IsLeftAlone()
    {
        const string json = """{ "projects": [ { "id": "a", "rootPath": "x" }, { "id": "a", "rootPath": "y" } ] }""";
        _app.WriteConfig(json, asItIs: true);

        Assert.Equal(EConfigStatus.Invalid, _app.Config.Current.Status);
        Assert.Equal(json, File.ReadAllText(_app.Paths.ConfigFile));
        Assert.False(Directory.Exists(_app.PathOf("projects")));
    }

    [Fact]
    public void AChangeThatBringsAnOldConfig_ConvertsItToo()
    {
        ((IConfigStore)_app.Config).Update(_ => Old);
        Assert.Equal(2, _app.Config.Current.Config.Projects.Count);
        Assert.True(File.Exists(_app.ProjectPath("shop")));
        Assert.DoesNotContain("services", File.ReadAllText(_app.Paths.ConfigFile));
    }

    // ---- several files

    [Fact]
    public void ABrokenDefinition_HidesOnlyItsProject()
    {
        _app.WriteConfig("""{ "projects": [ { "id": "good" }, { "id": "bad" }, { "id": "gone" }, { "id": "twice" } ] }""");
        _app.WriteProject("good", """{ "id": "good" }""");
        _app.WriteProject("bad", """{ "id": "bad", "services": [ { "name": "s", "environments": [ { "environment": "local", "ports": ["x"] } ] } ] }""");
        _app.WriteProject("twice", """{ "services": [ { "name": "s" }, { "name": "s" } ] }""");

        ConfigSnapshot snapshot = _app.Config.Current;

        Assert.Equal((EConfigStatus.Ok, "good"), (snapshot.Status, Assert.Single(snapshot.Config.Projects).Id));
        Assert.Equal([EProjectFileState.Ok, EProjectFileState.Invalid, EProjectFileState.Missing, EProjectFileState.Invalid], snapshot.ProjectFiles.Select(file => file.State));
        Assert.Contains("ports", snapshot.ProjectFiles[1].Error);
        Assert.Contains("\"s\" is used twice", snapshot.ProjectFiles[3].Error);
        Assert.Equal(3, snapshot.Warnings.Count);

        _app.WriteProject("gone", """{ "name": "Back" }""");
        Assert.Equal("Back", _app.Config.Current.Config.FindProject("gone")!.Name); // seen without a change of the main file
    }

    [Fact]
    public void Edit_WritesAllFilesOrNone()
    {
        _app.WriteConfig("""{ "projects": [ { "id": "a" }, { "id": "b" } ] }""");
        _app.WriteProject("a", """{ "id": "a" }""");
        _app.WriteProject("b", """{ "id": "b" }""");
        string main = File.ReadAllText(_app.Paths.ConfigFile);

        void Change(ConfigDocuments files, string name)
        {
            files.ChangeProjects((_, text) => ConfigText.SetSection(text, "name", name));
            files.Main = ConfigText.SetSection(files.Main, "projectsRoot", "/x");
        }

        Assert.Throws<ApiException>(() => _app.Config.Edit(files => Change(files, "N"), _ => throw ApiException.BadRequest("no")));
        Assert.Throws<ApiException>(() => _app.Config.Edit(files => { Change(files, "N"); files.SetProject("b", """{ "services": 1 }"""); }));
        Assert.Equal("N", _app.Config.Edit(files => Change(files, "N"), dryRun: true).Config.Projects[1].Name);
        Assert.Equal(main, File.ReadAllText(_app.Paths.ConfigFile));
        Assert.Equal("""{ "id": "a" }""", File.ReadAllText(_app.ProjectPath("a")));

        if (!OperatingSystem.IsWindows())
        {
            // The last file cannot take its place: the first gets its old content back.
            File.SetUnixFileMode(_app.PathOf("projects"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Assert.ThrowsAny<Exception>(() => _app.Config.Edit(files => Change(files, "N")));
            File.SetUnixFileMode(_app.PathOf("projects"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Assert.Equal(main, File.ReadAllText(_app.Paths.ConfigFile));
        }

        _app.Config.Edit(files => Change(files, "N"));
        Assert.Equal(["N", "N"], _app.Config.Current.Config.Projects.Select(project => project.Name));
        Assert.Equal(["local.config", "project-a", "project-b"], Directory.GetFiles(_app.PathOf("backups")).Select(file => Path.GetFileName(file).Split(".2")[0]).Distinct().Order());
    }

    [Fact]
    public async Task ChangesAtTheSameTime_LoseNothing()
    {
        _app.WriteConfig("""{ "projects": [ { "id": "a" } ] }""");
        _app.WriteProject("a", """{ "id": "a" }""");
        var editor = _app.NewEditor();

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => i % 2 == 0
            ? (object)editor.Add("a", ["services"], new JsonObject { ["name"] = $"s{i}" }, false)
            : _app.Store.Update(text => ConfigText.SetSection(text, $"x{i}", i)))));

        Assert.Equal(10, _app.Config.Current.Config.Projects[0].Services.Count);
        Assert.Equal(10, ExportCount(File.ReadAllText(_app.Paths.ConfigFile)));

        static int ExportCount(string text) => text.Split("\"x").Length - 1;
    }

    [Theory]
    [InlineData("{ \"a\": 1, \"b\": { \"b\": 2 }, \"c\": 3 }", "{ \"a\": 1, \"c\": 3 }")]
    [InlineData("{ \"a\": 1, \"b\": 2 }", "{ \"a\": 1 }")]
    [InlineData("{ \"b\": 2 }", "{ }")]
    [InlineData("{ \"a\": 1 }", "{ \"a\": 1 }")]
    public void RemoveSection_TakesItsComma(string json, string expected) => Assert.Equal(expected, ConfigText.RemoveSection(json, "b"));
}
