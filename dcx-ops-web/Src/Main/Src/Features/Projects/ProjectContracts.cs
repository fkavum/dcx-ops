using Main.Core.Config;

namespace Main.Features.Projects;

// Answers and requests of /api/projects and /api/general. Described in dcx-ops-manager/docs/project-model.md.

public sealed record ProjectCounts(int Services, int Environments, int LogSources, int Endpoints, int Scripts, int Repos, int Databases);

/// <summary>One project of the main config file, whether its definition can be read or not.</summary>
/// <param name="Counts">Null when it cannot.</param>
/// <param name="Problems">How many issues of the severities error and reference it has.</param>
public sealed record ProjectListEntry(string Id, string Name, string? Description, ProjectFile File, ProjectCounts? Counts, int Problems);

/// <summary>Secrets are masked.</summary>
/// <param name="Saved">False for a GET, and for a change that was only validated.</param>
/// <param name="Project">Null for General.</param>
/// <param name="General">Null for a project.</param>
/// <param name="Issues">What is wrong or unfinished in all of it, also what was so before.</param>
public sealed record ProjectAnswer(bool Saved, ProjectConfig? Project, GeneralConfig? General, ProjectFile? File, IReadOnlyList<ConfigIssue> Issues);

/// <param name="Id">May be left out with <paramref name="UseExisting"/>: then it is the one in the file.</param>
/// <param name="File">Null: in the config folder. Else a file or folder below the projects root, normally in a repository of the project.</param>
/// <param name="UseExisting">Take the definition that is there already, as after pulling a repository that brings one. The other fields are ignored.</param>
public sealed record CreateProjectRequest(string? Id, string? Name, string? Description, string? RootPath, string? File, bool UseExisting = false);

/// <param name="File">As in <see cref="CreateProjectRequest"/>; null: the config folder.</param>
/// <param name="UseExisting">There is a definition already: use that one instead of ours.</param>
/// <param name="KeepOld">Leave the file where it was. Otherwise it goes to the backups.</param>
public sealed record MoveProjectRequest(string? File, bool UseExisting = false, bool KeepOld = false);

public sealed record OrderRequest(IReadOnlyList<string> Order);
