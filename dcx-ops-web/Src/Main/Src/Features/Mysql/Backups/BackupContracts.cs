using System.Text.Json.Serialization;
using Main.Core.Config;

namespace Main.Features.Mysql.Backups;

// Twin: dcx-ops-client/src/features/mysql/backups/api.ts

/// <summary>A dump in one place, with what its details say.</summary>
/// <param name="TakenAt">From the details, else the time of the file.</param>
/// <param name="StoredAt">When it came there, by the clock of the place.</param>
public sealed record StoredDump(string File, EDumpSource Place, long Size, DateTime TakenAt, DateTime StoredAt, [property: JsonIgnore] DumpDetails? Details);

/// <summary>
/// Whose backups are meant. A folder holds the dumps of all environments, those made by hand, and whatever somebody put there, so each file has to
/// prove by its name and by its details that it belongs here.
/// </summary>
/// <param name="Targets">Its name, and the ones it had before.</param>
/// <param name="IncludeManual">Also those made by hand for the same target.</param>
public sealed record BackupOwner(string Server, string Environment, IReadOnlyList<string> Targets, bool IncludeManual)
{
    /// <summary>The time is in the name and in the details; one dump writes both at once.</summary>
    private static readonly TimeSpan NameTolerance = TimeSpan.FromMinutes(5);

    public string Folder => $"{MysqlNames.Folder}{Server}/";

    public bool Owns(StoredDump dump, string database) =>
        MysqlNames.TimeOf(dump.File, Server, database, Environment) is { } named
        && dump.Details is { BeforeRestore: false, Partial: false, SchemaOnly: false } details
        && (details.Scheduled || IncludeManual)
        && details.Database == database && details.Server == Server && details.Environment == Environment && Targets.Contains(details.Target)
        && dump.Size > 0 && details.Size == dump.Size
        && (details.TakenAt.ToUniversalTime() - named).Duration() <= NameTolerance;
}

public enum EBackupResult
{
    Succeeded,
    Failed,

    /// <summary>The host was offline, so nothing was tried.</summary>
    Skipped,
}

/// <param name="File">Null when there is none.</param>
/// <param name="JobId">Null when it did not come to that.</param>
/// <param name="Error">Null: good.</param>
public sealed record BackupPart(string Database, string? File, long Size, int Tables, double Seconds, string? JobId, string? Error);

/// <param name="Message">In a few words, for people.</param>
/// <param name="Parts">One for each database.</param>
/// <param name="Removed">How many old files were removed afterwards.</param>
public sealed record BackupRun(DateTime StartedAt, DateTime EndedAt, EBackupResult Result, string Message, IReadOnlyList<BackupPart> Parts, int Removed = 0)
{
    /// <summary>The backup is good, but the old ones could not be removed.</summary>
    public string? CleanupProblem { get; init; }

    /// <summary>Ended by the user: nobody has to be told.</summary>
    [JsonIgnore]
    public bool IsCancelled { get; init; }

    public long Size => Parts.Sum(part => part.Size);
}

/// <summary>The backups of a target, for the pages.</summary>
/// <param name="Backup">Null: none set up; the rest is empty then.</param>
/// <param name="OverdueAt">When there was no good one for too long. Null while it is off.</param>
/// <param name="Skips">Runs in a row that were skipped.</param>
public sealed record BackupInfo(
    string Target, BackupConfig? Backup, string ScheduleText, string Rules, DateTime? NextRun, DateTime? RunningSince, BackupRun? Last, BackupRun? LastGood,
    int Skips, bool IsOverdue, DateTime? OverdueAt);

/// <param name="IsOff">Nothing runs by itself in this instance.</param>
public sealed record BackupOverview(bool IsOff, IReadOnlyList<BackupInfo> Targets);

/// <param name="Backup">Need not be saved.</param>
public sealed record BackupPreviewRequest(string Target, BackupConfig Backup);

/// <param name="Problem">Why it cannot be saved; null when it can.</param>
/// <param name="Rules">What is kept, in words.</param>
/// <param name="OverdueText">When it counts as overdue, in words.</param>
/// <param name="Count">How many backups there are that the rules are about; a file in both places counts twice.</param>
/// <param name="Now">What the rules would remove of what is there now.</param>
/// <param name="Next">The same after one more backup, at its time.</param>
/// <param name="BucketProblem">Why the bucket could not be looked at. The lists hold only this PC then.</param>
public sealed record BackupPreview(
    string? Problem, string Rules, string OverdueText, int Count, IReadOnlyList<StoredDump> Now, IReadOnlyList<StoredDump> Next, DateTime? NextRun, string? BucketProblem);

/// <summary>For the list of dumps.</summary>
/// <param name="Scheduled">Names of all dumps that a schedule made.</param>
/// <param name="Next">What the next runs remove, as far as can be said now.</param>
/// <param name="BucketProblem">As in <see cref="BackupPreview"/>.</param>
public sealed record BackupFileMarks(IReadOnlyList<string> Scheduled, IReadOnlyList<StoredDump> Next, string? BucketProblem);
