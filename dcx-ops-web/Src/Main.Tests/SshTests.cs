using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh;
using Main.Features.Ssh.Contracts;

namespace Main.Tests;

public sealed class SshTests : IDisposable
{
    private const string SampleData = "AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl"; // GitHub's public host key

    private readonly TestApp _app = new();
    private readonly SshCommandBuilder _commands;
    private readonly SshFolder _folder;
    private readonly SshSetupService _setup;
    private readonly SshKeyService _keys;
    private readonly SshHostSettings _hosts;

    public SshTests()
    {
        _commands = new SshCommandBuilder(_app.Config);
        _folder = new SshFolder(_app.Config);
        _keys = new SshKeyService(_folder, _app.Config, _app.Runner);
        _hosts = new SshHostSettings(_app.Config, _folder);
        _setup = new SshSetupService(_app.Config, _folder, _app.Runner, _app.Tools, _commands, _app.Paths);
        WriteHosts("""
            { "name": "local", "kind": "local" },
            { "name": "box", "sshAlias": "build-box", "address": "box.example.com", "port": 2222, "user": "me" },
            { "name": "prod", "address": "CHANGE_ME.example.com", "user": "CHANGE_ME" },
            { "name": "github", "kind": "git", "sshAlias": "github.com-me", "address": "github.com", "user": "git" }
            """);
    }

    private string Dir => _app.PathOf("my ssh");
    private SshHome Home => new(Dir);

    public void Dispose() => _app.Dispose();

    private void WriteHosts(string hosts) => _app.WriteConfig($$"""{ "ssh": { "dir": "{{Dir}}" }, "hosts": [ {{hosts}} ] }""");

    [Fact]
    public void Commands_AreExact()
    {
        ProcessSpec local = _commands.BuildCommand("local", "echo 'a b' | wc -c");
        Assert.Equal("bash", local.Program);
        Assert.Equal(["-c", "echo 'a b' | wc -c"], local.Args);
        Assert.Equal(local.Args, _commands.BuildCommand(null, "echo 'a b' | wc -c").Args);

        Assert.False(Directory.Exists(Dir));
        _app.FakeSshDir("my ssh");
        ProcessSpec remote = _commands.BuildCommand("box", "echo 'a b' \"$HOME\"");
        Assert.Equal("ssh", remote.Program);
        Assert.Equal(
            ["-F", Path.Combine(Dir, "config"), "-o", "BatchMode=yes", "build-box",
                """PATH="$PATH:/opt/homebrew/bin:/usr/local/bin" bash -c 'echo '\''a b'\'' "$HOME"'"""],
            remote.Args);

        Assert.True(_commands.IsLocal(""));
        Assert.True(_commands.IsLocal("local"));
        Assert.False(_commands.IsLocal("box"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("config")]
    [InlineData("id_dcx_ops")]
    public void Commands_BeforeTheSetup_SayWhereToDoIt(string? onlyFile)
    {
        if (onlyFile != null)
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(Path.Combine(Dir, onlyFile), "");
        }

        Assert.Contains("General / Hosts / SSH", Assert.Throws<ApiException>(() => _commands.BuildCommand("box", "true")).Message);
    }

    [Theory]
    [InlineData("nope", "not in the config")]
    [InlineData("prod", "address is not set")]
    [InlineData("github", "git server")]
    public void Commands_ForUnusableHosts_SayWhy(string host, string message) =>
        Assert.Contains(message, Assert.Throws<ApiException>(() => _commands.BuildCommand(host, "true")).Message);

    /// <summary>ssh gives its last argument to a login shell; "sh -c" stands in for it here.</summary>
    [Theory]
    [InlineData("plain")]
    [InlineData("it's \"quoted\" $HOME `id` $(id) \\ * ; & | # ! %")]
    [InlineData("two\nlines\tand tab")]
    [InlineData("'")]
    [InlineData("")]
    public async Task Values_SurviveTheTripThroughBothShells(string value)
    {
        _app.FakeSshDir("my ssh");
        string remoteText = _commands.BuildCommand("box", $"printf %s {Shell.Quote(value)}").Args[^1];
        CapturedResult result = await _app.Runner.CaptureAsync(new ProcessSpec("/bin/sh", "-c", remoteText), TimeSpan.FromSeconds(10));
        Assert.Equal(value, result.StdOut);
    }

    [Fact]
    public void ShellQuoting()
    {
        Assert.Equal("'it'\\''s'", Shell.Quote("it's"));
        Assert.Equal("~/'my builds/a.sh'", Shell.QuotePath("~/my builds/a.sh"));
        Assert.Equal("'/opt/~/x'", Shell.QuotePath("/opt/~/x"));
        Assert.Equal("'docker' 'logs' 'a b'", Shell.Join("docker", "logs", "a b"));
    }

    [Fact]
    public void Config_IsExact()
    {
        _app.FakeSshDir("my ssh");
        AppConfig config = _app.Config.Current.Config;
        config.FindHost("github")!.Key = "work";
        string expected = $"""
            # Written by DCX Ops from "hosts" in its config file. Changes made here are overwritten.

            Host build-box
                HostName box.example.com
                Port 2222
                User me
                IdentityFile "{Dir}/id_dcx_ops"

            Host github.com-me
                HostName github.com
                Port 22
                User git
                IdentityFile "{Dir}/work"

            Host * !build-box !github.com-me
                IdentityFile "{Dir}/id_dcx_ops"

            Host *
                IdentitiesOnly yes
                IdentityAgent none
                UserKnownHostsFile "{Dir}/known_hosts"
                StrictHostKeyChecking yes
                UpdateHostKeys no
                ConnectTimeout 10
                ServerAliveInterval 30
                ServerAliveCountMax 4
                IgnoreUnknown WarnWeakCrypto
                WarnWeakCrypto no

            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), SshConfigText.Generate(config, Home));
    }

    [Theory]
    [InlineData("a b", "h.example.com", "me")]
    [InlineData("*", "h.example.com", "me")]
    [InlineData("-oProxyCommand=id", "h.example.com", "me")]
    [InlineData("a", "h.example.com\\n ProxyCommand id", "me")]
    [InlineData("a", "-oProxyCommand=id", "me")]
    [InlineData("a", "h.example.com", "me\\nHost *")]
    public void Config_LeavesOutValuesThatWouldBeMoreThanAValue(string alias, string address, string user)
    {
        WriteHosts($$"""{ "name": "x", "sshAlias": "{{alias}}", "address": "{{address}}", "user": "{{user}}" }""");
        Assert.DoesNotContain("HostName", SshConfigText.Generate(_app.Config.Current.Config, Home));
        Assert.Throws<ApiException>(() => _commands.BuildCommand("x", "true"));
    }

    /// <summary>The real ssh reads the file as it was meant.</summary>
    [Fact]
    public async Task Config_IsUnderstoodBySsh()
    {
        await _keys.GenerateAsync("one");
        await _keys.GenerateAsync("two");
        await _hosts.SaveAsync("github", Form("github") with { Kind = EHostKind.Git, SshAlias = "github.com-me", Address = "github.com", User = "git", Key = "two" });
        await _folder.WriteConfigAsync();
        string[] lines = await AskAsync("build-box");
        Assert.Contains("hostname box.example.com", lines);
        Assert.Contains("port 2222", lines);
        Assert.Contains("identitiesonly yes", lines);
        Assert.Contains($"userknownhostsfile {Home.KnownHostsFile}", lines);

        // Exactly one key each: ssh would offer every IdentityFile that applies.
        Assert.Equal([$"identityfile {Home.KeyFile("one")}"], lines.Where(IsKey));
        Assert.Equal([$"identityfile {Home.KeyFile("two")}"], (await AskAsync("github.com-me")).Where(IsKey));
        Assert.Equal([$"identityfile {Home.KeyFile("one")}"], (await AskAsync("me@elsewhere.example.com")).Where(IsKey));

        static bool IsKey(string line) => line.StartsWith("identityfile ");
    }

    [Fact]
    public async Task WithoutAKey_SshIsNotLeftToUseThePcsOwn()
    {
        await _folder.WriteConfigAsync();
        Assert.Equal(["identityfile none"], (await AskAsync("build-box")).Where(line => line.StartsWith("identityfile")));
    }

    [Fact]
    public async Task Keys_AreCreatedPrivate_WithNamesOfTheirOwn()
    {
        await _keys.GenerateAsync("lab");
        await _keys.GenerateAsync("servers");
        SshStatus status = _setup.GetStatus();

        Assert.Equal(["lab", "servers"], status.Keys.Select(key => key.Name));
        Assert.Equal([true, false], status.Keys.Select(key => key.IsDefault)); // the first one stays it
        Assert.Equal(["box", "prod", "github"], status.Keys[0].UsedBy);
        Assert.StartsWith("ssh-ed25519 ", status.Keys[0].PublicKey);
        Assert.NotEqual(status.Keys[0].Fingerprint, status.Keys[1].Fingerprint);
        Assert.True(status.ConfigUpToDate);
        Assert.Empty(status.Exposed);
        AssertMode(Dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        AssertMode(Home.KeyFile("lab"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        AssertMode(Home.ConfigFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        CapturedResult shown = await _app.Runner.CaptureAsync(new ProcessSpec("ssh-keygen", "-l", "-f", Home.PublicKeyFile("lab")), TimeSpan.FromSeconds(10));
        Assert.Contains(status.Keys[0].Fingerprint, shown.StdOut);
    }

    [Theory]
    [InlineData("", 400)]
    [InlineData("../x", 400)]
    [InlineData("a.pub", 400)]
    [InlineData("-x", 400)]
    [InlineData("Config", 400)]
    [InlineData("known_hosts", 400)]
    [InlineData("NUL", 400)]
    [InlineData("LAB", 409)]
    public async Task KeyNames_ThatCannotBeUsed_AreRefused(string name, int status)
    {
        await _keys.GenerateAsync("lab");
        Assert.Equal(status, (await Assert.ThrowsAsync<ApiException>(() => _keys.GenerateAsync(name))).Status);
        Assert.Equal(["lab"], Home.KeyNames());
    }

    /// <summary>The folder as the version with a single key left it.</summary>
    [Fact]
    public async Task TheSingleKeyOfBefore_IsAKeyLikeAnyOther()
    {
        Directory.CreateDirectory(Dir);
        await RunKeygenAsync("-t", "ed25519", "-N", "", "-f", Path.Combine(Dir, "id_dcx_ops"));
        byte[] before = File.ReadAllBytes(Path.Combine(Dir, "id_dcx_ops"));

        SshKeyInfo key = Assert.Single(_setup.GetStatus().Keys);
        Assert.Equal(("id_dcx_ops", true), (key.Name, key.IsDefault));

        await _keys.GenerateAsync("another");
        Assert.Equal("id_dcx_ops", _setup.GetStatus().Keys.Single(item => item.IsDefault).Name);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Dir, "id_dcx_ops")));
        Assert.Contains($"IdentityFile \"{Home.KeyFile("id_dcx_ops")}\"", File.ReadAllText(Home.ConfigFile));
    }

    [Fact]
    public async Task RenamedKey_IsFollowedByItsHosts_AndStaysTheDefault()
    {
        await _keys.GenerateAsync("one");
        await _keys.GenerateAsync("two");
        await _hosts.SaveAsync("box", Form("box") with { SshAlias = "build-box", Address = "box.example.com", Port = 2222, User = "me", Key = "two" });
        string fingerprint = _setup.GetStatus().Keys[1].Fingerprint;

        await _keys.RenameAsync("two", "lab");
        await _keys.RenameAsync("one", "servers");
        SshStatus status = _setup.GetStatus();

        Assert.Equal(["lab", "servers"], status.Keys.Select(key => key.Name));
        Assert.Equal(fingerprint, status.Keys[0].Fingerprint);
        Assert.Equal(["box"], status.Keys[0].UsedBy);
        Assert.True(status.Keys[1].IsDefault);
        Assert.True(status.ConfigUpToDate);
        Assert.Contains($"IdentityFile \"{Home.KeyFile("lab")}\"", File.ReadAllText(Home.ConfigFile));
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => _keys.RenameAsync("lab", "servers"))).Status);
    }

    [Fact]
    public async Task Delete_IsRefusedWhileAHostUsesTheKey()
    {
        await _keys.GenerateAsync("one");
        await _keys.GenerateAsync("two");
        ApiException e = await Assert.ThrowsAsync<ApiException>(() => _keys.DeleteAsync("one"));
        Assert.Equal(409, e.Status);
        Assert.Contains("box, prod, github", e.Message);

        await _keys.SetDefaultAsync("two");
        await _keys.DeleteAsync("one");
        Assert.Equal(["two"], Home.KeyNames());
        Assert.False(File.Exists(Home.KeyFile("one")));
    }

    [Fact]
    public async Task Export_CopiesTheExactFiles_AndAsksBeforeOverwriting()
    {
        await _keys.GenerateAsync("lab");
        string target = Directory.CreateDirectory(_app.PathOf("usb stick")).FullName;

        Assert.Equal([Path.Combine(target, "lab.pub")], _keys.Export("lab", new ExportKeyRequest(target, false, false)).Files);
        Assert.False(File.Exists(Path.Combine(target, "lab")));
        Assert.Equal(409, Assert.Throws<ApiException>(() => _keys.Export("lab", new ExportKeyRequest(target, true, false))).Status);
        Assert.False(File.Exists(Path.Combine(target, "lab")));

        _keys.Export("lab", new ExportKeyRequest(target, true, true));
        Assert.Equal(File.ReadAllBytes(Home.KeyFile("lab")), File.ReadAllBytes(Path.Combine(target, "lab")));
        Assert.Equal(File.ReadAllBytes(Home.PublicKeyFile("lab")), File.ReadAllBytes(Path.Combine(target, "lab.pub")));
        AssertMode(Path.Combine(target, "lab"), UnixFileMode.UserRead | UnixFileMode.UserWrite);

        Assert.Equal(400, Assert.Throws<ApiException>(() => _keys.Export("lab", new ExportKeyRequest(_app.PathOf("nope"), true, false))).Status);
        Assert.Equal(400, Assert.Throws<ApiException>(() => _keys.Export("lab", new ExportKeyRequest(Dir, true, true))).Status);
    }

    [Fact]
    public async Task Hosts_AreAdded_Renamed_AndRemoved_AndTheSshConfigFollows()
    {
        _app.WriteConfig($$"""
            {
              // my hosts
              "ssh": { "dir": "{{Dir}}" },
              "hosts": [ { "name": "local", "kind": "local" }, { "name": "box", "address": "a.example.com", "user": "me", "later": 1 } ],
              "projects": [ /* keep */ { "id": "p" } ]
            }
            """);
        _app.WriteProject("p", """{ "id": "p", /* mine */ "scripts": [ { "id": "s", "host": "box", "path": "/x.sh", "env": { "host": "box" } } ] }""");
        await _hosts.SaveAsync(null, Form("new") with { Address = "n.example.com", User = "root", ProjectsRoot = "~/projects" });
        Assert.Contains("HostName n.example.com", File.ReadAllText(Home.ConfigFile));

        await _hosts.SaveAsync("box", Form("lab") with { Address = "b.example.com", User = "me" });
        string text = File.ReadAllText(_app.Paths.ConfigFile);
        Assert.Contains("// my hosts", text);
        Assert.Contains("/* keep */", text);
        Assert.Contains("\"later\": 1", text);
        Assert.Equal("""{ "id": "p", /* mine */ "scripts": [ { "id": "s", "host": "lab", "path": "/x.sh", "env": { "host": "box" } } ] }""", File.ReadAllText(_app.ProjectPath("p")));
        Assert.Contains("Host lab\n    HostName b.example.com", File.ReadAllText(Home.ConfigFile));

        ApiException used = await Assert.ThrowsAsync<ApiException>(() => _hosts.RemoveAsync("lab"));
        Assert.Contains("projects/p/scripts/s", used.Message);
        await _hosts.RemoveAsync("new");
        Assert.Equal(["local", "lab"], _app.Config.Current.Config.Hosts.Select(host => host.Name));
        Assert.DoesNotContain("n.example.com", File.ReadAllText(Home.ConfigFile));
    }

    [Fact]
    public async Task ALabel_IsKeptAndCleared_AlsoThatOfThisPc()
    {
        await _hosts.SaveAsync(null, Form("new") with { Address = "n.example.com", User = "root", Label = " prod " });
        Assert.Equal("prod", LabelOf("new"));
        await _hosts.SaveAsync("new", Form("newer") with { Address = "n.example.com", User = "root", Label = "prod" });
        Assert.Equal("prod", LabelOf("newer"));
        Assert.Equal("prod", _setup.GetStatus().Hosts.Single(host => host.Name == "newer").Label);

        // This PC has no other settings, and stays an entry of its kind.
        string sshConfig = File.ReadAllText(Home.ConfigFile);
        _hosts.SetLabel("local", "laptop");
        _hosts.SetLabel("newer", "dev");
        Assert.Equal(("laptop", EHostKind.Local, "dev"), (LabelOf("local"), _app.Config.Current.Config.FindHost("local")!.Kind, LabelOf("newer")));
        Assert.Equal(sshConfig, File.ReadAllText(Home.ConfigFile));
        Assert.True(_setup.GetStatus().ConfigUpToDate);

        _hosts.SetLabel("local", " ");
        await _hosts.SaveAsync("newer", Form("newer") with { Address = "n.example.com", User = "root", Label = "" });
        Assert.DoesNotContain("\"label\"", File.ReadAllText(_app.Paths.ConfigFile));

        string? LabelOf(string name) => _app.Config.Current.Config.FindHost(name)!.Label;
    }

    [Fact]
    public async Task Hosts_WithUnusableValues_AreRefused_AndNothingIsWritten()
    {
        string before = File.ReadAllText(_app.Paths.ConfigFile);
        HostForm good = Form("new") with { Address = "n.example.com", User = "root" };
        foreach ((HostForm form, string message) in new[]
                 {
                     (good with { Name = " " }, "name"),
                     (good with { Name = "box" }, "already a host"),
                     (good with { Address = null }, "address"),
                     (good with { User = "a b" }, "not allowed"),
                     (good with { Port = 70000 }, "port"),
                     (good with { SshAlias = "build-box" }, "already used"),
                     (good with { Key = "nope" }, "no key"),
                     (good with { Key = "../x" }, "letters"),
                     (good with { ProjectsRoot = "projects" }, "start with"),
                     (good with { Kind = EHostKind.Local }, "This PC"),
                     (good with { Label = "my prod" }, "The label \"my prod\" may only hold"),
                     (good with { Label = new string('x', 33) }, "at most 32"),
                 })
        {
            Assert.Contains(message, (await Assert.ThrowsAsync<ApiException>(() => _hosts.SaveAsync(null, form))).Message);
        }

        await Assert.ThrowsAsync<ApiException>(() => _hosts.SaveAsync("local", good));
        await Assert.ThrowsAsync<ApiException>(() => _hosts.RemoveAsync("nope"));
        Assert.Contains("may only hold", Assert.Throws<ApiException>(() => _hosts.SetLabel("local", "a/b")).Message);
        Assert.Equal(404, Assert.Throws<ApiException>(() => _hosts.SetLabel("nope", "prod")).Status);
        Assert.Equal(before, File.ReadAllText(_app.Paths.ConfigFile));
    }

    [Fact]
    public async Task ABrokenConfigFile_StopsEveryChange()
    {
        _app.WriteConfig("{ broken");
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => _folder.WriteConfigAsync())).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => _keys.GenerateAsync("x"))).Status);
        Assert.Equal("{ broken", File.ReadAllText(_app.Paths.ConfigFile));
    }

    [Fact]
    public async Task ExposedFiles_AreFound_AndCorrected()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await _keys.GenerateAsync("lab");
        File.SetUnixFileMode(Home.KeyFile("lab"), UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        Assert.Equal([Home.KeyFile("lab")], _setup.GetStatus().Exposed);

        await _folder.WriteConfigAsync();
        Assert.Empty(_setup.GetStatus().Exposed);
    }

    [Fact]
    public async Task Import_TakesAKeyWithoutPassphrase_AndRefusesOthers()
    {
        string plain = _app.PathOf("plain"), locked = _app.PathOf("locked"), text = _app.PathOf("text");
        await RunKeygenAsync("-t", "rsa", "-b", "2048", "-m", "PEM", "-N", "", "-f", plain);
        await RunKeygenAsync("-t", "ed25519", "-N", "secret", "-f", locked);
        File.WriteAllText(text, "hello");
        File.WriteAllText(plain, File.ReadAllText(plain).Replace("\n", "\r\n")); // came by way of Windows

        Assert.Contains("passphrase", await RefusalAsync(new("k", null, locked, null, null)));
        Assert.Contains("without .pub", await RefusalAsync(new("k", null, plain + ".pub", null, null)));
        Assert.Contains("not a private key", await RefusalAsync(new("k", null, text, null, null)));
        Assert.Contains("no file", await RefusalAsync(new("k", null, _app.PathOf("nope"), null, null)));
        Assert.Contains("missing", await RefusalAsync(new("k", null, null, File.ReadAllText(plain + ".pub"), null)));
        Assert.Contains("do not belong together", await RefusalAsync(new("k", null, plain, null, locked + ".pub")));
        Assert.Contains("not one line", await RefusalAsync(new("k", null, plain, "hello", null)));
        Assert.Empty(_setup.GetStatus().Keys);

        await _keys.ImportAsync(new("from-path", null, plain, null, null));
        await _keys.ImportAsync(new("pasted", File.ReadAllText(plain).Trim(), null, $"{File.ReadAllText(plain + ".pub").Trim()} my comment\r\n", null));
        IReadOnlyList<SshKeyInfo> keys = _setup.GetStatus().Keys;
        string fingerprint = PublicKey.Parse(File.ReadAllText(plain + ".pub"))!.Fingerprint;
        Assert.All(keys, key => Assert.Equal(fingerprint, key.Fingerprint));
        Assert.EndsWith("my comment", keys[1].PublicKey);
        AssertMode(Home.KeyFile("pasted"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Assert.DoesNotContain(Directory.GetFiles(Dir), file => file.Contains(".new"));

        async Task<string> RefusalAsync(AddKeyRequest request) => (await Assert.ThrowsAsync<ApiException>(() => _keys.ImportAsync(request))).Message;
    }

    [Fact]
    public async Task ThePcsOwnSshFolder_IsRefused()
    {
        _app.WriteConfig("""{ "ssh": { "dir": "~/.ssh" } }""");
        Assert.Contains("belongs to this PC", _setup.GetStatus().Error);
        await Assert.ThrowsAsync<ApiException>(() => _folder.WriteConfigAsync());
    }

    [Fact]
    public async Task Trust_NeedsTheKeysOfAScan()
    {
        await Assert.ThrowsAsync<ApiException>(() => _setup.TrustAsync("box", ["SHA256:made-up"]));
        Assert.False(File.Exists(Home.KnownHostsFile));
    }

    [Fact]
    public void KnownHosts_ReplacesOnlyTheHost()
    {
        var key = new PublicKey("ssh-ed25519", SampleData);
        Assert.Equal("SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU", key.Fingerprint);

        string text = HostKeys.Replace("", "[a.example.com]:2222", [key]);
        text = HostKeys.Replace(text, "b.example.com", [new PublicKey("ssh-rsa", SampleData), key]);
        text = HostKeys.Replace(text, "b.example.com", [key]);

        Assert.Equal($"[a.example.com]:2222 ssh-ed25519 {SampleData}\nb.example.com ssh-ed25519 {SampleData}\n", text);
        Assert.Equal([key], HostKeys.Find(text, "[a.example.com]:2222"));
        Assert.Empty(HostKeys.Find(text, "a.example.com"));
    }

    /// <summary>What the PC's known_hosts says of a server at box.example.com:2222 or 127.0.0.1 that shows an ed25519 and an rsa key.</summary>
    [Theory]
    [InlineData("box.example.com", 2222, "[box.example.com]:2222 {ed}", EKnownByPc.Same, "[box.example.com]:2222")]
    [InlineData("Box.Example.com", 22, "other,box.example.com {ed}", EKnownByPc.Same, "box.example.com")]
    [InlineData("box.example.com", 22, "*.example.com {ed}", EKnownByPc.Same, "box.example.com")]
    [InlineData("box.example.com", 22, "box.example.com {other}", EKnownByPc.Different, "box.example.com")]
    [InlineData("box.example.com", 22, "box.example.com {other}\nbox.example.com {rsa}", EKnownByPc.Different, "box.example.com")]
    [InlineData("box.example.com", 22, "[box.example.com]:2222 {other}", EKnownByPc.Unknown, null)]
    [InlineData("box.example.com", 22, "# box.example.com {ed}\nelsewhere.example.com {other}", EKnownByPc.Unknown, null)]
    [InlineData("box.example.com", 22, "elsewhere.example.com {ed}", EKnownByPc.Same, "elsewhere.example.com")]
    [InlineData("localhost", 2222, "[127.0.0.1]:2222 {ed}", EKnownByPc.Same, "[127.0.0.1]:2222")]
    [InlineData("localhost", 22, "127.0.0.1 {other}", EKnownByPc.Different, "127.0.0.1")]
    [InlineData("localhost", 22, "localhost {ed}\n127.0.0.1 {other}", EKnownByPc.Same, "localhost")]
    [InlineData("127.0.0.1", 22, "127.0.0.1 {ed}", EKnownByPc.Same, "127.0.0.1")]
    public async Task PcKnownHosts_AreCompared_PlainAndHashed(string address, int port, string text, EKnownByPc verdict, string? knownAs)
    {
        (PublicKey ed, PublicKey rsa, PublicKey other) = (await NewKeyAsync("ed25519"), await NewKeyAsync("rsa"), await NewKeyAsync("ed25519"));
        string file = _app.PathOf("pc_known_hosts");
        File.WriteAllText(file, text.Replace("{ed}", $"{ed.Type} {ed.Data}").Replace("{rsa}", $"{rsa.Type} {rsa.Data}").Replace("{other}", $"{other.Type} {other.Data}") + "\n");
        var host = new HostConfig { Name = "x", Address = address, Port = port, User = "me" };

        PcKnownHosts plain = await PcKnownHosts.CompareAsync(_app.Runner, file, host, [ed, rsa]);
        Assert.Equal((verdict, knownAs), (plain.Verdict, plain.KnownAs));

        if (!text.Contains('*')) // a pattern cannot be hashed
        {
            await RunKeygenAsync("-H", "-f", file);
            Assert.DoesNotContain(File.ReadAllLines(file), line => line.Contains("example.com ssh") && line[0] != '#');
            PcKnownHosts hashed = await PcKnownHosts.CompareAsync(_app.Runner, file, host, [ed, rsa]);
            // The name of another place cannot be read back.
            Assert.Equal((verdict, knownAs == "elsewhere.example.com" ? null : knownAs), (hashed.Verdict, hashed.KnownAs));
        }
    }

    [Fact]
    public async Task PcKnownHosts_WithoutAFile_KnowNothing() =>
        Assert.Equal(EKnownByPc.Unknown, (await PcKnownHosts.CompareAsync(_app.Runner, _app.PathOf("nope"), new HostConfig { Name = "x", Address = "127.0.0.1" }, [await NewKeyAsync("ed25519")])).Verdict);

    /// <summary>A scan proves nothing: whoever answers can show the known key next to one of his own.</summary>
    [Fact]
    public async Task Trust_TakesOnlyWhatThePcConfirms_WhenItKnowsTheServer()
    {
        (PublicKey ed, PublicKey rsa) = (await NewKeyAsync("ed25519"), await NewKeyAsync("rsa"));
        string scanner = _app.PathOf("keyscan"), pcFile = _app.PathOf("pc_known_hosts");
        File.WriteAllText(scanner, $"#!/usr/bin/env bash\necho 'x {ed.Type} {ed.Data}'\necho 'x {rsa.Type} {rsa.Data}'\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(scanner, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _app.WriteConfig($$"""{ "ssh": { "dir": "{{Dir}}" }, "tools": { "ssh-keyscan": "{{scanner}}" }, "hosts": [ { "name": "box", "address": "127.0.0.1", "port": 2222, "user": "me" } ] }""");
        var setup = new SshSetupService(_app.Config, _folder, _app.Runner, _app.Tools, _commands, _app.Paths, pcFile);

        HostScan unknown = await setup.ScanAsync("box");
        Assert.Equal((EKnownByPc.Unknown, false, false), (unknown.Verdict, unknown.Changed, unknown.Trusted));

        File.WriteAllText(pcFile, $"[127.0.0.1]:2222 {ed.Type} {ed.Data}\n");
        HostScan known = await setup.ScanAsync("box");
        Assert.Equal((EKnownByPc.Same, "[127.0.0.1]:2222"), (known.Verdict, known.KnownAs));
        Assert.Equal([EKnownByPc.Same, EKnownByPc.Unknown], known.Keys.Select(key => key.KnownByPc));

        await setup.TrustAsync("box", known.Keys.Select(key => key.Fingerprint).ToList());
        Assert.Equal([ed], HostKeys.Find(File.ReadAllText(Home.KnownHostsFile), "[127.0.0.1]:2222"));
        Assert.True((await setup.ScanAsync("box")).Trusted);

        File.WriteAllText(scanner, $"#!/usr/bin/env bash\necho 'x {rsa.Type} {rsa.Data}'\n");
        HostScan changed = await setup.ScanAsync("box");
        Assert.Equal((true, false, EKnownByPc.Different), (changed.Changed, changed.Trusted, changed.Verdict));
    }

    private async Task<PublicKey> NewKeyAsync(string type)
    {
        string path = _app.PathOf($"key-{Guid.NewGuid():N}");
        await RunKeygenAsync("-t", type, "-N", "", "-f", path);
        return PublicKey.Parse(File.ReadAllText(path + ".pub"))!;
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("ssh-rsa OTHER x\n", "ssh-rsa OTHER x\n")]
    [InlineData("ssh-rsa OTHER x", "ssh-rsa OTHER x\n")]
    public async Task InstallScript_AddsTheKeyOnce(string? before, string kept)
    {
        string home = _app.PathOf("home"), file = Path.Combine(home, ".ssh", "authorized_keys");
        Directory.CreateDirectory(home);
        if (before != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, before);
        }

        string script = InstallScript.For(new PublicKey("ssh-ed25519", SampleData), "dcx-ops@pc");
        Assert.Equal("key installed", await RunAsync());
        Assert.Equal("key was already installed", await RunAsync());
        Assert.Equal($"{kept}ssh-ed25519 {SampleData} dcx-ops@pc\n", File.ReadAllText(file));

        async Task<string> RunAsync()
        {
            var spec = new ProcessSpec("/bin/sh", "-c", script) { Env = new Dictionary<string, string?> { ["HOME"] = home } };
            CapturedResult result = await _app.Runner.CaptureAsync(spec, TimeSpan.FromSeconds(10));
            Assert.True(result.Succeeded, result.StdErr);
            return result.StdOut.Trim();
        }
    }

    [Fact]
    public async Task Dcx_UsesTheAppsConfig()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string dcx = _setup.GetStatus().Dcx.Path;
        var env = new Dictionary<string, string?> { ["DCX_SSH_DIR"] = Dir };
        CapturedResult missing = await RunAsync("ssh", "build-box");
        Assert.Equal(1, missing.ExitCode);
        Assert.Contains("does not exist", missing.StdErr);

        await _folder.WriteConfigAsync();
        Assert.Contains("hostname box.example.com", (await RunAsync("ssh", "-G", "build-box")).StdOut);
        Assert.Equal("build-box\tbox.example.com\ngithub.com-me\tgithub.com\n", (await RunAsync("hosts")).StdOut);
        Assert.Equal($"git config core.sshCommand \"ssh -F '{Home.ConfigFile}'\"\n", (await RunAsync("git-setup")).StdOut);
        Assert.Equal($"ssh -F '{Home.ConfigFile}'\n", (await RunAsync("git", "-c", "alias.show-ssh=!echo \"$GIT_SSH_COMMAND\"", "show-ssh")).StdOut);
        Assert.Equal(2, (await RunAsync("nope")).ExitCode);

        Task<CapturedResult> RunAsync(params string[] args) =>
            _app.Runner.CaptureAsync(new ProcessSpec("bash", [dcx, ..args]) { Env = env }, TimeSpan.FromSeconds(10));
    }

    private static HostForm Form(string name) => new(name, EHostKind.Remote, null, null, 0, null, null, null, null);

    private async Task<string[]> AskAsync(string host)
    {
        CapturedResult result = await _app.Runner.CaptureAsync(new ProcessSpec("ssh", "-F", Home.ConfigFile, "-G", host), TimeSpan.FromSeconds(10));
        Assert.True(result.Succeeded, result.StdErr);
        return result.StdOut.Split('\n');
    }

    private async Task RunKeygenAsync(params string[] args)
    {
        CapturedResult result = await _app.Runner.CaptureAsync(new ProcessSpec("ssh-keygen", ["-q", ..args]), TimeSpan.FromSeconds(30));
        Assert.True(result.Succeeded, result.StdErr);
    }

    private static void AssertMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(mode, File.GetUnixFileMode(path));
        }
    }
}
