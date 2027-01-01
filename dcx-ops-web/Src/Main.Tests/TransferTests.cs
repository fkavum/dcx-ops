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
        Assert.Equal(["prod", null], config.Hosts.Select(host => host.Label));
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
        Assert.Equal(2, json["version"]!.GetValue<int>());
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

    // ---- parts left out

    private const string S3Json = """{ "endpoint": "https://sentinel-endpoint.example.com", "region": "sentinel-region", "bucket": "sentinel-bucket", "accessKey": "sentinel-access", "secretKey": "sentinel-secret", "prefix": "sentinel-prefix/", "forcePathStyle": true }""";

    /// <summary>The usual old PC with S3 values that can be searched for, and copies of what is left out in a script's environment.</summary>
    private async Task SetUpForLeavingOutAsync()
    {
        await SetUpOldPcAsync();
        _old.Files.Config.Edit(files =>
        {
            files.Main = ConfigText.SetSection(files.Main, "s3", JsonNode.Parse(S3Json)!);
            string path = files.ConfigPathOf("app");
            JsonObject app = ExportService.ParseConfig(files.Read(path)!);
            app["scripts"]![0]!["env"]!["UPLOAD_SECRET"] = "sentinel-secret";
            app["scripts"]![0]!["env"]!["DEPLOY_KEY"] = File.ReadAllText(_old.Home.KeyFile("spare"));
            app["scripts"]![0]!["env"]!["DEPLOY_PUB"] = File.ReadAllText(_old.Home.PublicKeyFile("spare"));
            files.Write(path, ConfigDocuments.Format(app));
        });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task WhatIsLeftOut_IsNowhereInTheFile_InAllThreeWaysToExport(bool withoutSshKeys, bool withoutS3)
    {
        await SetUpForLeavingOutAsync();
        List<string> keyText = [], s3Text = ["sentinel-"];
        foreach (string name in new[] { "work", "spare" })
        {
            keyText.AddRange(File.ReadAllLines(_old.Home.KeyFile(name)).Where(line => line.Length > 0));
            keyText.Add(File.ReadAllText(_old.Home.PublicKeyFile(name)).Split(' ')[1]);
        }

        HttpClient client = _old.Factory.CreateClient();
        string query = $"?withoutSshKeys={withoutSshKeys}&withoutS3={withoutS3}";
        HttpResponseMessage answer = await client.PostAsync($"/api/transfer/export/text{query}", null);
        string text = (await answer.Content.ReadFromJsonAsync<ExportText>(AppJson.Options))!.Json;
        ExportResult written = await _old.Export.WriteAsync(new ExportRequest(_old.Files.Root, "less", false, withoutSshKeys, withoutS3));

        foreach (string content in new[] { text, File.ReadAllText(written.Path) })
        {
            Assert.All(keyText, line => Assert.Equal(!withoutSshKeys, content.Contains(line)));
            Assert.All(s3Text, value => Assert.Equal(!withoutS3, content.Contains(value)));
            JsonObject json = JsonNode.Parse(content)!.AsObject();
            Assert.Equal(3, json["version"]!.GetValue<int>());
            Assert.Equal(new[] { withoutSshKeys ? "sshKeys" : "", withoutS3 ? "s3" : "" }.Where(part => part != ""), json["omitted"]!.AsArray().Select(part => part!.ToString()));
            Assert.Equal(!withoutSshKeys, json["ssh"]!.AsObject().ContainsKey("keys"));
            Assert.Equal(!withoutS3, json["config"]!.AsObject().ContainsKey("s3"));

            // What stays with the hosts.
            Assert.Contains("\"key\": \"spare\"", content);
            Assert.Equal("work", json["ssh"]!["defaultKey"]!.ToString());
            Assert.Contains("github.com ssh-ed25519", json["ssh"]!["knownHosts"]!.ToString());
            Assert.Equal("sshf", json["ssh"]!["alias"]!["name"]!.ToString());
            Assert.Contains("pw-1", content);
        }

        ExportSummary summary = (await client.GetFromJsonAsync<ExportSummary>($"/api/transfer/export{query}", AppJson.Options))!;
        Assert.Equal((!withoutS3, withoutSshKeys ? 0 : 2), (summary.S3, summary.Keys.Count));
        Assert.Equal((withoutSshKeys, withoutS3), (summary.Omitted.Contains("sshKeys"), summary.Omitted.Contains("s3")));
        Assert.Equal(withoutSshKeys, summary.Review.Any(item => item.Where == "projects/app/scripts/s/env/DEPLOY_KEY"));
        Assert.Equal(withoutSshKeys, summary.Review.Any(item => item.Where == "projects/app/scripts/s/env/DEPLOY_PUB"));
        Assert.Equal(withoutS3, summary.Review.Any(item => item.Where == "projects/app/scripts/s/env/UPLOAD_SECRET"));
        Assert.DoesNotContain(summary.Review, item => item.Where.StartsWith("hosts/"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task LeftOutParts_OnAnEmptyPc_AreLeftToDo(bool withoutSshKeys, bool withoutS3)
    {
        await SetUpForLeavingOutAsync();
        (ImportPreview preview, ImportResult result) = await ImportAsync((await _old.Export.CreateAsync(withoutSshKeys, withoutS3)).ToJson());

        Assert.True(result.Ok, Text(result));
        Assert.Equal((withoutSshKeys, withoutS3), (preview.Omitted.Any(part => part.Name == "sshKeys"), preview.Omitted.Any(part => part.Name == "s3")));
        AppConfig config = _new.Files.Config.Current.Config;
        Assert.Equal(["box", "github"], config.Hosts.Select(host => host.Name));
        Assert.Equal("spare", config.FindHost("box")!.Key);
        Assert.Equal("app", Assert.Single(config.Projects).Id);
        Assert.Equal(withoutSshKeys ? [] : ["spare", "work"], _new.Home.KeyNames());
        Assert.Equal(withoutS3, config.S3 == null);
        Assert.Contains("sshf", File.ReadAllText(Path.Combine(_new.UserHome, ".zshrc")));
        Assert.Contains("github.com ssh-ed25519", File.ReadAllText(_new.Home.KnownHostsFile));
        Assert.Contains("Host box", File.ReadAllText(_new.Home.ConfigFile));

        Assert.Equal(withoutSshKeys, result.Todo.Any(item => item.Text.StartsWith("box: the ssh key \"spare\"") && item.Link == "/general/hosts"));
        Assert.Equal(withoutSshKeys, result.Todo.Any(item => item.Text.StartsWith("github: no ssh key yet. The other PC used the key \"work\"")));
        Assert.Equal(withoutS3, result.Todo.Any(item => item.Link == "/general/settings#s3"));
        Assert.Equal(withoutS3, result.Todo.Any(item => item.Text.Contains("CHANGE_ME") && item.Text.Contains("UPLOAD_SECRET")));
        Assert.Equal(withoutSshKeys, result.Steps.Single(step => step.Title == "SSH keys").State == EStepState.Skipped);
        Assert.Equal(withoutS3, result.Steps.Any(step => step is { Title: "S3 storage", State: EStepState.Skipped }));

        if (withoutSshKeys)
        {
            // What the other pages say about it, and that the first key helps the host without one of its own.
            SshStatus status = _new.Get<SshSetupService>().GetStatus();
            Assert.Null(status.Error);
            Assert.True(status.ConfigUpToDate);
            Assert.Equal(("spare", false), (status.Hosts[0].Key, status.Hosts[0].HasKey));
            Assert.Contains("\"spare\"", Assert.Throws<ApiException>(() => _new.Get<ISshCommandBuilder>().BuildCommand("box", "true")).Message);
            await _new.Get<SshKeyService>().GenerateAsync("first");
            Assert.Equal("first", _new.Home.DefaultKey);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task LeftOutParts_OfAPcThatHasThem_StayAsTheyAre(bool withoutSshKeys, bool withoutS3)
    {
        await SetUpForLeavingOutAsync();
        const string ownS3 = """{ "bucket": "mine", "accessKey": "my-access", "secretKey": "my-secret", "endpoint": "https://my.example.com" }""";
        _new.Files.WriteConfig($$"""{ "projectsRoot": {{Json(_new.Files.Root)}}, "ssh": { "dir": {{Json(_new.SshDir)}} }, "hosts": [ { "name": "gone", "address": "gone.example.com", "user": "me" } ], "s3": {{ownS3}} }""");
        await _new.Get<SshKeyService>().GenerateAsync("mine");
        await _new.Get<SshKeyService>().GenerateAsync("spare"); // another one with a name that the other PC uses too
        const string trusted = "gone.example.com ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl\n";
        SshFiles.Write(_new.Home.KnownHostsFile, trusted);
        Dictionary<string, byte[]> before = new[] { "mine", "mine.pub", "spare", "spare.pub" }.ToDictionary(name => name, name => File.ReadAllBytes(Path.Combine(_new.SshDir, name)));

        string text = (await _old.Export.CreateAsync(withoutSshKeys, withoutS3)).ToJson();
        // Another folder and "do not keep" must not matter for keys that the file does not hold.
        ImportRequest request = _new.Request(text) with { SshDir = withoutSshKeys ? _new.Files.PathOf("elsewhere") : _new.SshDir };
        (ImportPreview preview, ImportResult result) = await ImportAsync(text, request);

        Assert.True(result.Ok, Text(result));
        AppConfig config = _new.Files.Config.Current.Config;
        Assert.Equal(["box", "github"], config.Hosts.Select(host => host.Name));
        Assert.Equal(withoutSshKeys, preview.SshDirIsFixed);
        if (withoutSshKeys)
        {
            Assert.Empty(preview.OtherKeys);
            Assert.Equal(EChange.New, preview.KnownHosts);
            Assert.Equal(["mine", "spare"], _new.Home.KeyNames());
            Assert.All(before, file => Assert.Equal(file.Value, File.ReadAllBytes(Path.Combine(_new.SshDir, file.Key))));
            Assert.Equal((_new.SshDir, "mine"), (config.Ssh.Dir, config.Ssh.DefaultKey));
            Assert.False(Path.Exists(_new.Files.PathOf("elsewhere")));
            string knownHosts = File.ReadAllText(_new.Home.KnownHostsFile);
            Assert.StartsWith(trusted, knownHosts);
            Assert.Contains("github.com ssh-ed25519", knownHosts);
            Assert.DoesNotContain(result.Todo, item => item.Text.Contains("ssh key"));
        }
        else
        {
            Assert.Equal(["spare", "work"], _new.Home.KeyNames());
        }

        JsonNode s3 = ExportService.ParseConfig(File.ReadAllText(_new.Files.Paths.ConfigFile))["s3"]!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(withoutS3 ? ownS3 : S3Json), s3));
        Assert.DoesNotContain(result.Todo, item => item.Link == "/general/settings#s3");

        (preview, result) = await ImportAsync(text, request);
        Assert.All(preview.Sections, section => Assert.Equal(EChange.Same, section.State));
        Assert.Equal(EChange.Same, preview.KnownHosts);
        Assert.Null(result.BackupDir);
        Assert.DoesNotContain(result.Steps.Where(step => step.Title != "SSH config"), step => step.State == EStepState.Done);
    }

    [Theory]
    [InlineData("ssh", false)]
    [InlineData("ssh", true)]
    [InlineData("keys", false)]
    [InlineData("keys", true)]
    [InlineData("knownHosts", false)]
    [InlineData("knownHosts", true)]
    [InlineData("s3", false)]
    [InlineData("s3", true)]
    public async Task PartsThatAreMissingOrNull_CountAsLeftOut(string part, bool isNull)
    {
        await SetUpForLeavingOutAsync();
        _new.Files.WriteConfig($$"""{ "ssh": { "dir": {{Json(_new.SshDir)}} }, "s3": { "bucket": "mine" } }""");
        await _new.Get<SshKeyService>().GenerateAsync("mine");
        SshFiles.Write(_new.Home.KnownHostsFile, "mine\n");
        JsonObject json = JsonNode.Parse(File.ReadAllText(await ExportAsync()))!.AsObject();
        JsonObject parent = part switch { "ssh" => json, "s3" => json["config"]!.AsObject(), _ => json["ssh"]!.AsObject() };
        Assert.True(parent.Remove(part));
        if (isNull)
        {
            parent[part] = null;
        }

        (_, ImportResult result) = await ImportAsync(json.ToJsonString());

        Assert.True(result.Ok, Text(result));
        bool keysStay = part is "ssh" or "keys";
        Assert.Equal(keysStay ? ["mine"] : ["spare", "work"], _new.Home.KeyNames());
        Assert.Equal(part == "s3" ? "mine" : "sentinel-bucket", _new.Files.Config.Current.Config.S3!.Bucket);
        Assert.Equal(part != "s3" && (keysStay || part == "knownHosts"), File.ReadAllText(_new.Home.KnownHostsFile).StartsWith("mine\n"));
    }

    [Fact]
    public async Task AFullExport_StaysReadableForOlderApps_AndSaysWhenThereIsNoS3()
    {
        await SetUpOldPcAsync();
        ExportFile full = await _old.Export.CreateAsync();
        Assert.Equal(2, full.Version);
        Assert.DoesNotContain("\"omitted\"", full.ToJson());

        _old.Files.WriteConfig($$"""{ "ssh": { "dir": {{Json(_old.SshDir)}} } }""");
        string text = (await _old.Export.CreateAsync()).ToJson();
        Assert.Equal("s3", JsonNode.Parse(text)!["empty"]![0]!.ToString());
        _new.Files.WriteConfig($$"""{ "ssh": { "dir": {{Json(_new.SshDir)}} }, "s3": { "bucket": "mine" } }""");
        (ImportPreview preview, ImportResult result) = await ImportAsync(text);
        Assert.True(result.Ok, Text(result));
        Assert.Empty(preview.Omitted);
        Assert.Null(_new.Files.Config.Current.Config.S3); // the import replaces everything, also with nothing
    }

    [Fact]
    public async Task Notifications_TravelOrStayAway_LikeTheOtherParts()
    {
        const string channel = """{ "name": "Phone", "type": "telegram", "botToken": "1234567890:sentinel-token", "chatId": "42" }""";
        const string own = """{ "channels": [ { "name": "Mine", "type": "discord", "webhookUrl": "https://discord.com/api/webhooks/1/own" } ] }""";
        _old.Files.WriteConfig($$"""
            { "ssh": { "dir": {{Json(_old.SshDir)}} }, "notifications": { "channels": [ {{channel}} ] },
              "general": { "scripts": [ { "id": "s", "path": "s.sh", "env": { "BOT": "1234567890:sentinel-token" } } ] } }
            """);
        HttpClient client = _old.Factory.CreateClient();
        ExportSummary all = (await client.GetFromJsonAsync<ExportSummary>("/api/transfer/export", AppJson.Options))!, less = (await client.GetFromJsonAsync<ExportSummary>("/api/transfer/export?withoutNotifications=true", AppJson.Options))!;
        Assert.Equal((1, 0), (all.Channels, less.Channels));
        Assert.Empty(all.Omitted);
        Assert.Equal(["notifications"], less.Omitted);
        Assert.Contains(less.Review, item => item.Where == "general/scripts/s/env/BOT");

        // In the file, in all ways to export: complete, and with nothing of it.
        string full = (await _old.Export.CreateAsync()).ToJson();
        Assert.Contains("sentinel-token", full);
        Assert.Equal(2, JsonNode.Parse(full)!["version"]!.GetValue<int>());
        ExportResult written = await _old.Export.WriteAsync(new ExportRequest(_old.Files.Root, "less", false, WithoutNotifications: true));
        HttpResponseMessage answer = await client.PostAsync("/api/transfer/export/text?withoutNotifications=true", null);
        string text = (await answer.Content.ReadFromJsonAsync<ExportText>(AppJson.Options))!.Json;
        Assert.All(new[] { text, File.ReadAllText(written.Path) }, content =>
        {
            Assert.DoesNotContain("sentinel-token", content);
            Assert.DoesNotContain("Phone", content);
            Assert.Equal("notifications", JsonNode.Parse(content)!["omitted"]!.AsArray().Single()!.ToString());
            Assert.Equal(3, JsonNode.Parse(content)!["version"]!.GetValue<int>());
        });

        // Left out, and in a file from before there were notifications: what this PC has stays.
        JsonNode older = JsonNode.Parse(text)!;
        older.AsObject().Remove("omitted");
        older["version"] = 2;
        foreach (string file in new[] { text, older.ToJsonString() })
        {
            _new.Files.WriteConfig($$"""{ "ssh": { "dir": {{Json(_new.SshDir)}} }, "notifications": {{own}} }""");
            (ImportPreview preview, ImportResult result) = await ImportAsync(file);
            Assert.True(result.Ok, Text(result));
            Assert.Contains("Mine", preview.Omitted.Single(part => part.Name == "notifications").Effect);
            Assert.Equal("Mine", _new.Files.Config.Current.Config.Notifications!.Channels.Single().Name);
            Assert.Equal(EStepState.Skipped, result.Steps.Single(step => step.Title == "Notifications").State);
        }

        // In it: replaced as a whole. The other PC had none: the same.
        (_, ImportResult whole) = await ImportAsync(full);
        Assert.True(whole.Ok, Text(whole));
        Assert.Equal("1234567890:sentinel-token", _new.Files.Config.Current.Config.Notifications!.Channels.Single().BotToken);
        _old.Files.WriteConfig($$"""{ "ssh": { "dir": {{Json(_old.SshDir)}} } }""");
        string none = (await _old.Export.CreateAsync()).ToJson();
        Assert.Contains("notifications", JsonNode.Parse(none)!["empty"]!.AsArray().Select(part => part!.ToString()));
        await ImportAsync(none);
        Assert.Null(_new.Files.Config.Current.Config.Notifications);

        // On a PC without any it is left to do.
        (_, ImportResult bare) = await ImportAsync(text);
        Assert.Contains(bare.Todo, item => item.Link == "/general/settings#notifications");
    }

    [Fact]
    public async Task BackupSchedules_ArriveSwitchedOff()
    {
        static string Config(string dir, string ssh, bool on, int keep) => $$"""
            { "projectsRoot": {{Json(dir)}}, "ssh": { "dir": {{Json(ssh)}} }, "s3": { "bucket": "b", "accessKey": "access-key-1", "secretKey": "secret-key-1" }, "notifications": { "channels": [ { "name": "Phone" } ] },
              "mysqlTargets": [
                { "name": "a", "database": "x", "backup": { "enabled": {{(on ? "true" : "false")}}, "schedule": { "kind": "daily", "time": "04:00" }, "upload": true, "keepLast": {{keep}}, "notify": { "enabled": true, "channels": ["Phone"] } } },
                { "name": "b", "database": "x", "backup": { "enabled": false } }, { "name": "c", "database": "x" } ] }
            """;
        _old.Files.WriteConfig(Config(_old.Files.Root, _old.SshDir, true, 5));

        foreach (ExportFile file in new[] { await _old.Export.CreateAsync(), await _old.Export.CreateAsync(withoutSshKeys: true, withoutS3: true, withoutNotifications: true) })
        {
            File.Delete(_new.Files.Paths.ConfigFile);
            for (int i = 0; i < 2; i++) // the second time nothing changes, and it is still to be done
            {
                (_, ImportResult result) = await ImportAsync(file.ToJson());
                Assert.True(result.Ok, Text(result));
                BackupConfig backup = _new.Files.Config.Current.Config.FindMysqlTarget("a")!.Backup!;
                Assert.Equal((false, true, 5, "04:00", "Phone"), (backup.Enabled, backup.Upload, backup.KeepLast, backup.Schedule.Time, backup.Notify!.Channels!.Single()));
                Assert.StartsWith("1 backup schedule was imported switched off: a.", result.Todo.Single(item => item.Link == "/general/databases").Text);
                Assert.True(i == 0 || result.BackupDir == null);
            }
        }

        // One that runs here already goes on, but not with other rules or another server.
        _new.Files.WriteConfig(Config(_new.Root, _new.SshDir, true, 5));
        string text = (await _old.Export.CreateAsync()).ToJson();
        (_, ImportResult same) = await ImportAsync(text);
        Assert.True(_new.Files.Config.Current.Config.FindMysqlTarget("a")!.Backup!.Enabled);
        Assert.DoesNotContain(same.Todo, item => item.Link == "/general/databases");
        _new.Files.WriteConfig(Config(_new.Root, _new.SshDir, true, 6));
        await ImportAsync(text);
        Assert.False(_new.Files.Config.Current.Config.FindMysqlTarget("a")!.Backup!.Enabled);
    }

    /// <summary>As text; with a request of its own, the text in it is used.</summary>
    private async Task<(ImportPreview Preview, ImportResult Result)> ImportAsync(string text, ImportRequest? request = null)
    {
        request ??= _new.Request("{}") with { Content = text };
        ImportPreview preview = await _new.Import.PreviewAsync(request);
        Assert.Empty(preview.Problems);
        return (preview, await _new.Import.ApplyAsync(request with { Fingerprint = preview.Fingerprint }));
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
        ConfigConversion.Result converted = ConfigConversion.Convert(WindowsConfig, _ => false, DateTime.UtcNow); // it is of an earlier version
        JsonObject exported = ExportFile.Assemble(ExportService.ParseConfig(converted.Main), converted.Projects.Select(project => new ExportedProject(project.Key, project.Value)));
        JsonObject adapted = ConfigPortability.Adapt(
            exported, "~/work", "~/.dcx-ops/ssh", "~/.dcx-ops/ssh", (JsonObject)JsonNode.Parse("""{ "bash": "/my/bash" }""")!, false, path => path == @"D:\mysql.exe", review);

        AppConfig config = ExportService.ToConfig(adapted);
        ProjectConfig app = config.Projects[0];
        Assert.Equal(("~/work", "group/app", "group/app", "x/y"), (config.ProjectsRoot, app.RootPath, app.Repos[0].Folder, app.SharedRepos[0]));
        Assert.Equal(("tools/run.sh", @"tools\run.cmd", "logs/*.log"), (app.Scripts[0].Path, app.Scripts[0].WindowsPath, app.Services[0].Local.LogSources[0].Path));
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

    // ---- projects in files of their own

    [Fact]
    public async Task VersionOne_IsStillImported()
    {
        const string old = """
            { "format": "dcx-ops-export", "version": 1, "source": { "os": "macOs", "osDescription": "", "computer": "old", "projectsRoot": "/Users/me/work" },
              "ssh": { "defaultKey": null, "keys": [], "knownHosts": "", "alias": null },
              "config": { "projectsRoot": "/Users/me/work", "hosts": [ { "name": "prod", "address": "p.example", "user": "me" } ],
                "projects": [ { "id": "shop", "name": "Shop", "rootPath": "shop", "later": 1, "environments": [ { "name": "prod" } ],
                  "services": [ { "name": "web", "container": "c", "ports": [1], "logSources": [ { "name": "far", "host": "prod", "container": "c" } ] } ],
                  "scripts": [ { "id": "up", "role": "runDocker", "path": "up.sh" } ] } ] } }
            """;
        ImportRequest request = _new.Request(old);
        ImportPreview preview = await _new.Import.PreviewAsync(request);
        Assert.Equal((1, 1), (preview.Contents.Projects, preview.Contents.Scripts));
        ImportResult result = await _new.Import.ApplyAsync(request with { Fingerprint = preview.Fingerprint });

        Assert.True(result.Ok, Text(result));
        ProjectConfig shop = Assert.Single(_new.Files.Config.Current.Config.Projects);
        Assert.Equal(("c", "far", "prod", "docker"), (shop.Services[0].Local.Container, shop.Services[0].In("prod")!.LogSources[0].Name, shop.FindEnvironment("prod")!.Host, shop.Modes[0].Id));
        Assert.Contains("\"later\"", File.ReadAllText(_new.Files.ProjectPath("shop")));
        Assert.DoesNotContain("services", File.ReadAllText(_new.Files.Paths.ConfigFile));
    }

    [Fact]
    public async Task RepositoryDefinitions_ComeAlong_AsACopyUntilTheRepositoryIsThere()
    {
        Directory.CreateDirectory(_old.Files.PathOf("shop"));
        const string definition = """{ "id": "shop", "name": "Shop", "rootPath": "shop", "repos": [ { "folder": "shop", "url": "u" } ], "later": { "a": 1 } }""";
        File.WriteAllText(_old.Files.PathOf("shop/dcx-ops.project.json"), definition);
        _old.Files.WriteConfig($$"""
            { "projectsRoot": {{Json(_old.Files.Root)}}, "ssh": { "dir": {{Json(_old.SshDir)}} },
              "projects": [ { "id": "plain", "note": 1 }, { "id": "shop", "file": "shop/dcx-ops.project.json" } ] }
            """);
        _old.Files.WriteProject("plain", """{ "id": "plain", "name": "Plain", "rootPath": "plain" }""");
        // This one is only on the new PC.
        _new.Files.WriteConfig($$"""{ "ssh": { "dir": {{Json(_new.SshDir)}} }, "projects": [ { "id": "gone" } ] }""");
        _new.Files.WriteProject("gone", """{ "id": "gone" }""");
        ImportRequest request = _new.Request(await ExportAsync());

        ImportPreview preview = await _new.Import.PreviewAsync(request);
        Assert.Contains(preview.Review, item => item.Where == "projects/shop" && item.Note.Contains("copy"));
        Assert.Equal(["gone"], preview.Sections.Single(section => section.Name == "projects").Removed);
        ImportResult result = await _new.Import.ApplyAsync(request with { Fingerprint = preview.Fingerprint });

        Assert.True(result.Ok, Text(result));
        ConfigSnapshot snapshot = _new.Files.Config.Current;
        Assert.Equal(["Plain", "Shop"], snapshot.Config.Projects.Select(project => project.Name));
        Assert.Equal([EProjectFileState.Ok, EProjectFileState.Copy], snapshot.ProjectFiles.Select(file => file.State));
        Assert.False(Directory.Exists(Path.Combine(_new.Root, "shop"))); // or it could not be cloned
        Assert.Contains("\"note\"", File.ReadAllText(_new.Files.Paths.ConfigFile));
        Assert.False(File.Exists(_new.Files.ProjectPath("gone")));
        Assert.True(File.Exists(Path.Combine(result.BackupDir!, "projects", "gone.json")));
        ImportResult again = await _new.Import.ApplyAsync(request with { Fingerprint = preview.Fingerprint });
        Assert.Equal(EStepState.Unchanged, again.Steps.Single(step => step.Title == "Config").State);

        // The repository arrives, with a newer version.
        Directory.CreateDirectory(Path.Combine(_new.Root, "shop"));
        File.WriteAllText(Path.Combine(_new.Root, "shop/dcx-ops.project.json"), definition.Replace("\"Shop\"", "\"Shop 2\""));
        Assert.Equal("Shop 2", _new.Files.Config.Current.Config.FindProject("shop")!.Name);
        Assert.Equal(EProjectFileState.Ok, _new.Files.Config.Current.ProjectFiles[1].State);
        Assert.Contains((await _new.Import.PreviewAsync(request)).Review, item => item.Note.Contains("another version"));

        // Round trip: what the new PC exports is the same again.
        ExportFile back = await _new.Export.CreateAsync();
        Assert.Equal(2, back.Version);
        Assert.Equal(["plain", "shop"], back.Projects.Select(project => project.Id));
    }

    // ---- helpers

    private async Task SetUpOldPcAsync()
    {
        _old.Files.WriteConfig($$"""
            {
              // comments are not needed on the other PC
              "projectsRoot": {{Json(_old.Files.Root)}},
              "ssh": { "dir": {{Json(_old.SshDir)}} },
              "hosts": [ { "name": "box", "address": "box.example.com", "user": "me", "key": "spare", "label": "prod" },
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
        public string Root => Files.PathOf("work");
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
