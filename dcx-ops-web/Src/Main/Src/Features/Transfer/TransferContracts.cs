namespace Main.Features.Transfer;

// Answers and requests of /api/transfer. Twin: dcx-ops-client/src/features/transfer/api.ts

/// <summary>Something that may not fit another PC. A value that could be a password is not in it.</summary>
/// <param name="Where">"projects/my-app/scripts/build", as in the config.</param>
public sealed record ReviewItem(string Where, string Value, string Note);

/// <summary>What an export holds.</summary>
/// <param name="Channels">For notifications.</param>
/// <param name="Alias">Its name; null when there is none.</param>
/// <param name="Omitted">The <see cref="ExportPart"/>s it does not hold, left out or missing. Not what the other PC did not have.</param>
/// <param name="Review">Absolute paths, and references that lead nowhere.</param>
public sealed record ExportSummary(
    int Hosts, int Projects, int Scripts, int Repos, int Databases, bool S3, int Channels, IReadOnlyList<string> Keys, int KnownHosts, string? Alias, string ProjectsRoot,
    IReadOnlyList<string> Omitted, IReadOnlyList<ReviewItem> Review);

/// <param name="Overwrite">Without it, an existing file is an error (409).</param>
public sealed record ExportRequest(string? Folder, string? FileName, bool Overwrite, bool WithoutSshKeys = false, bool WithoutS3 = false, bool WithoutNotifications = false);

public sealed record ExportResult(string Path, ExportSummary Summary);

/// <param name="Json">The content of the file, character for character.</param>
public sealed record ExportText(string Json);

/// <param name="Path">A file on this PC, or…</param>
/// <param name="Content">…its text, from a file chosen in the browser or pasted.</param>
/// <param name="ProjectsRoot">Null: the suggested one.</param>
/// <param name="CreateProjectsRoot">When it does not exist.</param>
/// <param name="SshDir">Null: the suggested one. Not used when this PC has a config and the file no keys: then its own folder stays.</param>
/// <param name="KeepOtherKeys">Leave the keys that only this PC has. Otherwise they are only in the backup.</param>
/// <param name="Fingerprint">For the import itself: what the preview was made of.</param>
public sealed record ImportRequest(
    string? Path, string? Content, string? ProjectsRoot, bool CreateProjectsRoot, string? SshDir, bool KeepOtherKeys, string? Fingerprint)
{
    /// <summary>A record would print the content, keys and all, into the first log line or message it gets into.</summary>
    public override string ToString() => nameof(ImportRequest);
}

public enum EChange
{
    Same,
    New,
    Changed,
    Removed,
}

/// <summary>One part of the config. Values are never in it, only names.</summary>
public sealed record SectionChange(string Name, EChange State, IReadOnlyList<string> Added, IReadOnlyList<string> Changed, IReadOnlyList<string> Removed);

/// <param name="State">Changed: this PC has another key under this name, which goes to the backup.</param>
public sealed record KeyChange(string Name, string Type, string Fingerprint, bool IsDefault, EChange State);

/// <param name="Exported">As it was on the other PC.</param>
/// <param name="Value">What this import would use.</param>
/// <param name="Exists">It is a folder on this PC.</param>
public sealed record FolderChoice(string Exported, string Value, bool Exists, string? Problem);

/// <param name="Name">An <see cref="ExportPart"/>.</param>
/// <param name="Effect">What that means for this PC.</param>
public sealed record OmittedPart(string Name, string Effect);

/// <param name="Omitted">Parts the file does not hold. Nothing of them is changed on this PC.</param>
/// <param name="Problems">While there are some, nothing can be imported.</param>
/// <param name="HasSetup">This PC has a config or keys already; they are copied to a backup first.</param>
/// <param name="SshDirIsFixed">This PC's own folder stays, because the file has no keys for another one.</param>
/// <param name="OtherKeys">Keys that only this PC has. Empty when the file holds none: then they stay anyway.</param>
/// <param name="AliasShells">Titles of the shells that would get the alias.</param>
/// <param name="FoldersFound">Repositories of the config that are under the projects root already.</param>
public sealed record ImportPreview(
    string Fingerprint, DateTime ExportedAt, string AppVersion, ExportSource Source, ExportSummary Contents, IReadOnlyList<OmittedPart> Omitted, IReadOnlyList<string> Problems, bool HasSetup,
    FolderChoice ProjectsRoot, FolderChoice SshDir, bool SshDirIsFixed, IReadOnlyList<SectionChange> Sections, IReadOnlyList<KeyChange> Keys, IReadOnlyList<string> OtherKeys,
    EChange KnownHosts, string? Alias, IReadOnlyList<string> AliasShells, IReadOnlyList<string> FoldersFound, IReadOnlyList<string> FoldersMissing,
    IReadOnlyList<ReviewItem> Review);

public enum EStepState
{
    Done,

    /// <summary>It was like that already.</summary>
    Unchanged,
    Failed,

    /// <summary>Not tried, because an earlier step failed or there is nothing to do.</summary>
    Skipped,
}

public sealed record ImportStep(string Title, EStepState State, string? Detail);

/// <param name="Link">Page of the app where it is done; null: not on one.</param>
public sealed record TodoItem(string Text, string? Link = null, string? LinkTitle = null);

/// <param name="Todo">What the user still has to do, in this order.</param>
public sealed record ImportResult(bool Ok, IReadOnlyList<ImportStep> Steps, IReadOnlyList<TodoItem> Todo, IReadOnlyList<ReviewItem> Review, string? BackupDir);
