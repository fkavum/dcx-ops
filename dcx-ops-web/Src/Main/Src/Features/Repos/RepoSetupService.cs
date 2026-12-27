using System.Collections.Concurrent;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Ssh;

namespace Main.Features.Repos;

/// <summary>Clones repositories of the config that are not on this PC, one job each.</summary>
public sealed class RepoSetupService(IConfigStore configStore, RepoInspector inspector, SshFolder sshFolder, IJobService jobs, IToolResolver tools)
{
    /// <summary>More would only share the same line, and git servers limit the logins at one time.</summary>
    private const int AtOnce = 3;

    private readonly SemaphoreSlim _startLock = new(1);
    private readonly SemaphoreSlim _slots = new(AtOnce);

    /// <summary>Job per absolute path. A finished one is replaced by the next.</summary>
    private readonly ConcurrentDictionary<string, string> _jobs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Starts what is missing. What runs already is not started twice, its job is in the answer too.</summary>
    /// <param name="folders">Null for all.</param>
    public async Task<IReadOnlyList<JobInfo>> StartAsync(IReadOnlyList<string>? folders)
    {
        await _startLock.WaitAsync();
        try
        {
            AppConfig config = configStore.Config;
            tools.Require("git");
            RepoReport report = await inspector.InspectAsync(config);
            if (report.Problem != null)
            {
                throw ApiException.Conflict(report.Problem);
            }

            List<RepoInfo> chosen = folders == null
                ? report.Repos.Where(repo => repo.State == ERepoState.Missing).ToList()
                : folders.Select(folder => report.Repos.FirstOrDefault(repo => RepoInspector.SameFolder(repo.Folder, folder))
                                           ?? throw ApiException.NotFound($"No repository \"{folder}\" in the config.")).Distinct().ToList();
            if (chosen.FirstOrDefault(repo => repo.State == ERepoState.Blocked) is { } blocked)
            {
                throw ApiException.Conflict($"{blocked.Folder} cannot be set up: {blocked.Problem}.");
            }

            // From the outside in: a repository inside another one's folder must come after it.
            chosen = chosen.Where(repo => repo.State == ERepoState.Missing).OrderBy(repo => repo.Path, StringComparer.Ordinal).ToList();
            string? sshConfig = await PrepareSshAsync(config, chosen);
            return chosen.Select(repo => FindRunning(repo.Path) ?? Start(config, repo, sshConfig)).ToList();
        }
        finally
        {
            _startLock.Release();
        }
    }

    /// <summary>Finds out once, before twenty jobs fail for the same reason. Null: the app has no ssh, and nothing here needs it for sure.</summary>
    private async Task<string?> PrepareSshAsync(AppConfig config, List<RepoInfo> repos)
    {
        List<GitUrl> addresses = repos.Select(repo => GitUrl.ParseSsh(repo.Url)).OfType<GitUrl>().ToList();
        if (addresses.Count == 0 && !repos.Any(repo => repo.Submodules))
        {
            return null;
        }

        SshHome home = SshHome.Of(config);
        string knownHosts = SshFolder.ReadOrEmpty(home.KnownHostsFile);
        foreach (GitUrl address in addresses.DistinctBy(address => (address.Host, address.Port)))
        {
            HostConfig? known = address.FindHost(config);
            HostConfig host = known ?? new HostConfig { Name = address.Host, Address = address.Host, Port = address.Port ?? 22 };
            string? key = home.KeyOf(host);
            if (key == null || !File.Exists(home.KeyFile(key)))
            {
                throw ApiException.Conflict(key == null
                    ? $"The app has no ssh key yet, and {host.Name} needs one. Add it on General / Hosts / SSH."
                    : $"The ssh key \"{key}\" for {host.Name} does not exist. Choose another one on General / Hosts / SSH.");
            }

            if (HostKeys.Find(knownHosts, HostKeys.NameOf(host)).Count == 0)
            {
                throw ApiException.Conflict(known == null
                    ? $"The repositories are on \"{address.Host}\", which is not a host of the config. Add it on General / Hosts / SSH (kind: git), then use \"Trust host key\" there."
                    : $"The host key of \"{host.Name}\" is not trusted yet. Use \"Trust host key\" on General / Hosts / SSH, then try again.");
            }
        }

        if (home.DefaultKey == null && addresses.Count == 0)
        {
            return null;
        }

        await sshFolder.WriteConfigAsync();
        return home.ConfigFile;
    }

    private JobInfo? FindRunning(string path) =>
        _jobs.TryGetValue(path, out string? id) && jobs.Get(id) is { } job && !job.State.IsFinished() ? job : null;

    private JobInfo Start(AppConfig config, RepoInfo repo, string? sshConfig)
    {
        RepoConfig entry = config.AllRepos().Select(item => item.Repo).First(item => RepoInspector.SameFolder(item.Folder, repo.Folder));
        var command = new CloneCommand(config, entry, sshConfig, OperatingSystem.IsWindows());

        // The folder around it may be a repository that is being cloned right now.
        List<JobInfo> outer = _jobs.Where(item => repo.Path.StartsWith(item.Key + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .Select(item => jobs.Get(item.Value)).OfType<JobInfo>().Where(job => !job.State.IsFinished()).ToList();

        JobInfo started = jobs.Start(new JobRequest(RepoInspector.JobKind, $"Set up {repo.Folder}")
        {
            Project = repo.Project,
            CommandLine = command.Clone(repo.Path).Display,
            Meta = new Dictionary<string, string> { ["folder"] = repo.Folder, [RepoInspector.PathMeta] = repo.Path },
            Body = async (context, cancellationToken) =>
            {
                foreach (JobInfo job in outer)
                {
                    context.WriteLine($"Waiting for \"{job.Title}\", which this folder is in.");
                    if ((await jobs.WaitAsync(job.Id, cancellationToken)).State != ERunState.Succeeded)
                    {
                        throw new InvalidOperationException($"\"{job.Title}\" did not succeed, and this folder is inside of it.");
                    }
                }

                if (!_slots.Wait(0, CancellationToken.None))
                {
                    context.WriteLine($"Waiting for its turn, {AtOnce} at a time.");
                    await _slots.WaitAsync(cancellationToken);
                }

                try
                {
                    return await CloneAsync(context, config, entry, repo.Path, command, cancellationToken);
                }
                finally
                {
                    _slots.Release();
                }
            },
        });
        _jobs[repo.Path] = started.Id;
        return started;
    }

    /// <summary>
    /// Everything happens in a folder next to the final one, which appears only when all is done. So a failure, a cancel or a crash
    /// never leaves half a repository under the right name.
    /// </summary>
    private async Task<int> CloneAsync(IJobContext context, AppConfig config, RepoConfig repo, string path, CloneCommand command, CancellationToken cancellationToken)
    {
        await RequireMissingAsync();
        string parent = Path.GetDirectoryName(path)!;
        string part = Path.Combine(parent, $".{Path.GetFileName(path)}.dcx-ops-part");
        Directory.CreateDirectory(parent);
        DeleteFolder(part); // of an app that was killed
        try
        {
            foreach (ProcessSpec step in command.Configure(part).Prepend(command.Clone(part)))
            {
                int code = await context.RunAsync(step, cancellationToken);
                if (code != 0)
                {
                    context.WriteLine("\nNot set up; nothing is left behind. After correcting the cause, press \"Set up\" again.");
                    if (GitUrl.ParseSsh(repo.Url) != null)
                    {
                        context.WriteLine("If the server refused the key: its public part must be in your account there. General / Hosts / SSH, \"Install key\" shows it, and \"Test\" tries it.");
                    }

                    return code;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            await RequireMissingAsync(); // that took a while
            if (Directory.Exists(path))
            {
                Directory.Delete(path); // empty, or this throws
            }

            await MoveAsync(part, path);
            context.WriteLine($"\nReady: {path}");
            return 0;
        }
        finally
        {
            DeleteFolder(part);
        }

        async Task RequireMissingAsync()
        {
            (ERepoState state, string? problem) = await inspector.StateOfAsync(config, repo, path);
            if (state != ERepoState.Missing)
            {
                throw new InvalidOperationException(problem == null ? $"{path} is there already." : $"{path}: {problem}. It is left as it is.");
            }
        }
    }

    /// <summary>On Windows a virus scanner may still hold one of the new files.</summary>
    private static async Task MoveAsync(string from, string to)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception e) when (OperatingSystem.IsWindows() && i < 10 && e is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(500);
            }
        }
    }

    private static void DeleteFolder(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            // git writes its objects read-only, and Windows does not delete such files.
            foreach (FileInfo file in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Where(file => file.IsReadOnly))
            {
                file.IsReadOnly = false;
            }
        }

        Directory.Delete(path, recursive: true);
    }
}
