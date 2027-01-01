using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Config;
using Main.Features.S3;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Main.Tests;

/// <summary>Relative paths, and changing the config file from the page.</summary>
public sealed class ConfigEditTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    private string Text => File.ReadAllText(_app.Paths.ConfigFile);

    // ---- the text

    [Fact]
    public void SetSection_LeavesEverythingElseAsItIs()
    {
        const string json = "{\r\n  // head\r\n  \"a\": { \"x\": [1, 2,], }, // about a\r\n  \"S3\": { \"bucket\": \"ü\" /* gone */ },\r\n  \"z\": \"}\", // last\r\n}\r\n";

        string changed = ConfigText.SetSection(json, "s3", new JsonObject { ["bucket"] = "ö\"" });

        Assert.Equal("{\r\n  // head\r\n  \"a\": { \"x\": [1, 2,], }, // about a\r\n  \"S3\": {\r\n    \"bucket\": \"ö\\\"\"\r\n  },\r\n  \"z\": \"}\", // last\r\n}\r\n", changed);
        Assert.Equal("ö\"", ConfigText.GetSection(changed, "s3")!["Bucket"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("{}\n", "{\n  \"n\": 1\n}\n")]
    [InlineData("{\n  // c\n}", "{\n  \"n\": 1\n\n  // c\n}")]
    [InlineData("{ \"a\": 1 }", "{\n  \"n\": 1, \"a\": 1 }")]
    public void SetSection_AddsAMissingOne(string json, string expected) =>
        Assert.Equal(expected, ConfigText.SetSection(json, "n", JsonValue.Create(1)));

    [Fact]
    public void ReplaceValues_ChangesOnlyThatPropertyAndSection()
    {
        const string json = """{ "hosts": [ { "key": "a", "name": "a" } ], "x": { "key": "a" } }""";
        Assert.Equal("""{ "hosts": [ { "key": "bb", "name": "a" } ], "x": { "key": "a" } }""", ConfigText.ReplaceValues(json, "key", "a", "bb", "hosts"));
        Assert.Equal("""{ "hosts": [ { "key": "bb", "name": "a" } ], "x": { "key": "bb" } }""", ConfigText.ReplaceValues(json, "key", "a", "bb"));
        Assert.Equal(["hosts/a", "x"], ConfigText.FindValues(json, "key", "a"));

        // Only in objects of one type, wherever that is said; not in what is around or inside them.
        const string typed = """{ "default": "a", "x": [ { "default": "a", "in": { "default": "a" }, "type": "Host" }, { "type": "text", "default": "a" }, { "name": "n", "type": "host", "default": "a" } ] }""";
        Assert.Equal("""{ "default": "a", "x": [ { "default": "bb", "in": { "default": "a" }, "type": "Host" }, { "type": "text", "default": "a" }, { "name": "n", "type": "host", "default": "bb" } ] }""",
            ConfigText.ReplaceValues(typed, "default", "a", "bb", ofType: "host"));
        Assert.Equal(["x/0", "x/n"], ConfigText.FindValues(typed, "default", "a", ofType: "host"));

        // "host" of a label is the name of an argument.
        const string labels = """{ "host": "a", "args": [ { "host": "a", "type": "HostLabel" }, { "type": "hostLabel", "name": "l", "host": "a" }, { "type": "docker", "name": "d", "host": "a" } ] }""";
        Assert.Equal("""{ "host": "bb", "args": [ { "host": "a", "type": "HostLabel" }, { "type": "hostLabel", "name": "l", "host": "a" }, { "type": "docker", "name": "d", "host": "bb" } ] }""",
            ConfigText.ReplaceValues(labels, "host", "a", "bb", exceptType: "hostLabel"));
        Assert.Equal(["", "args/d"], ConfigText.FindValues(labels, "host", "a", exceptType: "hostLabel"));
    }

    // ---- the file

    [Fact]
    public void Update_IsInUseAtOnce_AndKeepsTheOldFile()
    {
        _app.WriteConfig("""{ "projectsRoot": "/a" }""");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_app.Paths.ConfigFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        IConfigStore store = _app.Config;
        store.Update(text => text.Replace("/a", "/b")); // the same size

        Assert.Equal("/b", store.Config.ProjectsRoot);
        string backup = Assert.Single(Directory.GetFiles(_app.PathOf("backups")));
        Assert.Contains("/a", File.ReadAllText(backup));
        Assert.False(File.Exists(_app.Paths.ConfigFile + ".part"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_app.Paths.ConfigFile));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(backup));
        }
    }

    [Fact]
    public void Update_WritesNothingUnusable()
    {
        const string json = """{ "hosts": [ { "name": "a" } ] }""";
        _app.WriteConfig(json, asItIs: true);

        Assert.Equal(400, Assert.Throws<ApiException>(() => _app.Store.Update(_ => "{ nope")).Status);
        Assert.Equal(400, Assert.Throws<ApiException>(() => _app.Store.Update(_ => """{ "hosts": [ { "name": "" } ] }""")).Status);
        Assert.Throws<ApiException>(() => _app.Store.Update(_ => "{}", _ => throw ApiException.BadRequest("no")));
        Assert.Equal(json, Text);

        _app.WriteConfig("{ broken by hand");
        Assert.Equal(409, Assert.Throws<ApiException>(() => _app.Store.Update(_ => "{}")).Status);
        Assert.Equal("{ broken by hand", Text);
        Assert.False(Directory.Exists(_app.PathOf("backups")));
    }

    [Fact]
    public void Update_OfALinkedFile_ChangesWhatItPointsTo()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string real = Path.Combine(Directory.CreateDirectory(_app.PathOf("elsewhere")).FullName, "real.json");
        File.WriteAllText(real, "{}");
        File.CreateSymbolicLink(_app.Paths.ConfigFile, real);
        _app.Store.Update(text => ConfigText.SetSection(text, "projectsRoot", "/x"));

        Assert.NotNull(new FileInfo(_app.Paths.ConfigFile).LinkTarget);
        Assert.Contains("/x", File.ReadAllText(real));
    }

    // ---- s3

    [Fact]
    public void S3_KeepsASecretThatWasNotTouched()
    {
        _app.WriteConfig("""{ "s3": { "bucket": "old", "accessKey": "ak-1", "secretKey": "sk-1", "later": true } }""");
        var settings = new S3Settings(_app.Config, new S3Storage(_app.Config));

        settings.Save(new S3Form("http://localhost:9000/", null, " new ", SecretMask.Mask, null, "dumps", true));
        S3Config s3 = _app.Config.Current.Config.S3!;
        Assert.Equal(("new", "ak-1", "sk-1", "http://localhost:9000"), (s3.Bucket, s3.AccessKey, s3.SecretKey, s3.Endpoint));
        Assert.Contains("later", Text);
        Assert.DoesNotContain(SecretMask.Mask, Text);

        settings.Save(new S3Form("http://localhost:9000", null, "new", "ak-2", "sk-2", "dumps", true));
        Assert.Equal("sk-2", _app.Config.Current.Config.S3!.SecretKey);
        Assert.False(settings.Save(new S3Form("http://localhost:9000", null, "new", "ak-2", "", "dumps", true)).Configured);
    }

    [Fact]
    public async Task S3Test_SaysWhereItStopped()
    {
        var settings = new S3Settings(_app.Config, new S3Storage(_app.Config));
        S3TestResult result = await settings.TestAsync(new S3Form("http://127.0.0.1:1", null, "b", "ak", "sk", "", true), default);

        Assert.False(result.Ok);
        Assert.Equal(ECheckState.Failed, result.Checks[0].State);
        Assert.All(result.Checks.Skip(1), check => Assert.Equal(ECheckState.Skipped, check.State));
        await Assert.ThrowsAsync<ApiException>(() => settings.TestAsync(new S3Form("http://127.0.0.1:1", null, "", "ak", "sk", "", true), default));
    }

    // ---- paths

    [Fact]
    public void Paths_StartAtTheProjectsRoot_AbsoluteOnesStay()
    {
        var config = new AppConfig
        {
            ProjectsRoot = _app.Root,
            Hosts = [new HostConfig { Name = "far", ProjectsRoot = "~/work/" }, new HostConfig { Name = "bare" }, new HostConfig { Name = "abs", ProjectsRoot = "/srv" }],
        };
        var project = new ProjectConfig { RootPath = "apps/one" };

        ConfigPaths local = ConfigPaths.For(config, project, null);
        Assert.Equal(_app.PathOf("apps/one/tools/x.sh"), local.Resolve("tools/x.sh"));
        Assert.Equal(_app.PathOf("apps/two/x.sh"), local.Resolve("../two/x.sh"));
        Assert.Equal("/opt/x", local.Resolve("/opt/x"));
        Assert.Equal($"--dir={_app.Root}/dict", local.ExpandToken("--dir={projectsRoot}/dict"));
        Assert.Equal(_app.PathOf("x"), ConfigPaths.For(config, null, null).Resolve("x"));
        Assert.Equal("/elsewhere/x", ConfigPaths.For(config, new ProjectConfig { RootPath = "/elsewhere" }, null).Resolve("x"));

        ConfigPaths far = ConfigPaths.For(config, project, "far");
        Assert.Equal("~/work/ci/x.sh", far.Resolve("ci/x.sh"));
        Assert.Equal("~/work/x.sh", far.Resolve("./x.sh"));
        Assert.Equal("/x.sh", far.Resolve("/x.sh"));
        Assert.Throws<ApiException>(() => far.ExpandToken("{projectsRoot}"));
        Assert.Equal("/srv/a", ConfigPaths.For(config, project, "abs").ExpandToken("{projectsRoot}/a"));
        Assert.Throws<ApiException>(() => ConfigPaths.For(config, project, "bare").Resolve("x.sh"));
        Assert.Equal("~/x.sh", ConfigPaths.For(config, project, "bare").Resolve("~/x.sh"));

        config.ProjectsRoot = "";
        Assert.Equal(AppPaths.Expand("~/apps/one"), ConfigPaths.For(config, project, null).Root);
    }

    [Fact]
    public async Task ProjectsRoot_IsTheOnlyValueToChange_WhenTheFolderMoves()
    {
        foreach (string place in new[] { "here", "there" })
        {
            Directory.CreateDirectory(_app.PathOf($"{place}/app/tools"));
            Directory.CreateDirectory(_app.PathOf($"{place}/app/logs"));
            File.WriteAllText(_app.PathOf($"{place}/app/tools/a.sh"), "");
        }

        _app.WriteConfig($$"""
            {
              "projectsRoot": "{{_app.PathOf("here")}}",
              "hosts": [ { "name": "far", "projectsRoot": "~/work" } ],
              "projects": [ { "id": "p", "name": "P", "rootPath": "app",
                "services": [ { "name": "web", "logSources": [ { "name": "f", "type": "file", "path": "logs/*%DATE%.log" } ] } ],
                "scripts": [ { "id": "a", "name": "A", "path": "tools/a.sh" }, { "id": "b", "name": "B", "path": "tools/b.sh" }, { "id": "c", "name": "C", "host": "far", "path": "c.sh" } ] } ]
            }
            """);
        using WebApplicationFactory<Program> factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            foreach ((string key, string? value) in _app.Settings)
            {
                builder.UseSetting(key, value);
            }
        });
        HttpClient client = factory.CreateClient();

        HttpResponseMessage refused = await client.PutAsJsonAsync("/api/config/projects-root", new { path = _app.PathOf("nope") });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("There is no folder", await refused.Content.ReadAsStringAsync());

        HttpResponseMessage response = await client.PutAsJsonAsync("/api/config/projects-root", new { path = _app.PathOf("there") });
        PathReport report = (await response.Content.ReadFromJsonAsync<PathReport>(AppJson.Options))!;

        Assert.Equal(
            [("root", EPathState.Found), ("root", EPathState.Found), ("script", EPathState.Found), ("script", EPathState.Missing), ("script", EPathState.Remote), ("log", EPathState.Found)],
            report.Entries.Select(entry => (entry.Kind, entry.State)));
        Assert.All(report.Entries.Where(entry => entry.State == EPathState.Found), entry => Assert.StartsWith(_app.PathOf("there"), entry.Path));
        Assert.Contains("far:~/work/c.sh", report.Entries.Select(entry => entry.Path));
    }

    [Fact]
    public async Task WritingEndpoints_RefuseOtherPages()
    {
        _app.WriteConfig("{}", asItIs: true);
        using WebApplicationFactory<Program> factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            foreach ((string key, string? value) in _app.Settings)
            {
                builder.UseSetting(key, value);
            }
        });
        HttpClient client = factory.CreateClient();
        foreach ((HttpMethod method, string path) in new[]
                 {
                     (HttpMethod.Put, "/api/config/projects-root"), (HttpMethod.Put, "/api/s3"), (HttpMethod.Post, "/api/s3/test"), (HttpMethod.Post, "/api/ssh/hosts"),
                     (HttpMethod.Delete, "/api/ssh/hosts/x"), (HttpMethod.Post, "/api/ssh/keys/generate"), (HttpMethod.Post, "/api/ssh/keys/x/export"),
                 })
        {
            var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(new { }) };
            request.Headers.Add("Origin", "https://evil.example");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
        }

        Assert.Equal("{}", Text);
    }
}
