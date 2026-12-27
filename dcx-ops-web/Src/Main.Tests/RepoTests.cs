using System.Text.Json;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Repos;
using Main.Features.Ssh;

namespace Main.Tests;

/// <summary>Repositories in the config: finding, cloning, and what is never touched. The servers are bare repositories in the temp folder.</summary>
public sealed class RepoTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly RepoInspector _inspector;
    private readonly RepoSetupService _setup;
    private readonly RepoDetector _detector;

    static RepoTests() => Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", "file:ssh"); // git refuses submodules from a folder otherwise

    public RepoTests()
    {
        _inspector = new RepoInspector(_app.Runner, _app.Tools, _app.Jobs);
        _setup = new RepoSetupService(_app.Config, _inspector, new SshFolder(_app.Config), _app.Jobs, _app.Tools);
        _detector = new RepoDetector(_app.Config, _inspector, _app.Tools);
        Directory.CreateDirectory(Root);
    }

    private string Root => _app.PathOf("my projects");
    private AppConfig Config => _app.Config.Current.Config;

    public void Dispose() => _app.Dispose();

    // ---- addresses

    [Theory]
    [InlineData("git@example.com:me/a.git", "git", "example.com", null, "me/a.git")]
    [InlineData("alias-1:a", null, "alias-1", null, "a")]
    [InlineData("ssh://git@example.com:2222/me/a.git", "git", "example.com", 2222, "me/a.git")]
    [InlineData("ssh://example.com/a", null, "example.com", null, "a")]
    public void SshAddresses(string url, string? user, string host, int? port, string path) => Assert.Equal(new GitUrl(user, host, port, path), GitUrl.ParseSsh(url));

    [Theory]
    [InlineData("https://example.com/me/a.git")]
    [InlineData("file:///srv/a.git")]
    [InlineData("/srv/a.git")]
    [InlineData("../a.git")]
    [InlineData(@"C:\srv\a.git")]
    [InlineData("C:/srv/a.git")]
    public void OtherAddresses_AreNotSsh(string url) => Assert.Null(GitUrl.ParseSsh(url));

    [Fact]
    public void SameRepository_HoweverItIsWritten()
    {
        AppConfig config = Hosts(Github("github", "github.com-me"));
        Assert.True(GitUrl.IsSame(config, "git@github.com-me:me/a.git", "git@github.com:me/a"));
        Assert.True(GitUrl.IsSame(config, "ssh://git@github.com/me/a.git", "git@github.com-me:me/a.git"));
        Assert.True(GitUrl.IsSame(config, "https://example.com/a.git", "https://example.com/a/"));
        Assert.False(GitUrl.IsSame(config, "git@github.com:me/a.git", "git@github.com:me/b.git"));
        Assert.False(GitUrl.IsSame(config, "git@gitlab.com:me/a.git", "git@github.com:me/a.git"));
    }

    // ---- the command

    [Fact]
    public void Clone_UsesTheAppsSsh_TheAlias_TheBranch_AndSubmodules()
    {
        AppConfig config = Hosts(Github("github", "github.com-me"));
        var repo = new RepoConfig { Folder = "a", Url = "git@github.com:me/a.git", Branch = "dev", Submodules = true };
        var command = new CloneCommand(config, repo, "/my home/it's/config", isWindows: false);

        ProcessSpec clone = command.Clone("/p/a");

        Assert.Equal(["clone", "--progress", "--branch=dev", "--recurse-submodules", "--", "git@github.com:me/a.git", "/p/a"], clone.Args);
        Assert.Equal(@"ssh -F '/my home/it'\''s/config' -o BatchMode=yes", clone.Env["GIT_SSH_COMMAND"]);
        Assert.Equal("0", clone.Env["GIT_TERMINAL_PROMPT"]);
        Assert.Equal("3", clone.Env["GIT_CONFIG_COUNT"]);
        Assert.Equal("url.git@github.com-me:.insteadOf", clone.Env["GIT_CONFIG_KEY_0"]);
        Assert.Equal("git@github.com:", clone.Env["GIT_CONFIG_VALUE_0"]);
        Assert.Contains(command.Configure("/p/a"), step => step.Args.SequenceEqual(["-C", "/p/a", "config", "core.sshCommand", @"ssh -F '/my home/it'\''s/config'"]));
        Assert.Contains(command.Configure("/p/a"), step => step.Args.Contains("foreach") && step.Args.Contains("core.sshCommand"));
    }

    [Fact]
    public void Clone_WithoutSsh_AndOnWindows()
    {
        AppConfig config = Hosts(Github("github", "github.com-me"));
        ProcessSpec plain = new CloneCommand(config, new RepoConfig { Folder = "a", Url = "https://example.com/a.git" }, "/c", false).Clone("/p/a");
        Assert.Equal(["clone", "--progress", "--", "https://example.com/a.git", "/p/a"], plain.Args);
        Assert.False(plain.Env.ContainsKey("GIT_SSH_COMMAND"));
        Assert.Equal("0", plain.Env["GIT_CONFIG_COUNT"]);

        var windows = new CloneCommand(config, new RepoConfig { Folder = "a", Url = "git@github.com:me/a.git" }, @"C:\Users\me\.dcx-ops\ssh\config", true);
        Assert.Equal("ssh -F 'C:/Users/me/.dcx-ops/ssh/config' -o BatchMode=yes", windows.Clone(@"C:\p\a").Env["GIT_SSH_COMMAND"]);
        Assert.Equal("core.longpaths", windows.Clone(@"C:\p\a").Env["GIT_CONFIG_KEY_0"]);
    }

    [Fact]
    public void Rewrites_AreLeftOut_WhenTwoAccountsShareAnAddress()
    {
        Assert.Empty(GitUrl.AliasRewrites(Hosts(Github("one", "github.com-one"), Github("two", "github.com-two"))));
        Assert.Empty(GitUrl.AliasRewrites(Hosts(Github("github", "github.com"))));
        HostConfig other = Github("git", "own-git");
        other.Port = 2222;
        Assert.Equal([("ssh://git@github.com:2222/", "ssh://git@own-git/")], GitUrl.AliasRewrites(Hosts(other)).Select(item => (item.From, item.To)));
    }

    // ---- set up

    [Fact]
    public async Task SetUpAll_OnAnEmptyRoot_BringsEverything()
    {
        string library = await CreateServerRepoAsync("library", "main");
        string web = await CreateServerRepoAsync("web", "dev", submodule: library);
        string tools = await CreateServerRepoAsync("tools", "main");
        WriteConfig($$"""
            "projects": [ { "id": "app", "rootPath": "group", "repos": [ { "folder": "group/web", "url": "{{web}}", "branch": "dev", "submodules": true } ], "sharedRepos": [ "tools" ],
                            "scripts": [ { "id": "s", "path": "web/run.sh" } ] } ],
            "general": { "repos": [ { "folder": "tools", "url": "{{tools}}" } ] }
            """);
        RepoReport before = await _inspector.InspectAsync(Config);
        Assert.All(before.Repos, repo => Assert.Equal(ERepoState.Missing, repo.State));
        Assert.Equal(["app"], before.Repos.Single(repo => repo.Folder == "tools").UsedBy);

        IReadOnlyList<JobInfo> started = await _setup.StartAsync(null);

        Assert.Equal(2, started.Count);
        await AllSucceedAsync(started);
        RepoReport after = await _inspector.InspectAsync(Config);
        Assert.Null(after.Problem);
        Assert.All(after.Repos, repo => Assert.Equal((ERepoState.Ready, null, null), (repo.State, repo.Problem, repo.JobId)));
        Assert.Equal("dev", after.Repos.Single(repo => repo.Folder == "group/web").CurrentBranch);
        Assert.True(File.Exists(Path.Combine(Root, "group/web/run.sh")));
        Assert.True(File.Exists(Path.Combine(Root, "group/web/lib/run.sh")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(Root, "group"), ".*"));
        Assert.Equal(web, await _inspector.OriginAsync(Path.Combine(Root, "group/web")));
        Assert.Equal("", (await GitAsync(Path.Combine(Root, "group/web"), "status", "--porcelain")).Trim());
        Assert.Empty(await _setup.StartAsync(null));
    }

    [Fact]
    public async Task AFolderThatIsNotEmpty_IsReported_AndNeverTouched()
    {
        string url = await CreateServerRepoAsync("web", "main"), other = await CreateServerRepoAsync("other", "main");
        Directory.CreateDirectory(Path.Combine(Root, "plain"));
        File.WriteAllText(Path.Combine(Root, "plain", "notes.txt"), "mine");
        await GitAsync(Root, "clone", "-q", other, "elsewhere");
        WriteConfig($$"""
            "general": { "repos": [ { "folder": "plain", "url": "{{url}}" }, { "folder": "elsewhere", "url": "{{url}}" }, { "folder": "../out", "url": "{{url}}" }, { "folder": "empty", "url": "{{url}}" } ] }
            """);
        Directory.CreateDirectory(Path.Combine(Root, "empty"));

        RepoReport report = await _inspector.InspectAsync(Config);

        Assert.Equal([ERepoState.Blocked, ERepoState.Blocked, ERepoState.Blocked, ERepoState.Missing], report.Repos.Select(repo => repo.State));
        Assert.Contains("not a git repository", report.Repos[0].Problem);
        Assert.Contains(other, report.Repos[1].Problem);
        foreach (string folder in new[] { "plain", "elsewhere", "../out" })
        {
            Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => _setup.StartAsync([folder]))).Status);
        }

        await AllSucceedAsync(await _setup.StartAsync(null));
        Assert.Equal(["notes.txt"], Directory.GetFileSystemEntries(Path.Combine(Root, "plain")).Select(Path.GetFileName));
        Assert.Equal(other, await _inspector.OriginAsync(Path.Combine(Root, "elsewhere")));
        Assert.True(File.Exists(Path.Combine(Root, "empty", "run.sh")));
        Assert.False(Path.Exists(_app.PathOf("out")));
    }

    [Fact]
    public async Task AFailedClone_LeavesNothing_AndCanBeRepeated()
    {
        string url = Path.Combine(_app.Root, "server", "late.git");
        WriteConfig($$""" "general": { "repos": [ { "folder": "deep/late", "url": "{{url}}", "branch": "main" } ] } """);

        JobInfo failed = await _app.Jobs.WaitAsync((await _setup.StartAsync(["deep/late"]))[0].Id);

        Assert.Equal(ERunState.Failed, failed.State);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(Root, "deep")));
        RepoInfo shown = (await _inspector.InspectAsync(Config)).Repos[0];
        Assert.Equal((ERepoState.Missing, failed.Id, ERunState.Failed), (shown.State, shown.JobId, shown.JobState));

        await CreateServerRepoAsync("late", "main");
        Directory.CreateDirectory(Path.Combine(Root, "deep", ".late.dcx-ops-part", "left-by-a-crash"));
        await AllSucceedAsync(await _setup.StartAsync(["deep/late"]));
        Assert.Equal(["late"], Directory.GetFileSystemEntries(Path.Combine(Root, "deep")).Select(Path.GetFileName));
        Assert.Null((await _inspector.InspectAsync(Config)).Repos[0].JobId);
    }

    [Fact]
    public async Task ARepositoryInsideAnother_ComesAfterIt()
    {
        string outer = await CreateServerRepoAsync("outer", "main"), inner = await CreateServerRepoAsync("inner", "main");
        WriteConfig($$""" "general": { "repos": [ { "folder": "outer/inner", "url": "{{inner}}" }, { "folder": "outer", "url": "{{outer}}" } ] } """);

        await AllSucceedAsync(await _setup.StartAsync(null));

        Assert.Equal(outer, await _inspector.OriginAsync(Path.Combine(Root, "outer")));
        Assert.Equal(inner, await _inspector.OriginAsync(Path.Combine(Root, "outer", "inner")));
    }

    [Fact]
    public async Task WithoutAnUsableSsh_ItSaysSo_BeforeAnyJob()
    {
        WriteConfig("""
            "hosts": [ { "name": "github", "kind": "git", "sshAlias": "github.com-me", "address": "github.com", "user": "git" } ],
            "general": { "repos": [ { "folder": "a", "url": "git@github.com:me/a.git" } ] }
            """);
        Assert.Contains("no ssh key", (await Assert.ThrowsAsync<ApiException>(() => _setup.StartAsync(null))).Message);

        _app.FakeSshDir("ssh");
        Assert.Contains("\"github\" is not trusted", (await Assert.ThrowsAsync<ApiException>(() => _setup.StartAsync(null))).Message);
        Assert.Empty(_app.Jobs.List());
    }

    // ---- reading them from the folders

    [Fact]
    public async Task Detection_FindsAddressBranchSubmodulesAndOwner()
    {
        string library = await CreateServerRepoAsync("library", "main");
        string web = await CreateServerRepoAsync("web", "main", submodule: library);
        string tools = await CreateServerRepoAsync("tools", "main");
        Directory.CreateDirectory(Path.Combine(Root, "group"));
        await GitAsync(Root, "clone", "-q", "--recurse-submodules", web, "group/web");
        await GitAsync(Path.Combine(Root, "group/web"), "checkout", "-q", "-b", "feature/today");
        await GitAsync(Path.Combine(Root, "group/web"), "worktree", "add", "-q", Path.Combine(Root, "second"));
        await GitAsync(Root, "clone", "-q", tools, "tools");
        await GitAsync(Root, "clone", "-q", tools, "nobody");
        await GitAsync(Root, "init", "-q", "local-only");
        WriteConfig("""
            "projects": [ { "id": "app", "rootPath": "group", "scripts": [ { "id": "s", "path": "../tools/run.sh" } ] }, { "id": "all", "rootPath": ".", "scripts": [ { "id": "s", "path": "tools/run.sh" } ] } ]
            """);

        FoundRepos found = await _detector.FindAsync();

        FoundRepo Of(string folder) => found.Repos.Single(repo => repo.Folder == folder);
        Assert.Equal(["group/web", "local-only", "nobody", "second", "tools"], found.Repos.Select(repo => repo.Folder));
        Assert.Equal(new FoundRepo("group/web", web, "main", true, "app", EFoundState.New, null, null), Of("group/web"));
        Assert.Equal(new FoundRepo("tools", tools, "main", false, "", EFoundState.New, null, null), Of("tools"));
        Assert.Null(Of("nobody").Project);
        Assert.Contains("worktree", Of("second").Problem);
        Assert.Contains("origin", Of("local-only").Problem);

        await _detector.SaveAsync(new SaveReposRequest([new RepoChoice("group/web", "app"), new RepoChoice("tools", "")]));
        Assert.Equal("group/web", Assert.Single(Config.FindProject("app")!.Repos).Folder);
        Assert.Equal(tools, Assert.Single(Config.General.Repos).Url);
        Assert.Equal(["tools"], Config.FindProject("app")!.SharedRepos);
        Assert.Empty(_app.Config.Current.Warnings);

        string saved = File.ReadAllText(_app.Paths.ConfigFile);
        await _detector.SaveAsync(new SaveReposRequest([new RepoChoice("group/web", "app"), new RepoChoice("tools", "")]));
        Assert.Equal(saved, File.ReadAllText(_app.Paths.ConfigFile));

        await _detector.SaveAsync(new SaveReposRequest([new RepoChoice("tools", "all")]));
        Assert.Empty(Config.General.Repos);
        Assert.Equal("tools", Assert.Single(Config.FindProject("all")!.Repos).Folder);
    }

    [Fact]
    public void RepoFolders_StayInsideTheRoot()
    {
        Assert.Equal("a/b", RepoFolder.Normalize(@".\a\b\"));
        Assert.Null(RepoFolder.FindProblem("a/b"));
        Assert.All(new[] { "", ".", "/a", @"\a", "~/a", "a/../b", @"C:\a" }, folder => Assert.NotNull(RepoFolder.FindProblem(folder)));

        WriteConfig("""
            "projects": [ { "id": "app", "repos": [ { "folder": "a", "url": "u" } ], "sharedRepos": [ "gone" ] } ],
            "general": { "repos": [ { "folder": "A/", "url": "u" }, { "folder": "/x", "url": "u" } ] }
            """);
        Assert.Equal(3, _app.Config.Current.Warnings.Count);
    }

    // ---- helpers

    private static HostConfig Github(string name, string alias) => new() { Name = name, Kind = EHostKind.Git, SshAlias = alias, Address = "github.com", User = "git" };

    private static AppConfig Hosts(params HostConfig[] hosts) => new() { Hosts = [..hosts] };

    private void WriteConfig(string sections) =>
        _app.WriteConfig($$"""{ "projectsRoot": {{JsonSerializer.Serialize(Root)}}, "ssh": { "dir": {{JsonSerializer.Serialize(_app.PathOf("ssh"))}} }, {{sections}} }""");

    private async Task AllSucceedAsync(IReadOnlyList<JobInfo> started)
    {
        foreach (JobInfo job in started)
        {
            JobInfo done = await _app.Jobs.WaitAsync(job.Id);
            Assert.True(done.State == ERunState.Succeeded, $"{done.Title}: {done.Error}\n{_app.OutputOf(job.Id)}");
        }
    }

    /// <summary>A bare repository with one script on the given branch; "main" exists always and is the default.</summary>
    private async Task<string> CreateServerRepoAsync(string name, string branch, string? submodule = null)
    {
        string bare = Path.Combine(_app.Root, "server", name + ".git"), work = Path.Combine(_app.Root, "work", name);
        Directory.CreateDirectory(work);
        await GitAsync(work, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(work, "run.sh"), $"echo {name}\n");
        if (submodule != null)
        {
            await GitAsync(work, "submodule", "--quiet", "add", submodule, "lib");
        }

        await GitAsync(work, "add", "-A");
        await GitAsync(work, "commit", "-q", "-m", "first");
        if (branch != "main")
        {
            await GitAsync(work, "checkout", "-q", "-b", branch);
            await GitAsync(work, "commit", "-q", "--allow-empty", "-m", "second");
        }

        await GitAsync(work, "clone", "-q", "--bare", work, bare);
        await GitAsync(bare, "symbolic-ref", "HEAD", "refs/heads/main");
        return bare;
    }

    private async Task<string> GitAsync(string folder, params string[] args)
    {
        CapturedResult result = await _app.Runner.CaptureAsync(
            new ProcessSpec("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false", ..args]) { WorkingDirectory = folder }, TimeSpan.FromSeconds(30));
        Assert.True(result.Succeeded, $"git {string.Join(' ', args)}: {result.StdErr}");
        return result.StdOut;
    }
}
