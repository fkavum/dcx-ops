using System.Net;
using System.Net.Http.Json;
using System.Text;
using Main.Core.Common;
using Main.Core.Processes;
using Main.Features.Ssh.Alias;
using Main.Features.Ssh.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Main.Tests;

/// <summary>Everything happens in a home folder of its own; the real startup files are never read or written.</summary>
public sealed class SshAliasTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly FakeReader _reader = new();
    private readonly AliasService _alias;

    public SshAliasTests()
    {
        Directory.CreateDirectory(Home);
        _alias = new AliasService(_app.Config, _reader, _app.Paths);
        _reader.Pc = new ShellEnvironment(false, Home, "zsh", []) { ZshDir = Home };
        UseSshDir("my ssh");
    }

    private string Home => _app.PathOf("home");
    private string Rc => Path.Combine(Home, ".zshrc");
    private string ConfigFile => Path.Combine(_app.PathOf("my ssh"), "config");

    public void Dispose() => _app.Dispose();

    private sealed class FakeReader : IShellEnvironmentReader
    {
        public ShellEnvironment Pc { get; set; } = null!;
        public Task<ShellEnvironment> ReadAsync() => Task.FromResult(Pc);
    }

    private void UseSshDir(string name)
    {
        _app.WriteConfig($$"""{ "ssh": { "dir": "{{_app.FakeSshDir(name)}}" } }""");
    }

    private Task<AliasStatus> SetAsync(string name = "sshf", bool withCopy = false, params EAliasShell[] shells) =>
        _alias.ApplyAsync(new AliasRequest(name, withCopy, shells.Length == 0 ? [EAliasShell.Zsh] : shells));

    private Task<AliasStatus> RemoveAsync() => _alias.ApplyAsync(new AliasRequest(null, false, []));

    // ---- the block in a file

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("export A=1\n")]
    [InlineData("export A=1")]
    [InlineData("export A=1\n\n\n")]
    [InlineData("export A=1\r\nexport B=2\r\n")]
    [InlineData("export A=1\r\nexport B=2")]
    [InlineData("mixed\r\nendings\n and\ttabs  ")]
    public async Task SetAndRemove_GiveTheSameBytesBack(string content)
    {
        byte[] original = [..Encoding.UTF8.GetBytes(content + "# é ğ "), 0xFF, 0xC3, ..Encoding.UTF8.GetBytes(content)];
        foreach (byte[] bytes in new[] { original, Encoding.UTF8.GetBytes(content), [0xFF, 0xFE, ..Encoding.Unicode.GetBytes(content)] })
        {
            await File.WriteAllBytesAsync(Rc, bytes);
            await SetAsync();
            byte[] set = await File.ReadAllBytesAsync(Rc);
            Assert.True(set.AsSpan().StartsWith(bytes));
            Assert.True(set.Length > bytes.Length);

            await SetAsync(); // again changes nothing
            Assert.Equal(set, await File.ReadAllBytesAsync(Rc));

            await SetAsync("sshx", withCopy: true); // another name replaces it
            await RemoveAsync();
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Rc));
        }
    }

    [Theory]
    [InlineData("a", false)]
    [InlineData("a\n", true)]
    [InlineData("a\r\nb\r\n", true)]
    public async Task LineBreaks_StayAsTheyAre(string content, bool endsWithBreak)
    {
        await File.WriteAllTextAsync(Rc, content);
        await SetAsync();
        string text = await File.ReadAllTextAsync(Rc);
        Assert.Equal(endsWithBreak, text.EndsWith('\n'));
        Assert.Equal(content.Contains('\r') ? text.Count(c => c == '\n') : 0, text.Count(c => c == '\r'));
    }

    [Fact]
    public async Task AnUpdate_ReplacesTheBlockInPlace()
    {
        await File.WriteAllTextAsync(Rc, "before\n");
        await SetAsync();
        await File.AppendAllTextAsync(Rc, "after\n");
        await SetAsync("sshx");

        string text = await File.ReadAllTextAsync(Rc);
        Assert.StartsWith("before\n# >>> DCX Ops ssh alias >>>\n", text);
        Assert.EndsWith("# <<< DCX Ops ssh alias <<<\nafter\n", text);
        Assert.Contains("alias sshx=", text);
        Assert.DoesNotContain("sshf", text);

        await RemoveAsync();
        Assert.Equal("before\nafter\n", await File.ReadAllTextAsync(Rc));
    }

    [Fact]
    public async Task TextGluedToTheEndMarker_IsNotLost()
    {
        await File.WriteAllTextAsync(Rc, "before");
        await SetAsync();
        await File.AppendAllTextAsync(Rc, "export X=1\n"); // echo … >> on a file without a last line break
        await SetAsync("sshx");
        Assert.EndsWith("<<<\nexport X=1\n", await File.ReadAllTextAsync(Rc));
        await RemoveAsync();
        Assert.Equal("before\nexport X=1\n", await File.ReadAllTextAsync(Rc));
    }

    [Fact]
    public async Task ALinkedFile_StaysALink_AndRightsStay()
    {
        string real = _app.PathOf("dotfiles-zshrc");
        await File.WriteAllTextAsync(real, "x\n");
        File.SetUnixFileMode(real, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        File.CreateSymbolicLink(Rc, real);

        AliasFileChange change = Assert.Single((await _alias.PlanAsync(new AliasRequest("sshf", false, [EAliasShell.Zsh]))).Changes);
        Assert.Equal((Rc, real), (change.Path, change.LinkTarget));
        await SetAsync();

        Assert.Equal(real, new FileInfo(Rc).LinkTarget);
        Assert.Contains("alias sshf=", await File.ReadAllTextAsync(real));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(real));
        await RemoveAsync();
        Assert.Equal(real, new FileInfo(Rc).LinkTarget);
        Assert.Equal("x\n", await File.ReadAllTextAsync(real));
    }

    [Fact]
    public async Task AFileThatWasNotThere_IsDeletedAgain_UnlessTheUserAddedSomething()
    {
        _reader.Pc = _reader.Pc with { FishDir = Path.Combine(Home, ".config", "fish") };
        await SetAsync("sshf", false, EAliasShell.Zsh, EAliasShell.Fish);
        Assert.True(File.Exists(Path.Combine(Home, ".config", "fish", "conf.d", "dcx-ops.fish")));
        await RemoveAsync();
        Assert.Empty(Directory.GetFileSystemEntries(Home));

        await SetAsync();
        await File.AppendAllTextAsync(Rc, "mine\n");
        await RemoveAsync();
        Assert.Equal("mine\n", await File.ReadAllTextAsync(Rc));

        await File.WriteAllTextAsync(Rc, ""); // empty, but there before
        await SetAsync();
        await RemoveAsync();
        Assert.True(File.Exists(Rc));
    }

    [Fact]
    public async Task TheFirstContent_IsBackedUpOnce()
    {
        await File.WriteAllTextAsync(Rc, "first\n");
        await SetAsync();
        await RemoveAsync();
        await File.WriteAllTextAsync(Rc, "second\n");
        await SetAsync();
        string backup = Assert.Single(Directory.GetFiles(Path.Combine(_app.Paths.DataDir, "shell-backup")));
        Assert.Equal("first\n", await File.ReadAllTextAsync(backup));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(backup));
    }

    [Theory]
    [InlineData("# >>> DCX Ops ssh alias >>>\nalias sshf=x\n")]
    [InlineData("# <<< DCX Ops ssh alias <<<\n# >>> DCX Ops ssh alias >>>\n")]
    [InlineData("# >>> DCX Ops ssh alias >>>\n# <<< DCX Ops ssh alias <<<\n# >>> DCX Ops ssh alias >>>\n# <<< DCX Ops ssh alias <<<\n")]
    public async Task DamagedMarkers_AreReported_AndNothingIsWritten(string content)
    {
        await File.WriteAllTextAsync(Rc, content);
        Assert.Equal(EAliasState.Broken, Assert.Single((await _alias.GetStatusAsync()).Shells).State);
        await Assert.ThrowsAsync<ApiException>(() => SetAsync());
        await Assert.ThrowsAsync<ApiException>(RemoveAsync);
        Assert.Equal(content, await File.ReadAllTextAsync(Rc));
    }

    [Fact]
    public async Task AReadOnlyFile_StopsEverythingBeforeTheFirstChange()
    {
        _reader.Pc = _reader.Pc with { HasBash = true };
        string bashrc = Path.Combine(Home, ".bashrc");
        await File.WriteAllTextAsync(Rc, "z\n");
        await File.WriteAllTextAsync(bashrc, "b\n");
        File.SetUnixFileMode(bashrc, UnixFileMode.UserRead);
        Assert.Contains(bashrc, (await Assert.ThrowsAsync<ApiException>(() => SetAsync("sshf", false, EAliasShell.Zsh, EAliasShell.Bash))).Message);
        Assert.Equal("z\n", await File.ReadAllTextAsync(Rc));
    }

    // ---- which files, and the state

    [Theory]
    [InlineData(new string[0], new[] { ".bashrc", ".bash_profile" })]
    [InlineData(new[] { ".profile" }, new[] { ".bashrc", ".profile" })]
    [InlineData(new[] { ".bash_profile", ".profile" }, new[] { ".bashrc", ".bash_profile" })]
    [InlineData(new[] { ".profile+" }, new[] { ".bashrc" })]
    public async Task Bash_CoversLoginShells(string[] existing, string[] written)
    {
        _reader.Pc = new ShellEnvironment(false, Home, "bash", []) { HasBash = true };
        foreach (string name in existing)
        {
            await File.WriteAllTextAsync(Path.Combine(Home, name.TrimEnd('+')), name.EndsWith('+') ? "[ -f ~/.bashrc ] && . \"$HOME/.bashrc\"\n" : "# not .bashrc\n");
        }

        AliasPlan plan = await _alias.PlanAsync(new AliasRequest("sshf", false, [EAliasShell.Bash]));
        Assert.Equal(written, plan.Changes.Select(change => Path.GetFileName(change.Path)));
    }

    [Fact]
    public async Task Status_FollowsTheConfigPath_AndTheShells()
    {
        _reader.Pc = _reader.Pc with { HasBash = true };
        AliasStatus status = await _alias.GetStatusAsync();
        Assert.Equal(("sshf", false, true), (status.Name, status.WithCopy, status.ConfigExists));
        Assert.All(status.Shells, shell => Assert.Equal(EAliasState.NotSet, shell.State));
        Assert.Equal([EAliasShell.Zsh], status.Shells.Where(shell => shell.Suggested).Select(shell => shell.Id));

        status = await SetAsync("box", withCopy: true);
        Assert.Equal(("box", true), (status.Name, status.WithCopy));
        Assert.Equal([EAliasState.Set, EAliasState.NotSet], status.Shells.Select(shell => shell.State));

        UseSshDir("moved");
        status = await _alias.GetStatusAsync();
        Assert.Equal(EAliasState.Outdated, status.Shells[0].State);
        Assert.Contains("my ssh/config", status.Shells[0].Lines[0]);

        status = await SetAsync(status.Name, status.WithCopy);
        Assert.Equal(EAliasState.Set, status.Shells[0].State);
        Assert.Contains("moved/config", status.Shells[0].Lines[0]);

        // Without a shell in the list it goes away there.
        status = await SetAsync("box", true, EAliasShell.Bash);
        Assert.Equal([EAliasState.NotSet, EAliasState.Set], status.Shells.Select(shell => shell.State));
        File.Delete(Path.Combine(Home, ".bash_profile"));
        Assert.Equal(EAliasState.Outdated, (await _alias.GetStatusAsync()).Shells[1].State);
    }

    [Fact]
    public async Task WithoutAnSshConfig_TheBlockSaysSo_AndStaysCurrentLater()
    {
        File.Delete(ConfigFile);
        Assert.False((await SetAsync()).ConfigExists);
        Assert.Contains("did not exist yet", await File.ReadAllTextAsync(Rc));
        await File.WriteAllTextAsync(ConfigFile, "");
        Assert.Equal(EAliasState.Set, (await _alias.GetStatusAsync()).Shells[0].State);
    }

    // ---- names

    [Theory]
    [InlineData("sshf", true)]
    [InlineData("my-box_2", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("a b", false)]
    [InlineData("a;rm", false)]
    [InlineData("a\n", false)]
    [InlineData("$(id)", false)]
    [InlineData("-x", false)]
    [InlineData("../x", false)]
    [InlineData("ssh", false)]
    [InlineData("CD", false)]
    [InlineData("com1", false)]
    public async Task Names(string? name, bool allowed)
    {
        Assert.Equal(allowed, AliasName.FindProblem(name) == null);
        AliasPlan plan = await _alias.PlanAsync(new AliasRequest(name, false, [EAliasShell.Zsh]));
        Assert.Equal(allowed ? (1, 0) : (0, 1), (plan.Changes.Count, plan.Problems.Count));
    }

    [Theory]
    [InlineData("alias sshf='ssh -F other'", true)]
    [InlineData("[ -n \"$A\" ] && alias -g a=b sshf=x", true)]
    [InlineData("sshf() { ssh; }", true)]
    [InlineData("function sshf {", true)]
    [InlineData("  # alias sshf=x", false)]
    [InlineData("alias sshfs=x", false)]
    [InlineData("alias my-sshf=x", false)]
    [InlineData("function sshf-old { :; }", false)]
    [InlineData("sshf mini", false)]
    public async Task ANameInUse_IsReported(string line, bool inUse)
    {
        await File.WriteAllTextAsync(Rc, $"x=1\n{line}\n");
        AliasPlan plan = await _alias.PlanAsync(new AliasRequest("sshf", false, [EAliasShell.Zsh]));
        Assert.Equal(inUse, plan.Problems.Count == 1);
        if (inUse)
        {
            Assert.Contains(Rc, plan.Problems[0]);
            await Assert.ThrowsAsync<ApiException>(() => SetAsync());
            Assert.Equal($"x=1\n{line}\n", await File.ReadAllTextAsync(Rc));
        }
    }

    [Fact]
    public async Task ANameInUse_IsFoundInLoadedFiles_AndOnThePath()
    {
        await File.WriteAllTextAsync(Rc, "[ -f ~/.aliases ] && source \"$HOME/.aliases\"\nsource $ZSH/unknown.sh\n");
        await File.WriteAllTextAsync(Path.Combine(Home, ".aliases"), "alias sshf=x\n. ~/.zshrc\n");
        string bin = Directory.CreateDirectory(_app.PathOf("bin")).FullName;
        await File.WriteAllTextAsync(Path.Combine(bin, "scpf"), "");
        _reader.Pc = _reader.Pc with { PathDirs = [bin] };

        AliasPlan plan = await _alias.PlanAsync(new AliasRequest("sshf", true, [EAliasShell.Zsh]));
        Assert.Equal(2, plan.Problems.Count);
        Assert.Contains(plan.Problems, problem => problem.Contains(".aliases"));
        Assert.Contains(plan.Problems, problem => problem.Contains("scpf"));
    }

    [Theory]
    [InlineData(EAliasSyntax.Fish, "alias sshf 'ssh'", true)]
    [InlineData(EAliasSyntax.Fish, "function sshf --wraps ssh", true)]
    [InlineData(EAliasSyntax.Fish, "function sshfs", false)]
    [InlineData(EAliasSyntax.PowerShell, "Function SSHF {", true)]
    [InlineData(EAliasSyntax.PowerShell, "function global:sshf($x) {", true)]
    [InlineData(EAliasSyntax.PowerShell, "Set-Alias -Name sshf -Value ssh", true)]
    [InlineData(EAliasSyntax.PowerShell, "Set-Alias sshfs ssh", false)]
    public void ANameInUse_OtherShells(EAliasSyntax syntax, string line, bool expected) => Assert.Equal(expected, AliasConflicts.Defines(syntax, line, "sshf"));

    // ---- exact text

    private static string Commands(EAliasSyntax syntax, string path, bool withCopy = false) =>
        string.Join("\n", AliasText.CommandsOf(AliasText.Generate(syntax, AliasName.All("sshf", withCopy), path, true, null, "\n")));

    [Fact]
    public void Texts_AreExact()
    {
        Assert.Equal("alias sshf='ssh -F /home/me/.dcx-ops/ssh/config'", Commands(EAliasSyntax.Sh, "/home/me/.dcx-ops/ssh/config"));
        Assert.Equal("""alias sshf='ssh -F "/a b/it'\''s \$x/config"'""", Commands(EAliasSyntax.Sh, "/a b/it's $x/config"));
        Assert.Equal("""alias sshf='ssh -F "C:/Users/My Name/.dcx-ops/ssh/config"'""", Commands(EAliasSyntax.Sh, "C:/Users/My Name/.dcx-ops/ssh/config"));
        Assert.Equal("alias sshf='ssh -F /c'\nalias scpf='scp -F /c'\nalias sftpf='sftp -F /c'", Commands(EAliasSyntax.Sh, "/c", true));
        Assert.Equal("""function sshf --wraps ssh --description 'DCX Ops: ssh with its config'; ssh -F '/a b/it\'s/config' $argv; end""", Commands(EAliasSyntax.Fish, "/a b/it's/config"));
        Assert.Equal(["box", "scp-box", "sftp-box"], AliasName.All("box", true).Select(alias => alias.Name));
    }

    [Fact]
    public void PowerShellText_IsExact()
    {
        Assert.Equal(
            """
            # >>> DCX Ops ssh alias >>>
            # Set and removed in DCX Ops, General / Hosts / SSH. Changes between these lines are overwritten.
            # DCX Ops created this file and 1 folder; Remove deletes it when nothing else is in it.
            function sshf { if ($MyInvocation.ExpectingInput) { $input | & ssh -F 'C:\Users\My Name\it''s\config' @args } else { & ssh -F 'C:\Users\My Name\it''s\config' @args } }
            # <<< DCX Ops ssh alias <<<
            """.ReplaceLineEndings("\r\n"),
            AliasText.Generate(EAliasSyntax.PowerShell, AliasName.All("sshf", false), @"C:\Users\My Name\it's\config", true, 1, "\r\n"));
        Assert.Contains("""& ssh -F "C:\Users\J$([char]0x00fc)rgen\`$x\config" @args""", Commands(EAliasSyntax.PowerShell, @"C:\Users\Jürgen\$x\config"));
    }

    [Fact]
    public void CmdText_IsExact()
    {
        const string home = @"C:\Users\My Name";
        Assert.Equal(
            """
            @rem >>> DCX Ops ssh alias >>>
            @rem Set and removed in DCX Ops, General / Hosts / SSH. Changes between these lines are overwritten.
            @rem DCX Ops created this file; Remove deletes it when nothing else is in it.
            @ssh -F "C:\Users\My Name\100%%\config" %*
            @exit /b %ERRORLEVEL%
            @rem <<< DCX Ops ssh alias <<<
            """.ReplaceLineEndings("\r\n"),
            AliasText.Generate(EAliasSyntax.Cmd, AliasName.All("sshf", false), AliasText.CmdPath(home + @"\100%\config", home), true, 0, "\r\n"));
        Assert.Equal(@"%USERPROFILE%\.dcx-ops\ssh\config", AliasText.CmdPath(@"C:\Users\Jürgen\.dcx-ops\ssh\config", @"C:\Users\Jürgen"));
        Assert.NotNull(AliasText.FindPathProblem(EAliasSyntax.Cmd, @"D:\Schlüssel\config", home));
    }

    // ---- a Windows PC, as far as it can be played here

    private ShellEnvironment Windows(string policy) => new(true, Home, null, [Path.Combine(Home, "Apps")])
    {
        HasBash = true,
        CommandDir = Path.Combine(Home, "Apps"),
        WindowsPowerShell = new PowerShellProfile(Path.Combine(Home, "Docs", "WindowsPowerShell", "profile.ps1"), Path.Combine(Home, "Docs", "WindowsPowerShell", "host.ps1"), policy),
        PowerShell = new PowerShellProfile(Path.Combine(Home, "Docs", "PowerShell", "profile.ps1"), Path.Combine(Home, "Docs", "PowerShell", "host.ps1"), "RemoteSigned"),
    };

    private static readonly EAliasShell[] WindowsShells = [EAliasShell.Bash, EAliasShell.WindowsPowerShell, EAliasShell.PowerShell, EAliasShell.Cmd];

    private List<string> FilesInHome() => Directory.GetFiles(Home, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(Home, file)).Order(StringComparer.Ordinal).ToList();

    [Fact]
    public async Task Windows_WritesProfilesAndACommandFile()
    {
        Directory.CreateDirectory(Path.Combine(Home, "Apps"));
        await File.WriteAllTextAsync(Path.Combine(Home, "Apps", "other.cmd"), "@echo other");
        _reader.Pc = Windows("RemoteSigned");
        AliasStatus status = await SetAsync("sshf", true, WindowsShells);

        Assert.All(status.Shells, shell => Assert.Equal(EAliasState.Set, shell.State));
        Assert.Equal(("sshf", true), (status.Name, status.WithCopy));
        Assert.Equal(
            [".bash_profile", ".bashrc", "Apps/other.cmd", "Apps/scpf.cmd", "Apps/sftpf.cmd", "Apps/sshf.cmd", "Docs/PowerShell/profile.ps1", "Docs/WindowsPowerShell/profile.ps1"],
            FilesInHome());

        // Another name: the old command files go.
        await SetAsync("box", false, WindowsShells);
        Assert.Equal(["Apps/box.cmd", "Apps/other.cmd"], FilesInHome().Where(file => file.StartsWith("Apps")));

        await RemoveAsync();
        Assert.Equal(["Apps/other.cmd"], FilesInHome());
        Assert.False(Directory.Exists(Path.Combine(Home, "Docs")));
    }

    [Fact]
    public async Task Windows_WhenProfilesMayNotRun_TheCommandFileIsUsed()
    {
        Directory.CreateDirectory(Path.Combine(Home, "Apps"));
        _reader.Pc = Windows("Restricted");
        AliasStatus status = await SetAsync("sshf", false, EAliasShell.WindowsPowerShell);
        Assert.Equal(["Apps/sshf.cmd"], FilesInHome());
        AliasShellStatus shell = status.Shells.Single(shell => shell.Id == EAliasShell.WindowsPowerShell);
        Assert.Equal(EAliasState.Set, shell.State);
        Assert.Contains("Restricted", shell.Note);

        // The policy was changed after the profile was written.
        _reader.Pc = Windows("RemoteSigned");
        await SetAsync("sshf", false, WindowsShells);
        _reader.Pc = Windows("Restricted");
        Assert.Equal(EAliasState.Outdated, (await _alias.GetStatusAsync()).Shells.Single(shell => shell.Id == EAliasShell.WindowsPowerShell).State);
        await SetAsync("sshf", false, WindowsShells);
        Assert.DoesNotContain("Docs/WindowsPowerShell/profile.ps1", FilesInHome());
    }

    [Fact]
    public async Task Windows_AForeignCommandFile_OrAMissingPathEntry_IsReported()
    {
        Directory.CreateDirectory(Path.Combine(Home, "Apps"));
        string foreign = Path.Combine(Home, "Apps", "sshf.cmd");
        await File.WriteAllTextAsync(foreign, "@echo mine");
        _reader.Pc = Windows("RemoteSigned");
        await Assert.ThrowsAsync<ApiException>(() => SetAsync("sshf", false, EAliasShell.Cmd));
        await RemoveAsync();
        Assert.Equal("@echo mine", await File.ReadAllTextAsync(foreign));

        _reader.Pc = Windows("RemoteSigned") with { PathDirs = [] };
        Assert.Contains((await _alias.PlanAsync(new AliasRequest("other", false, [EAliasShell.Cmd]))).Problems, problem => problem.Contains("not on the PATH"));
    }

    // ---- in real shells

    /// <summary>A program called ssh that prints its arguments takes the place of the real one.</summary>
    [Theory]
    [InlineData("zsh", false)]
    [InlineData("zsh", true)]
    [InlineData("bash", false)]
    [InlineData("bash", true)]
    public async Task ARealShell_PassesTheArgumentsOn(string program, bool windowsLineBreaks)
    {
        if (_app.Tools.Find(program) is not { } path)
        {
            return; // CI without zsh
        }

        UseSshDir("it's $HOME `x` ssh");
        string bin = Directory.CreateDirectory(_app.PathOf("bin")).FullName;
        string ssh = Path.Combine(bin, "ssh");
        await File.WriteAllTextAsync(ssh, "#!/bin/sh\nprintf '<%s>\\n' \"$@\"\n");
        File.SetUnixFileMode(ssh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string rc = Path.Combine(Home, program == "zsh" ? ".zshrc" : ".bashrc");
        await File.WriteAllTextAsync(rc, windowsLineBreaks ? "MINE=1\r\n" : "MINE=1");
        _reader.Pc = _reader.Pc with { HasBash = true };
        await SetAsync("sshf", false, program == "zsh" ? EAliasShell.Zsh : EAliasShell.Bash);

        var spec = new ProcessSpec(path, "-i") { StdinText = "sshf -t mini 'a  b' \"it's\" '$x' ''\n", Env = new Dictionary<string, string?> { ["HOME"] = Home, ["ZDOTDIR"] = null, ["PATH"] = $"{bin}:/usr/bin:/bin" } };
        CapturedResult result = await _app.Runner.CaptureAsync(spec, TimeSpan.FromSeconds(20));
        Assert.Contains($"<-F>\n<{Path.Combine(_app.PathOf("it's $HOME `x` ssh"), "config")}>\n<-t>\n<mini>\n<a  b>\n<it's>\n<$x>\n<>\n", result.StdOut);
    }

    // ---- over HTTP

    [Fact]
    public async Task Api_IsForTheOwnPageOnly_AndTakesNoPaths()
    {
        using WebApplicationFactory<Program> factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            foreach ((string key, string? value) in _app.Settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services => services.AddSingleton<IShellEnvironmentReader>(_reader));
        });
        HttpClient client = factory.CreateClient();

        foreach (HttpMethod method in new[] { HttpMethod.Put, HttpMethod.Delete })
        {
            var foreign = new HttpRequestMessage(method, "/api/ssh/alias") { Content = JsonContent.Create(new { name = "sshf", shells = new[] { "zsh" } }) };
            foreign.Headers.Add("Origin", "https://evil.example");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(foreign)).StatusCode);
        }

        string plan = await client.GetStringAsync("/api/ssh/alias/plan?name=sshf&withCopy=true&shells=zsh&shells=bash");
        Assert.Contains("\"action\":\"createFile\"", plan);
        Assert.Contains("scpf", plan);
        Assert.Contains("\"changes\":[]", await client.GetStringAsync("/api/ssh/alias/plan"));
        Assert.Empty(Directory.GetFileSystemEntries(Home));

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/ssh/alias", new { name = "sshf" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync("/api/ssh/alias", new { name = "x;id", shells = new[] { "zsh" } })).StatusCode);
        HttpResponseMessage set = await client.PutAsJsonAsync("/api/ssh/alias", new { name = "sshf", shells = new[] { "zsh" } });
        Assert.Contains("\"state\":\"set\"", await set.Content.ReadAsStringAsync());
        Assert.True(File.Exists(Rc));
        Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync("/api/ssh/alias")).StatusCode);
        Assert.False(File.Exists(Rc));
    }
}
