using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Ssh;
using Main.Features.Ssh.Alias;
using Main.Features.Ssh.Contracts;
using Main.Features.Transfer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Main.Tests;

/// <summary>From one PC to another: two apps with their own folders, home included.</summary>
public sealed class TransferTests : IDisposable
{
    private readonly Pc _old = new();
    private readonly Pc _new = new();

    public void Dispose()
    {
        _old.Dispose();
        _new.Dispose();
    }

    [Fact]
    public async Task EverythingArrives_AndASecondImportChangesNothing()
    {
        await SetUpOldPcAsync();
        ExportResult exported = await _old.Export.WriteAsync(new ExportRequest(_old.Files.Root, "setup", false));
        Assert.Equal(_old.Files.PathOf("setup.json"), exported.Path);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(exported.Path));
        }

        ImportRequest request = _new.Request(exported.Path);
        ImportPreview preview = await _new.Import.PreviewAsync(request);
        Assert.Empty(preview.Problems);
        Assert.False(preview.HasSetup);
        Assert.False(preview.ProjectsRoot.Exists);
        Assert.Equal([EChange.New, EChange.New], preview.Keys.Select(key => key.State));
        Assert.Equal("work", preview.Keys.Single(key => key.IsDefault).Name);
        Assert.False(File.Exists(_new.Files.Paths.ConfigFile)); // it was only a look

        ImportResult result = await _new.Import.ApplyAsync(request with { Fingerprint = preview.Fingerprint });

        Assert.True(result.Ok, Text(result));
        Assert.True(Directory.Exists(_new.Root));
        AppConfig config = _new.Files.Config.Current.Config;
        Assert.Equal(_new.Root, config.ProjectsRoot);
        Assert.Equal("pw-1", config.FindMysqlTarget("db")!.Password);
        Assert.Equal(("ak-2", "sk-3"), (config.S3!.AccessKey, config.S3.SecretKey));
        Assert.Equal("tk-4", config.FindProject("app")!.Scripts[0].Env["TOKEN"]);
        Assert.Equal("git@github.com-me:me/app.git", config.FindProject("app")!.Repos[0].Url);
        Assert.Equal("work", _new.Home.DefaultKey);
        foreach (string name in new[] { "work", "work.pub", "spare", "spare.pub", "known_hosts" })
        {
            Assert.Equal(File.ReadAllBytes(Path.Combine(_old.SshDir, name)), File.ReadAllBytes(Path.Combine(_new.SshDir, name)));
        }

        Assert.Empty(SshFiles.FindExposed(_new.Home));
        Assert.Contains($"IdentityFile \"{_new.Home.KeyFile("spare")}\"", File.ReadAllText(_new.Home.ConfigFile));
        Assert.Contains("sshf", File.ReadAllText(Path.Combine(_new.UserHome, ".zshrc")));

        // Nothing but the two folders of this PC may differ.
        JsonObject before = ExportService.ParseConfig(File.ReadAllText(_old.Files.Paths.ConfigFile)), after = ExportService.ParseConfig(File.ReadAllText(_new.Files.Paths.ConfigFile));
        before["projectsRoot"] = after["projectsRoot"]!.DeepClone();
        before["ssh"]!["dir"] = after["ssh"]!["dir"]!.DeepClone();
        Assert.Equal(before.ToJsonString(), after.ToJsonString());

        ImportPreview again = await _new.Import.PreviewAsync(request);
        Assert.All(again.Sections, section => Assert.Equal(EChange.Same, section.State));
        Assert.All(again.Keys, key => Assert.Equal(EChange.Same, key.State));
        Assert.Equal(EChange.Same, again.KnownHosts);
        ImportResult second = await _new.Import.ApplyAsync(request with { Fingerprint = again.Fingerprint });
        Assert.True(second.Ok, Text(second));
        Assert.Null(second.BackupDir);
        Assert.DoesNotContain(second.Steps.Where(step => step.Title != "SSH config"), step => step.State == EStepState.Done);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnExistingSetup_IsReplaced_AndKeptInTheBackup(bool keepOthers)
    {
        await SetUpOldPcAsync();
        _new.Files.WriteConfig($$"""
            { "projectsRoot": {{Json(_new.Files.Root)}}, "ssh": { "dir": {{Json(_new.SshDir)}} }, // mine
              "hosts": [ { "name": "box", "address": "other.example.com", "user": "me" }, { "name": "gone", "address": "gone.example.com", "user": "me" } ],
              "tools": { "mysql": "/my/mysql" } }
            """);
        await _new.Get<SshKeyService>().GenerateAsync("Work"); // the same name on a Mac or on Windows
        await _new.Get<SshKeyService>().GenerateAsync("mine");
        byte[] mine = File.ReadAllBytes(_new.Home.KeyFile("mine")), work = File.ReadAllBytes(_new.Home.KeyFile("Work"));
        string oldConfig = File.ReadAllText(_new.Files.Paths.ConfigFile);

        ImportRequest request = _new.Request(await ExportAsync()) with { ProjectsRoot = null, KeepOtherKeys = keepOthers };
        ImportPreview preview = await _new.Import.PreviewAsync(request);
        Assert.True(preview.HasSetup);
        Assert.Equal(_new.Files.Root, preview.ProjectsRoot.Value); // what this PC has already
        Assert.Equal(["mine"], preview.OtherKeys);
        Assert.Equal(EChange.Changed, preview.Keys.Single(key => key.Name == "work").State);
        SectionChange hosts = preview.Sections.Single(section => section.Name == "hosts");
        Assert.Equal((EChange.Changed, "github", "box", "gone"), (hosts.State, hosts.Added.Single(), hosts.Changed.Single(), hosts.Removed.Single()));

        ImportResult result = await _new.Import.ApplyAsync(request with { Fingerprint = preview.Fingerprint });

        Assert.True(result.Ok, Text(result));
        Assert.Equal(keepOthers ? ["mine", "spare", "work"] : ["spare", "work"], _new.Home.KeyNames());
        Assert.Equal("work", _new.Home.DefaultKey);
        Assert.Equal("/my/mysql", _new.Files.Config.Current.Config.Tools["mysql"]);
        Assert.Null(_new.Files.Config.Current.Config.FindHost("gone"));
        Assert.Equal(oldConfig, File.ReadAllText(Path.Combine(result.BackupDir!, "local.config.json")));
        Assert.Equal(mine, File.ReadAllBytes(Path.Combine(result.BackupDir!, "ssh", "mine")));
        Assert.Equal(work, File.ReadAllBytes(Path.Combine(result.BackupDir!, "ssh", "Work")));
        Assert.Empty(SshFiles.FindExposed(new SshHome(Path.Combine(result.BackupDir!, "ssh"))));
    }

    [Fact]
    public async Task AfterAFailedStep_TheSameImportGoesOn()
    {
        await SetUpOldPcAsync();
        ImportRequest request = _new.Request(await ExportAsync());
        File.WriteAllText(_new.SshDir, "a file where the folder should be");

        ImportResult failed = await _new.Import.ApplyAsync(request with { Fingerprint = (await _new.Import.PreviewAsync(request)).Fingerprint });

        Assert.False(failed.Ok);
        Assert.Equal(
            [EStepState.Skipped, EStepState.Done, EStepState.Done, EStepState.Failed, EStepState.Skipped, EStepState.Skipped, EStepState.Skipped],
            failed.Steps.Select(step => step.State));
        Assert.False(File.Exists(Path.Combine(_new.UserHome, ".zshrc")));

        File.Delete(_new.SshDir);
        ImportResult result = await _new.Import.ApplyAsync(request with { Fingerprint = (await _new.Import.PreviewAsync(request)).Fingerprint });

        Assert.True(result.Ok, Text(result));
        Assert.Equal([EStepState.Unchanged, EStepState.Unchanged], result.Steps.Skip(1).Take(2).Select(step => step.State));
        Assert.Equal(["spare", "work"], _new.Home.KeyNames());
    }

    [Fact]
    public async Task WhatCannotBeImported_IsSaidBeforeAnythingChanges()
    {
        await Assert.ThrowsAsync<ApiException>(() => _new.Import.PreviewAsync(_new.Request("{ \"hosts\": [] }")));
        await Assert.ThrowsAsync<ApiException>(() => _new.Import.PreviewAsync(_new.Request("no json")));
        ExportFile file = await _old.Export.CreateAsync();
        Assert.Contains("newer", (await Assert.ThrowsAsync<ApiException>(() => _new.Import.PreviewAsync(_new.Request((file with { Version = 99 }).ToJson())))).Message);

        ExportFile bad = file with { Ssh = file.Ssh with { Keys = [new ExportedKey("../x", "-----BEGIN x", "ssh-ed25519 AAAA"), new ExportedKey("ok", "nothing", "nothing")] } };
        ImportRequest request = _new.Request(bad.ToJson());
        ImportPreview preview = await _new.Import.PreviewAsync(request);
        Assert.Equal(2, preview.Problems.Count);
        await Assert.ThrowsAsync<ApiException>(() => _new.Import.ApplyAsync(request with { Fingerprint = preview.Fingerprint }));

        await Assert.ThrowsAsync<ApiException>(() => _new.Import.ApplyAsync(_new.Request(file.ToJson()) with { Fingerprint = "of another file" }));
        Assert.False(File.Exists(_new.Files.Paths.ConfigFile));
        Assert.False(Path.Exists(_new.SshDir));
    }

    [Fact]
    public async Task ExportIsSelfContained_AndAsksBeforeItOverwrites()
    {
        await SetUpOldPcAsync();
        string path = await ExportAsync();
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => _old.Export.WriteAsync(new ExportRequest(_old.Files.Root, "export.json", false)))).Status);
        await _old.Export.WriteAsync(new ExportRequest(_old.Files.Root, "export.json", true));

        JsonNode json = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("dcx-ops-export", json["format"]!.GetValue<string>());
        Assert.Equal(1, json["version"]!.GetValue<int>());
        Assert.Equal("sk-3", json["config"]!["s3"]!["secretKey"]!.GetValue<string>());
        Assert.Equal("sshf", json["ssh"]!["alias"]!["name"]!.GetValue<string>());

        ExportSummary summary = ExportService.Summarize(ExportFile.Parse(File.ReadAllText(path)));
        Assert.Equal((2, 1, 1, 1), (summary.Hosts, summary.Projects, summary.Scripts, summary.Repos));
        Assert.Contains(summary.Review, item => item is { Where: "projects/app/services/web/file", Value: "/var/log/app/*.log" });
        Assert.DoesNotContain(summary.Review, item => item.Value.Contains("tk-4"));
    }

    [Fact]
    public async Task OverHttp()
    {
        await SetUpOldPcAsync();
        HttpClient old = _old.Factory.CreateClient(), client = _new.Factory.CreateClient();
        HttpResponseMessage download = await old.PostAsync("/api/transfer/export/text", null);
        string content = (await download.Content.ReadFromJsonAsync<ExportText>(AppJson.Options))!.Json;
        Assert.Contains("PRIVATE KEY", content);
        Assert.False((await old.GetAsync("/api/transfer/export/text")).IsSuccessStatusCode);

        HttpResponseMessage answer = await client.PostAsJsonAsync("/api/transfer/import/preview", _new.Request(content), AppJson.Options);
        string preview = await answer.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.All(new[] { "pw-1", "ak-2", "sk-3", "tk-4", "PRIVATE KEY" }, secret => Assert.DoesNotContain(secret, preview));
    }

    // ---- pasted

    [Theory]
    [InlineData("as it is")]
    [InlineData("windows clipboard")]
    [InlineData("byte order mark")]
    [InlineData("spaces around")]
    public async Task PastedText_ArrivesLikeTheFile(string way)
    {
        await SetUpOldPcAsync();
        string text = File.ReadAllText(await ExportAsync());
        string pasted = way switch
        {
            "windows clipboard" => text.ReplaceLineEndings("\r\n"),
            "byte order mark" => "\uFEFF" + text,
            "spaces around" => "\r\n \u00A0\uFEFF\t" + text + "\n\n \u00A0\u200B",
            _ => text,
        };
        using var other = new Pc();

        foreach ((Pc pc, string source) in new[] { (_new, text), (other, pasted) })
        {
            ImportRequest request = pc.Request("{}") with { Content = source };
            ImportResult result = await pc.Import.ApplyAsync(request with { Fingerprint = (await pc.Import.PreviewAsync(request)).Fingerprint });
            Assert.True(result.Ok, Text(result));
        }

        foreach (string name in new[] { "work", "work.pub", "spare", "spare.pub", "known_hosts" })
        {
            byte[] original = File.ReadAllBytes(Path.Combine(_old.SshDir, name));
            Assert.Equal(original, File.ReadAllBytes(Path.Combine(_new.SshDir, name)));
            Assert.Equal(original, File.ReadAllBytes(Path.Combine(other.SshDir, name)));
        }

        Assert.Equal(
            File.ReadAllText(_new.Files.Paths.ConfigFile).Replace(_new.Files.Root, "X"),
            File.ReadAllText(other.Files.Paths.ConfigFile).Replace(other.Files.Root, "X"));
    }

    [Fact]
    public async Task DamagedText_SaysWhere_ButNotWhat()
    {
        await SetUpOldPcAsync();
        string text = File.ReadAllText(await ExportAsync());
        int key = text.IndexOf("PRIVATE KEY", StringComparison.Ordinal);

        foreach (int length in new[] { 1, key + 40, text.IndexOf("sk-3", StringComparison.Ordinal) + 2, text.TrimEnd().Length - 1 })
        {
            string message = await MessageAsync(text[..length]);
            Assert.Contains("ends too early", message);
            Assert.Contains($"line {text[..length].TrimEnd().Count(c => c == '\n') + 1}.", message);
        }

        // A line break in the middle of a key, as some programs make when they wrap.
        string wrapped = await MessageAsync("\uFEFF" + text.Insert(key + 40, "\r\n"));
        Assert.Matches(@"^The JSON is damaged at line \d+, column \d+\.", wrapped);
        Assert.DoesNotContain(text.Substring(key + 20, 15), wrapped);

        Assert.Contains("at line 2, column 10.", await MessageAsync("{\n  \"ä\": 1 x }"));
        Assert.Contains("no text", await MessageAsync(" \n"));
        Assert.Contains("not a DCX Ops export", await MessageAsync("[]"));
        Assert.Contains("at line 1, column", await MessageAsync("""{ "version": "sk-3" }"""));
        Assert.DoesNotContain("sk-3", await MessageAsync("""{ "version": "sk-3" }"""));
        Assert.DoesNotContain("sk-3", _new.Request("""{ "secret": "sk-3" }""").ToString());

        async Task<string> MessageAsync(string pasted) =>
            (await Assert.ThrowsAsync<ApiException>(() => _new.Import.PreviewAsync(_new.Request("{}") with { Content = pasted }))).Message;
    }

    [Fact]
    public async Task AVeryLargeExport_IsTaken_AndATooLargeOneRefused()
    {
        await SetUpOldPcAsync();
        ExportFile file = ExportFile.Parse(File.ReadAllText(await ExportAsync()));
        JsonObject config = (JsonObject)file.Config.DeepClone();
        config["fieldOfALaterVersion"] = new JsonArray(Enumerable.Range(0, 100_000).Select(i => (JsonNode)new JsonObject { ["name"] = $"entry {i}", ["value"] = "\"x\"\n" }).ToArray());
        string text = (file with { Config = config }).ToJson();
        Assert.InRange(text.Length, 5_000_000, ImportService.MaxLength);

        HttpClient client = _new.Factory.CreateClient();
        ImportRequest request = _new.Request("{}") with { Content = text };
        HttpResponseMessage answer = await client.PostAsJsonAsync("/api/transfer/import/preview", request, AppJson.Options);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        ImportPreview preview = (await answer.Content.ReadFromJsonAsync<ImportPreview>(AppJson.Options))!;
        Assert.True((await _new.Import.ApplyAsync(request with { Fingerprint = preview.Fingerprint })).Ok);
        Assert.Equal(File.ReadAllBytes(_old.Home.KeyFile("work")), File.ReadAllBytes(_new.Home.KeyFile("work")));

        string tooLarge = new(' ', ImportService.MaxLength + 1);
        Assert.Contains("20 MB", (await Assert.ThrowsAsync<ApiException>(() => _new.Import.PreviewAsync(request with { Content = tooLarge }))).Message);
    }

    // ---- another system

    [Theory]
    [InlineData("/Users/me/Documents/projects", false, "~/Documents/projects")]
    [InlineData("/Users/me/Documents/projects", true, @"~\Documents\projects")]
    [InlineData(@"C:\Users\me\work", false, "~/work")]
    [InlineData("/home/me/work", true, @"~\work")]
    [InlineData("~/projects", true, @"~\projects")]
    [InlineData(@"D:\work", false, "~/projects")]
    [InlineData("/srv/work", true, @"~\projects")]
    [InlineData("/home/me", false, "~")]
    public void ProjectsRoot_IsSuggestedAtTheSamePlace(string exported, bool isWindows, string expected) =>
        Assert.Equal(expected, ConfigPortability.SuggestProjectsRoot(exported, isWindows));

    private const string WindowsConfig = """
        { "projectsRoot": "C:\\work",
          "hosts": [ { "name": "box", "kind": "remote" } ],
          "projects": [ { "id": "app", "rootPath": "group\\app",
            "repos": [ { "folder": "group\\app", "url": "u" } ], "sharedRepos": [ "x\\y" ],
            "services": [ { "name": "s", "logSources": [ { "name": "f", "type": "file", "path": "logs\\*.log" } ] } ],
            "scripts": [ { "id": "a", "path": "tools\\run.sh", "windowsPath": "tools\\run.cmd" }, { "id": "b", "path": "C:\\own\\b.sh" }, { "id": "c", "host": "box", "path": "odd\\name.sh" } ] } ],
          "tools": { "docker": "C:\\docker.exe", "mysql": "D:\\mysql.exe" } }
        """;

    [Fact]
    public void FromWindowsToAMac_SeparatorsChange_AndProgramPathsStayBehind()
    {
        List<ReviewItem> review = [];
        JsonObject exported = ExportService.ParseConfig(WindowsConfig);
        JsonObject adapted = ConfigPortability.Adapt(
            exported, "~/work", "~/.dcx-ops/ssh", "~/.dcx-ops/ssh", (JsonObject)JsonNode.Parse("""{ "bash": "/my/bash" }""")!, false, path => path == @"D:\mysql.exe", review);

        AppConfig config = ExportService.ToConfig(adapted);
        ProjectConfig app = config.Projects[0];
        Assert.Equal(("~/work", "group/app", "group/app", "x/y"), (config.ProjectsRoot, app.RootPath, app.Repos[0].Folder, app.SharedRepos[0]));
        Assert.Equal(("tools/run.sh", @"tools\run.cmd", "logs/*.log"), (app.Scripts[0].Path, app.Scripts[0].WindowsPath, app.Services[0].LogSources[0].Path));
        Assert.Equal((@"C:\own\b.sh", @"odd\name.sh"), (app.Scripts[1].Path, app.Scripts[2].Path));
        Assert.Equal(["bash", "mysql"], config.Tools.Keys.Order());
        Assert.Equal("tools/docker", Assert.Single(review).Where);
        Assert.Contains(ConfigPortability.FindAbsolute(config), item => item.Where == "projects/app/scripts/b/path");
        Assert.Null(adapted["ssh"]);
        Assert.Contains(@"group\\app", exported.ToJsonString()); // the file itself is not changed
    }

    [Fact]
    public void ToWindows_PathsStay_AndTheSshFolderIsThisPcs()
    {
        JsonObject adapted = ConfigPortability.Adapt(
            ExportService.ParseConfig("""{ "projects": [ { "id": "a", "rootPath": "x/y" } ], "ssh": { "dir": "/opt/ssh", "defaultKey": "k" } }"""),
            @"C:\work", "~/.dcx-ops/ssh", "~/.dcx-ops/ssh", null, true, _ => false, []);

        AppConfig config = ExportService.ToConfig(adapted);
        Assert.Equal((@"C:\work", "x/y", "~/.dcx-ops/ssh", "k"), (config.ProjectsRoot, config.Projects[0].RootPath, config.Ssh.Dir, config.Ssh.DefaultKey));
    }

    [Fact]
    public async Task Keys_AreWrittenTheWayOpenSshReadsThem()
    {
        await SetUpOldPcAsync();
        string original = File.ReadAllText(_old.Home.KeyFile("work"));
        ExportFile file = ExportFile.Parse(File.ReadAllText(await ExportAsync()));
        file = file with { Ssh = file.Ssh with { Keys = file.Ssh.Keys.Select(key => key with { PrivateKey = key.PrivateKey.TrimEnd().ReplaceLineEndings("\r\n") }).ToList() } };
        ImportRequest request = _new.Request("\uFEFF" + file.ToJson());

        ImportResult result = await _new.Import.ApplyAsync(request with { Fingerprint = (await _new.Import.PreviewAsync(request)).Fingerprint });

        Assert.True(result.Ok, Text(result));
        Assert.Equal(original, File.ReadAllText(_new.Home.KeyFile("work")));
    }

    // ---- helpers

    private async Task SetUpOldPcAsync()
    {
        _old.Files.WriteConfig($$"""
            {
              // comments are not needed on the other PC
              "projectsRoot": {{Json(_old.Files.Root)}},
              "ssh": { "dir": {{Json(_old.SshDir)}} },
              "hosts": [ { "name": "box", "address": "box.example.com", "user": "me", "key": "spare" },
                         { "name": "github", "kind": "git", "sshAlias": "github.com-me", "address": "github.com", "user": "git" } ],
              "mysqlTargets": [ { "name": "db", "container": "db", "mode": "container", "password": "pw-1" } ],
              "s3": { "bucket": "dumps", "accessKey": "ak-2", "secretKey": "sk-3" },
              "fieldOfALaterVersion": { "x": 1.50 },
              "projects": [ { "id": "app", "name": "App", "rootPath": "app",
                "repos": [ { "folder": "app", "url": "git@github.com-me:me/app.git", "branch": "dev", "submodules": true } ],
                "services": [ { "name": "web", "logSources": [ { "name": "file", "type": "file", "path": "/var/log/app/*.log" } ] } ],
                "scripts": [ { "id": "s", "path": "run.sh", "env": { "TOKEN": "tk-4" } } ] } ],
            }
            """);
        await _old.Get<SshKeyService>().GenerateAsync("work");
        await _old.Get<SshKeyService>().GenerateAsync("spare");
        SshFiles.Write(_old.Home.KnownHostsFile, "github.com ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl\n");
        await _old.Get<AliasService>().ApplyAsync(new AliasRequest("sshf", false, [EAliasShell.Zsh]));
    }

    private async Task<string> ExportAsync() => (await _old.Export.WriteAsync(new ExportRequest(_old.Files.Root, "export.json", false))).Path;

    private static string Json(string text) => JsonSerializer.Serialize(text);

    private static string Text(ImportResult result) => string.Join("\n", result.Steps.Select(step => $"{step.Title}: {step.State} {step.Detail}"));

    private sealed class Pc : IDisposable
    {
        public Pc()
        {
            Directory.CreateDirectory(UserHome);
            Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                foreach ((string key, string? value) in Files.Settings)
                {
                    builder.UseSetting(key, value);
                }

                builder.ConfigureTestServices(services => services.AddSingleton<IShellEnvironmentReader>(new FakeShells(UserHome)));
            });
        }

        public TestApp Files { get; } = new();
        public WebApplicationFactory<Program> Factory { get; }
        public string UserHome => Files.PathOf("home");
        public string SshDir => Files.PathOf("ssh dir");
        public string Root => Files.PathOf("projects");
        public SshHome Home => SshHome.Of(Files.Config.Current.Config);
        public ExportService Export => Get<ExportService>();
        public ImportService Import => Get<ImportService>();

        public T Get<T>() where T : notnull => Factory.Services.GetRequiredService<T>();

        public ImportRequest Request(string source) => source.TrimStart('\uFEFF').StartsWith('/') || Path.IsPathFullyQualified(source)
            ? new ImportRequest(source, null, Root, true, SshDir, false, null)
            : new ImportRequest(null, source, Root, true, SshDir, false, null);

        public void Dispose()
        {
            Factory.Dispose();
            Files.Dispose();
        }
    }

    private sealed class FakeShells(string home) : IShellEnvironmentReader
    {
        public Task<ShellEnvironment> ReadAsync() => Task.FromResult(new ShellEnvironment(false, home, "zsh", []) { ZshDir = home });
    }
}
