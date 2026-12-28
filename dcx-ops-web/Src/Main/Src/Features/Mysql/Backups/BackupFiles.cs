using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Streams;
using Main.Features.Jobs;

namespace Main.Features.Mysql.Backups;

/// <summary>Finds the backups of a target on this PC and in the bucket, and removes the old ones after a run.</summary>
public sealed class BackupFiles(IConfigStore configStore, MysqlInspector inspector, DumpStore store, DumpBucket bucket, IJobService jobs, TimeProvider time)
{
    /// <summary>The clock of the bucket and that of this PC: further apart, and the ages of backups cannot be trusted.</summary>
    internal static readonly TimeSpan MaxClockDifference = TimeSpan.FromHours(1);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public BackupOwner OwnerOf(MysqlTargetConfig target, BackupConfig rules)
    {
        // A name that another target has now is that one's.
        IEnumerable<string> former = (rules.FormerNames ?? []).Where(name => configStore.Config.FindMysqlTarget(name) == null);
        return new BackupOwner(MysqlInspector.ServerNameOf(target), inspector.EnvironmentOf(target), [target.Name, ..former], rules.IncludeManual);
    }

    public IReadOnlyList<StoredDump> ReadLocal(string folder) => store.List().Where(dump => dump.File.StartsWith(folder, StringComparison.Ordinal))
        .Select(dump => new StoredDump(dump.File, EDumpSource.Local, dump.Size, dump.TakenAt, File.GetLastWriteTimeUtc(store.PathOf(dump.File)), dump.Details)).ToList();

    public async Task<IReadOnlyList<StoredDump>> ReadBucketAsync(string folder, CancellationToken cancellationToken) => (await bucket.ListWithDetailsAsync(folder, cancellationToken))
        .Select(item => new StoredDump(item.File.Name, EDumpSource.S3, item.File.Size, item.Details?.TakenAt ?? item.File.ModifiedAt, item.File.ModifiedAt, item.Details)).ToList();

    /// <summary>Both places, for a look. A bucket that is not set up is no problem.</summary>
    public async Task<(IReadOnlyList<StoredDump> Dumps, string? BucketProblem)> ReadAsync(string folder, CancellationToken cancellationToken)
    {
        IReadOnlyList<StoredDump> local = ReadLocal(folder);
        if (!bucket.Status.Configured)
        {
            return (local, null);
        }

        try
        {
            return ([..local, ..await ReadBucketAsync(folder, cancellationToken)], null);
        }
        catch (Exception e) when (e is ApiException or InvalidOperationException)
        {
            return (local, e.Message);
        }
    }

    /// <summary>Those of the rules of one target, by place and database.</summary>
    public IEnumerable<IGrouping<(EDumpSource Place, string Database), StoredDump>> GroupsOf(MysqlTargetConfig target, BackupConfig rules, IEnumerable<StoredDump> dumps)
    {
        BackupOwner owner = OwnerOf(target, rules);
        return dumps.Where(dump => dump.Place == EDumpSource.Local || rules.Upload)
            .Select(dump => (Dump: dump, MysqlNames.OriginOf(dump.File)?.Database))
            .Where(item => item.Database != null && IsMeant(target, rules, item.Database) && owner.Owns(item.Dump, item.Database))
            .GroupBy(item => (item.Dump.Place, item.Database!), item => item.Dump);
    }

    /// <summary>For the form and the list; removes nothing.</summary>
    /// <param name="nextRun">Null: as things are now. Else as if another backup had been made at that time.</param>
    public IReadOnlyList<StoredDump> FindOld(MysqlTargetConfig target, BackupConfig rules, IEnumerable<StoredDump> dumps, DateTime? nextRun) =>
        GroupsOf(target, rules, dumps).SelectMany(group =>
        {
            if (nextRun is not { } next)
            {
                return Retention.FindOld(rules, group, Now, time.LocalTimeZone);
            }

            bool getsOne = group.Key.Place == EDumpSource.S3 || rules.KeepLocal || !rules.Upload;
            IEnumerable<StoredDump> then = getsOne ? group.Append(new StoredDump("", group.Key.Place, 1, next, next, null)) : group;
            return Retention.FindOld(rules, then, next, time.LocalTimeZone);
        }).ToList();

    /// <summary>
    /// After a run in which every database went well. Everything is looked at before anything is removed, and whatever looks odd removes nothing.
    /// </summary>
    /// <param name="target">As it was in the run.</param>
    /// <param name="made">The backups of the run.</param>
    /// <returns>How many files were removed.</returns>
    public async Task<int> RemoveOldAsync(MysqlTargetConfig target, IReadOnlyList<BackupPart> made, CancellationToken cancellationToken)
    {
        // The config of now: the rules may have been changed, or taken away, during a long dump.
        MysqlTargetConfig? current = configStore.Config.FindMysqlTarget(target.Name);
        if (current?.Backup is not { } rules || !Retention.HasRules(rules) || rules.FindProblem() != null || made.Count == 0 || made.Any(part => part.Error != null || part.File == null))
        {
            return 0;
        }

        BackupOwner owner = OwnerOf(current, rules), before = OwnerOf(target, rules);
        if (owner.Server != before.Server || owner.Environment != before.Environment)
        {
            return 0; // it is another place now
        }

        List<StoredDump> old = [];
        foreach (EDumpSource place in new[] { EDumpSource.Local, EDumpSource.S3 }.Where(place => place == EDumpSource.Local || rules.Upload && target.Backup!.Upload))
        {
            IReadOnlyList<StoredDump> all = place == EDumpSource.Local ? ReadLocal(owner.Folder) : await ReadBucketAsync(owner.Folder, cancellationToken);
            foreach (BackupPart part in made)
            {
                List<StoredDump> own = all.Where(dump => owner.Owns(dump, part.Database)).ToList();
                StoredDump? fresh = own.FirstOrDefault(dump => dump.File == part.File);
                if (place == EDumpSource.S3 || target.Backup is { Upload: false } or { KeepLocal: true })
                {
                    CheckFresh(fresh, part, place);
                }

                old.AddRange(Retention.FindOld(rules, own, Now, time.LocalTimeZone).Where(dump => made.All(other => other.File != dump.File)));
            }
        }

        HashSet<string> inUse = jobs.List(new JobQuery(Active: true, Limit: int.MaxValue)).Select(job => job.Meta.GetValueOrDefault("file")).OfType<string>().ToHashSet();
        old.RemoveAll(dump => inUse.Contains(dump.File)); // e.g. it is being restored; the next run looks again
        return old.Count == 0 ? 0 : await RemoveAsync(target.Name, rules, old, cancellationToken);
    }

    /// <summary>The list must hold what was put there a moment ago. If not, it is not the list we think it is.</summary>
    private void CheckFresh(StoredDump? fresh, BackupPart part, EDumpSource place)
    {
        if (fresh == null)
        {
            throw new InvalidOperationException($"{(place == EDumpSource.S3 ? "The bucket does not list" : "This PC does not have")} {part.File}, which was just saved there. Nothing was removed.");
        }

        if (place == EDumpSource.S3 && (fresh.StoredAt - Now).Duration() > MaxClockDifference)
        {
            throw new InvalidOperationException($"The clock of this PC and that of the bucket differ by {BackupTexts.Duration((fresh.StoredAt - Now).Duration())}, so the age of the backups is not certain. Nothing was removed.");
        }
    }

    /// <summary>As a job, so that it can be read later what was removed and why.</summary>
    private async Task<int> RemoveAsync(string target, BackupConfig rules, IReadOnlyList<StoredDump> old, CancellationToken cancellationToken)
    {
        int removed = 0;
        JobInfo job = jobs.Start(new JobRequest("mysql-cleanup", $"Remove {BackupTexts.Count(old.Count, "old backup")} of {target}")
        {
            Project = inspector.ProjectOf(target),
            CommandLine = Retention.Describe(rules),
            Meta = new Dictionary<string, string> { ["target"] = target, ["scheduled"] = "true" },
            Body = async (context, token) =>
            {
                foreach (StoredDump dump in old)
                {
                    token.ThrowIfCancellationRequested();
                    if (dump.Place == EDumpSource.Local)
                    {
                        store.Delete(dump.File);
                    }
                    else
                    {
                        await bucket.DeleteAsync(dump.File, token);
                    }

                    removed++;
                    context.WriteLine($"Removed {(dump.Place == EDumpSource.Local ? "on this PC" : "in the bucket")}: {dump.File} ({ProgressLine.Format(dump.Size)})");
                }

                return 0;
            },
        });
        job = await jobs.FinishAsync(job.Id, cancellationToken);
        return job.State == ERunState.Succeeded ? removed : throw new InvalidOperationException($"{removed} of {old.Count} were removed, then: {job.Error ?? job.State.ToString()}");
    }

    /// <summary>For all databases the folders tell which there are.</summary>
    private static bool IsMeant(MysqlTargetConfig target, BackupConfig rules, string database) =>
        rules.AllDatabases || (rules.Databases is { Count: > 0 } chosen ? chosen : [target.Database]).Contains(database);
}
