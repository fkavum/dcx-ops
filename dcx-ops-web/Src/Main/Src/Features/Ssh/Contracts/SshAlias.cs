namespace Main.Features.Ssh.Contracts;

// Answers and requests of /api/ssh/alias. Twin: dcx-ops-client/src/features/ssh/alias.ts

public enum EAliasShell
{
    Zsh,
    Bash,
    Fish,

    /// <summary>pwsh, version 6 and later.</summary>
    PowerShell,

    /// <summary>powershell.exe, version 5, part of Windows.</summary>
    WindowsPowerShell,
    Cmd,
}

public enum EAliasState
{
    NotSet,
    Set,

    /// <summary>There, but not what would be written now: another config path or name, or missing in one of the shell's files.</summary>
    Outdated,

    /// <summary>The marker lines are damaged; see the note.</summary>
    Broken,
}

/// <param name="Name">The installed name, else the default one.</param>
/// <param name="WithCopy">There is one for scp and one for sftp too.</param>
/// <param name="Shells">The shells on this PC.</param>
public sealed record AliasStatus(string Name, bool WithCopy, string ConfigFile, bool ConfigExists, IReadOnlyList<AliasShellStatus> Shells);

/// <param name="Files">Where it is; empty when not set.</param>
/// <param name="Lines">The commands found there now.</param>
/// <param name="Suggested">In use on this PC, as far as can be seen.</param>
/// <param name="Reload">Command that brings a change into an open terminal; null when none is needed.</param>
public sealed record AliasShellStatus(
    EAliasShell Id, string Title, EAliasState State, IReadOnlyList<string> Files, IReadOnlyList<string> Lines, bool Suggested, string? Note, string? Reload);

public enum EAliasChange
{
    CreateFile,
    AddBlock,
    ReplaceBlock,
    RemoveBlock,
    DeleteFile,
}

/// <param name="LinkTarget">The file that is really written, when the path is a link.</param>
/// <param name="Text">The block that is written or removed.</param>
/// <param name="OldText">The block that is replaced.</param>
public sealed record AliasFileChange(string Path, string? LinkTarget, EAliasChange Action, string Text, string? OldText);

/// <summary>What a request would do. Nothing is changed while there are problems.</summary>
/// <param name="BackupDir">Where a file is copied to before its first change.</param>
public sealed record AliasPlan(IReadOnlyList<AliasFileChange> Changes, IReadOnlyList<string> Problems, string BackupDir);

/// <summary>The alias is then in exactly these shells; with none it is removed.</summary>
public sealed record AliasRequest(string? Name, bool WithCopy, IReadOnlyList<EAliasShell>? Shells);
