using Main.Core.Streams;
using Main.Features.Jobs;

namespace Main.Features.Repos;

// Answers and requests of /api/repos. Twin: dcx-ops-client/src/features/repos/api.ts

public enum ERepoState
{
    /// <summary>No such folder, or an empty one: it can be set up.</summary>
    Missing,

    /// <summary>A clone of the expected repository.</summary>
    Ready,

    /// <summary>Something else is in its place, or the config entry is unusable. It is never touched; see the problem.</summary>
    Blocked,
}

/// <param name="Project">Project id; null for General.</param>
/// <param name="UsedBy">Ids of the other projects that need it (their "sharedRepos").</param>
/// <param name="CurrentBranch">What is checked out now; null when it is not a branch.</param>
/// <param name="JobId">The last set up of this folder, while it runs or when it did not succeed.</param>
public sealed record RepoInfo(
    string? Project, IReadOnlyList<string> UsedBy, string Folder, string Path, string Url, string? Branch, bool Submodules,
    ERepoState State, string? CurrentBranch, string? Problem, string? JobId, ERunState? JobState);

/// <param name="Problem">Why nothing can be set up now; null when it can.</param>
public sealed record RepoReport(string ProjectsRoot, string? Problem, IReadOnlyList<RepoInfo> Repos);

/// <param name="Folders">Folders from the config; null for everything that is missing.</param>
public sealed record SetUpRequest(IReadOnlyList<string>? Folders);

public sealed record SetUpResult(IReadOnlyList<JobInfo> Jobs);

public enum EFoundState
{
    /// <summary>Not in the config yet.</summary>
    New,

    /// <summary>In the config with another address or submodule setting.</summary>
    Changed,
    Same,

    /// <summary>Cannot be listed; see the problem.</summary>
    Unusable,
}

/// <summary>A repository that was found under the projects root.</summary>
/// <param name="Project">Where it belongs: a project id, or "" for General. From the config, else a guess. Null: no idea.</param>
/// <param name="ConfiguredUrl">What the config says now, when it is listed.</param>
public sealed record FoundRepo(
    string Folder, string? Url, string? Branch, bool Submodules, string? Project, EFoundState State, string? ConfiguredUrl, string? Problem);

/// <param name="Shared">Per project id: folders of other owners' repositories that its scripts and logs lead into.</param>
public sealed record FoundRepos(IReadOnlyList<FoundRepo> Repos, IReadOnlyDictionary<string, IReadOnlyList<string>> Shared);

/// <param name="Project">Project id, or "" for General.</param>
public sealed record RepoChoice(string Folder, string Project);

/// <summary>Which of the found repositories go into the config; address, branch and submodules are read from the folder again.</summary>
public sealed record SaveReposRequest(IReadOnlyList<RepoChoice> Repos);
