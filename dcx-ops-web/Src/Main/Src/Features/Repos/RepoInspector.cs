using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Config;
using Main.Features.Jobs;

namespace Main.Features.Repos;

/// <summary>Compares the repositories of the config with the folders on this PC. Changes nothing.</summary>
public sealed class RepoInspector(IProcessRunner runner, IToolResolver tools, IJobService jobs)
{
    public const string JobKind = "repo-setup";

    /// <summary>Job meta: the absolute path, because the projects root may have been another one then.</summary>
    public const string PathMeta = "path";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public async Task<RepoReport> InspectAsync(AppConfig config)
    {
        string root = ConfigPaths.LocalRoot(config);
        Dictionary<string, JobInfo> lastJobs = [];
        foreach (JobInfo job in jobs.List(new JobQuery(Kind: JobKind, Limit: 1000)))
        {
            lastJobs.TryAdd(job.Meta.GetValueOrDefault(PathMeta, ""), job);
        }

        RepoInfo[] repos = await Task.WhenAll(config.AllRepos().Select(async entry =>
        {
            (ProjectConfig? project, RepoConfig repo) = entry;
            string folder = RepoFolder.Normalize(repo.Folder);
            string path = PathOf(root, repo);
            (ERepoState state, string? problem) = await StateOfAsync(config, repo, path);
            JobInfo? job = lastJobs.GetValueOrDefault(path);
            bool show = job != null && (!job.State.IsFinished() || (state != ERepoState.Ready && job.State != ERunState.Succeeded));
            List<string> usedBy = config.Projects.Where(other => other != project && other.SharedRepos.Any(shared => SameFolder(shared, folder))).Select(other => other.Id).ToList();
            return new RepoInfo(project?.Id, usedBy, folder, path, repo.Url, NullIfEmpty(repo.Branch), repo.Submodules,
                state, state == ERepoState.Ready ? CurrentBranch(path) : null, problem, show ? job!.Id : null, show ? job!.State : null);
        }));

        string? rootProblem = string.IsNullOrWhiteSpace(config.ProjectsRoot)
            ? "The projects root is not set. Choose the folder that holds your projects first."
            : PathReporter.FindRootProblem(config.ProjectsRoot.Trim());
        return new RepoReport(root, rootProblem ?? (tools.Find("git") == null ? "git is not installed on this PC." : null), repos);
    }

    public static bool SameFolder(string a, string b) => string.Equals(RepoFolder.Normalize(a), RepoFolder.Normalize(b), StringComparison.OrdinalIgnoreCase);

    public static string PathOf(string root, RepoConfig repo) =>
        RepoFolder.FindProblem(repo.Folder) != null ? "" : Path.GetFullPath(Path.Combine(root, RepoFolder.Normalize(repo.Folder)));

    public async Task<(ERepoState State, string? Problem)> StateOfAsync(AppConfig config, RepoConfig repo, string path)
    {
        if (RepoFolder.FindProblem(repo.Folder) is { } folderProblem)
        {
            return (ERepoState.Blocked, folderProblem);
        }

        if (File.Exists(path))
        {
            return (ERepoState.Blocked, "a file has this name");
        }

        try
        {
            if (!Directory.Exists(path) || !Directory.EnumerateFileSystemEntries(path).Any())
            {
                return string.IsNullOrWhiteSpace(repo.Url) || repo.Url.Contains(ConfigValidator.Placeholder)
                    ? (ERepoState.Blocked, "it has no address in the config yet")
                    : (ERepoState.Missing, null);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (ERepoState.Blocked, $"the folder cannot be read: {e.Message}");
        }

        if (!IsRepository(path))
        {
            return (ERepoState.Blocked, "the folder is there and not empty, but it is not a git repository");
        }

        if (tools.Find("git") == null)
        {
            return (ERepoState.Ready, null); // the report says that git is missing
        }

        string? origin = await OriginAsync(path);
        return origin == null ? (ERepoState.Blocked, "the folder is a git repository without a remote called origin")
            : GitUrl.IsSame(config, origin, repo.Url) ? (ERepoState.Ready, null)
            : (ERepoState.Blocked, $"the folder is a clone of another repository: {origin}");
    }

    public static bool IsRepository(string path) => Path.Exists(Path.Combine(path, ".git"));

    /// <summary>As it was given to git clone, without the user's own "insteadOf" rules.</summary>
    public async Task<string?> OriginAsync(string path) => NullIfEmpty(await GitAsync(path, "config", "--get", "remote.origin.url"));

    /// <summary>Output of a git command that only reads; empty when it fails.</summary>
    public async Task<string> GitAsync(string path, params string[] args)
    {
        // --git-dir: a damaged repository must not make git look in the folders above it.
        CapturedResult result = await runner.CaptureAsync(new ProcessSpec("git", ["--git-dir", Path.Combine(path, ".git"), ..args]), Timeout);
        return result.Succeeded ? result.StdOut.Trim() : "";
    }

    private static string? CurrentBranch(string path)
    {
        try
        {
            string git = Path.Combine(path, ".git");
            if (File.Exists(git))
            {
                git = Path.GetFullPath(File.ReadAllText(git).Replace("gitdir:", "").Trim(), path);
            }

            const string prefix = "ref: refs/heads/";
            string head = File.ReadAllText(Path.Combine(git, "HEAD")).Trim();
            return head.StartsWith(prefix) ? head[prefix.Length..] : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
