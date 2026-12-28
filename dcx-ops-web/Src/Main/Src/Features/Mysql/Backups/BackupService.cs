using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Scheduling;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Notifications;
using Main.Features.Status;

namespace Main.Features.Mysql.Backups;

/// <summary>Asks whether a target can be reached; the check of the status pages.</summary>
public delegate Task<StatusResult> TargetProbe(MysqlTargetConfig target, CancellationToken cancellationToken);

/// <summary>
/// One run of a schedule, from the question whether the host is there to the message about the result, and the look for backups that did not
/// happen. When it runs is up to the scheduler, see <see cref="BackupTasks"/>.
/// </summary>
public sealed class BackupService(
    IConfigStore configStore, MysqlInspector inspector, DumpService dumps, BackupFiles files, BackupStates states, IJobService jobs, INotifier notifier, TargetProbe probe, TimeProvider time,
    IHostApplicationLifetime? lifetime = null)
{
    public const int DefaultSkips = 3;
    private const string Page = "/general/databases";

    private readonly DateTime _startedAt = time.GetUtcNow().UtcDateTime;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _servers = new();
    private readonly ConcurrentDictionary<string, bool> _byHand = new();
    private readonly ConcurrentDictionary<string, bool> _running = new();

    /// <summary>A run that was missed starts this long after the app: the page comes first, and the network has a moment.</summary>
    internal TimeSpan StartDelay { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>For all databases of a target, and the wait for another run on the same server.</summary>
    internal TimeSpan TimeLimit { get; init; } = TimeSpan.FromHours(12);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>The next run of this target was asked for by the user: no delay, and a skip is not counted.</summary>
    public void ExpectByHand(string target, bool expected)
    {
        if (expected)
        {
            _byHand[target] = true;
        }
        else
        {
            _byHand.TryRemove(target, out _);
        }
    }

    /// <summary>For the scheduler.</summary>
    /// <returns>What came out. A failed run is an exception with the reason.</returns>
    public async Task<string?> RunAsync(string name, CancellationToken token)
    {
        bool byHand = _byHand.TryRemove(name, out _);
        if (!byHand && _startedAt + StartDelay - Now is { } wait && wait > TimeSpan.Zero && wait <= StartDelay)
        {
            await Task.Delay(wait, token);
        }

        DateTime started = Now;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeLimit);
        BackupRun run;
        _running[name] = true;
        try
        {
            run = await MakeAsync(name, started, limit.Token);
        }
        catch (Exception e)
        {
            await LeaveIfStoppingAsync(token);
            run = Failed(e is OperationCanceledException ? $"Not finished within {BackupTexts.Duration(TimeLimit)}." : e.Message, []);
        }
        finally
        {
            _running.TryRemove(name, out _);
        }

        await LeaveIfStoppingAsync(token);
        Finish(name, run, byHand);
        return run.Result == EBackupResult.Failed ? throw new InvalidOperationException(run.Message) : run.Message;

        BackupRun Failed(string message, IReadOnlyList<BackupPart> parts) => new(started, Now, EBackupResult.Failed, message, parts);
    }

    /// <summary>
    /// When the app ends, its jobs end first. That is no failure: the run must still be open when the scheduler is told to stop, which then
    /// repeats it at the next start.
    /// </summary>
    private async Task LeaveIfStoppingAsync(CancellationToken token)
    {
        if (lifetime?.ApplicationStopping.IsCancellationRequested == true)
        {
            await Task.Delay(Timeout.Infinite, token);
        }

        token.ThrowIfCancellationRequested();
    }

    private async Task<BackupRun> MakeAsync(string name, DateTime started, CancellationToken cancellationToken)
    {
        SemaphoreSlim server = _servers.GetOrAdd(inspector.ServerOf(inspector.Get(name)), _ => new SemaphoreSlim(1, 1));
        await server.WaitAsync(cancellationToken);
        try
        {
            MysqlTargetConfig target = inspector.Get(name); // again: it may have waited for hours
            BackupConfig backup = target.Backup ?? throw ApiException.NotFound($"No backups are set up for \"{name}\".");
            StatusResult status = await probe(target, cancellationToken);
            if (IsOutOfReach(target, status))
            {
                return new BackupRun(started, Now, EBackupResult.Skipped, $"Skipped: host offline. {status.Message}", []);
            }

            List<BackupPart> parts = [];
            foreach (string database in await FindDatabasesAsync(target, backup, cancellationToken))
            {
                parts.Add(await DumpAsync(target, backup, database, cancellationToken));
            }

            List<BackupPart> bad = parts.Where(part => part.Error != null).ToList();
            if (bad.Count > 0 || parts.Count == 0)
            {
                string message = parts.Count == 0 ? $"There is no database on {name}, or the login may not see one."
                    : string.Join(" ", bad.Select(part => $"{part.Database}: {part.Error}")) + (parts.Count > bad.Count ? $" Good: {string.Join(", ", parts.Except(bad).Select(part => part.Database))}." : "");
                return new BackupRun(started, Now, EBackupResult.Failed, message, parts) { IsCancelled = bad.Count > 0 && bad.All(part => part.JobId != null && jobs.Get(part.JobId)?.State == ERunState.Cancelled) };
            }

            return await CleanUpAsync(target, new BackupRun(started, Now, EBackupResult.Succeeded, "", parts), cancellationToken);
        }
        finally
        {
            server.Release();
        }
    }

    /// <summary>
    /// Nothing is there to talk to, as on a train. Not a stopped container or a refused login: the host has answered then, and that is for
    /// somebody to look at.
    /// </summary>
    internal bool IsOutOfReach(MysqlTargetConfig target, StatusResult status) =>
        status.Problem == EProblem.HostOffline
        || status.Problem == EProblem.Server && target.Mode == EMysqlMode.Direct && configStore.Config.IsLocalHost(target.Host) && target.Address.ToLowerInvariant() is not ("localhost" or "127.0.0.1" or "::1");

    private async Task<IReadOnlyList<string>> FindDatabasesAsync(MysqlTargetConfig target, BackupConfig backup, CancellationToken cancellationToken) =>
        backup.AllDatabases ? (await inspector.DescribeAsync(target, cancellationToken)).Databases.Select(database => database.Name).ToList()
        : backup.Databases is { Count: > 0 } chosen ? chosen.Distinct().ToList() : [target.Database];

    private async Task<BackupPart> DumpAsync(MysqlTargetConfig target, BackupConfig backup, string database, CancellationToken cancellationToken)
    {
        (string File, DumpDetails Details)? saved = null;
        JobInfo job;
        try
        {
            job = dumps.StartScheduled(target, database, backup.Upload, backup.KeepLocal, (file, details) => saved = (file, details));
        }
        catch (ApiException e)
        {
            return new BackupPart(database, null, 0, 0, 0, null, e.Message);
        }

        job = await jobs.FinishAsync(job.Id, cancellationToken);
        return new BackupPart(database, saved?.File, saved?.Details.Size ?? 0, saved is { Details: var details } ? details.Tables.Union(details.Views).Count() : 0, saved?.Details.Seconds ?? 0, job.Id,
            job.State == ERunState.Succeeded ? null : BackupTexts.WhyNot(job));
    }

    private async Task<BackupRun> CleanUpAsync(MysqlTargetConfig target, BackupRun run, CancellationToken cancellationToken)
    {
        int removed = 0;
        string? problem = null;
        try
        {
            removed = await files.RemoveOldAsync(target, run.Parts, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            problem = e.Message; // the backup itself is good
        }

        string what = run.Parts.Count == 1 ? run.Parts[0].Database : BackupTexts.Count(run.Parts.Count, "database");
        string message = $"{what}, {ProgressLine.Format(run.Size)} in {BackupTexts.Count(Math.Max(1, (int)Math.Ceiling(run.Parts.Sum(part => part.Seconds))), "second")}{(target.Backup!.Upload ? ", in the bucket" : "")}"
                         + (removed > 0 ? $". {BackupTexts.Count(removed, "old backup")} removed" : "")
                         + (problem != null ? $". Old backups could not be removed: {problem}" : "");
        return run with { EndedAt = Now, Message = message, Removed = removed, CleanupProblem = problem };
    }

    // ---- telling the user

    private void Finish(string name, BackupRun run, bool byHand)
    {
        MysqlTargetConfig? target = configStore.Config.FindMysqlTarget(name);
        if (target?.Backup is not { } backup)
        {
            return; // taken away meanwhile
        }

        bool isOn = backup.Notify is { Enabled: true };
        NotificationEvent? message = states.Use(name, state =>
        {
            state.Last = run;
            switch (run.Result)
            {
                case EBackupResult.Succeeded:
                    bool hadTold = state.HasTold;
                    state.LastGood = run;
                    state.ForgetTold();
                    return hadTold ? About(target, ENotificationSeverity.Recovered, $"Backup of {name} works again", DescribeParts(target, run))
                        : backup.NotifySuccess ? About(target, ENotificationSeverity.Info, $"Backup of {name} done", DescribeParts(target, run)) with { DedupKey = null } : null;

                case EBackupResult.Failed:
                    state.Skips = 0;
                    if (run.IsCancelled)
                    {
                        return null;
                    }

                    state.ToldFailure |= isOn;
                    return About(target, ENotificationSeverity.Problem, $"Backup of {name} failed", [run.Message, ..DescribeSaved(target, run), DescribeLastGood(state), "No old backup was removed."]) with
                    {
                        RepeatAfter = TimeSpan.FromHours(20), // one that fails every hour is said once a day, one that fails every day each time
                    };

                default:
                    state.Skips += byHand ? 0 : 1;
                    if (state.Skips < (backup.NotifyAfterSkips ?? DefaultSkips) || state.ToldSkips)
                    {
                        return null;
                    }

                    state.ToldSkips = isOn;
                    return About(target, ENotificationSeverity.Problem, $"Backup of {name} skipped {BackupTexts.Count(state.Skips, "time")} in a row: host offline", [run.Message, DescribeLastGood(state)]);
            }
        });
        if (message != null)
        {
            notifier.Notify(backup.Notify, message);
        }

        if (run.CleanupProblem is { } problem)
        {
            notifier.Notify(backup.Notify, About(target, ENotificationSeverity.Problem, $"Backup of {name} is done, but old ones could not be removed", [problem]) with { DedupKey = $"backup/{name}/cleanup", RepeatAfter = TimeSpan.FromHours(20) });
        }
    }

    /// <summary>
    /// For the watch: backups that did not happen, for whatever reason, also because the app was not running. Said once, until the next good one.
    /// </summary>
    public string CheckOverdue()
    {
        Observe();
        List<string> late = [];
        int count = 0;
        foreach (MysqlTargetConfig target in configStore.Config.MysqlTargets.Where(target => target.Backup is { Enabled: true }))
        {
            count++;
            BackupConfig backup = target.Backup!;
            NotificationEvent? message = states.Use(target.Name, state =>
            {
                if (Now < OverdueAt(backup, state))
                {
                    return null;
                }

                late.Add(target.Name);
                if (state.ToldOverdue || _running.ContainsKey(target.Name))
                {
                    return null;
                }

                state.ToldOverdue = backup.Notify is { Enabled: true };
                bool wasTried = state.Last != null && state.Last.StartedAt > BaselineOf(state);
                return About(target, ENotificationSeverity.Problem, $"No backup of {target.Name} for {BackupTexts.Duration(Now - BaselineOf(state))}",
                [
                    DescribeLastGood(state), $"It should run: {ScheduleTimes.Describe(backup.Schedule)}.",
                    wasTried ? $"The last try, {LocalTime(state.Last!.StartedAt)}: {state.Last.Message}" : "There was no try since. DCX Ops was probably not running.",
                ]) with { DedupKey = $"backup/{target.Name}/overdue" };
            });
            if (message != null)
            {
                notifier.Notify(backup.Notify, message);
            }
        }

        return late.Count > 0 ? $"Overdue: {string.Join(", ", late)}" : count == 0 ? "No schedule is on" : $"{BackupTexts.Count(count, "schedule")}, none overdue";
    }

    /// <summary>Notices what was switched or changed, here or in the file, since the last look. Must be quick.</summary>
    public void Observe()
    {
        ConfigSnapshot snapshot = configStore.Current;
        if (snapshot.Status == EConfigStatus.Ok)
        {
            states.SwitchOffWhere(name => snapshot.Config.FindMysqlTarget(name)?.Backup == null, Now);
        }

        foreach (MysqlTargetConfig target in snapshot.Config.MysqlTargets.Where(target => target.Backup != null))
        {
            string schedule = JsonSerializer.Serialize(target.Backup!.Schedule, AppJson.Options);
            bool isOn = target.Backup.Enabled;
            bool changed = states.Use(target.Name, state => schedule != state.Schedule || isOn != state.WasOn || state.Since > Now, save: false);
            if (changed)
            {
                states.Use(target.Name, state =>
                {
                    if (isOn != state.WasOn)
                    {
                        state.ForgetTold();
                    }

                    (state.Schedule, state.WasOn, state.Since) = (schedule, isOn, Now);
                    return true;
                });
            }
        }
    }

    public static TimeSpan OverdueAfter(BackupConfig backup) => backup.OverdueHours is { } hours ? TimeSpan.FromHours(hours) : 2 * BackupTexts.PeriodOf(backup.Schedule);

    public DateTime OverdueAt(BackupConfig backup, BackupState state) => BaselineOf(state) + OverdueAfter(backup);

    /// <summary>The last good one, but not from before it was switched on or changed. One in the future is from a wrong clock.</summary>
    private DateTime BaselineOf(BackupState state) => state.LastGood?.EndedAt is { } good && good > state.Since && good <= Now ? good : state.Since;

    private NotificationEvent About(MysqlTargetConfig target, ENotificationSeverity severity, string title, IReadOnlyList<string> lines) => new(severity, title)
    {
        Lines = lines,
        Project = inspector.ProjectOf(target.Name),
        Environment = inspector.EnvironmentOf(target),
        Item = target.Name,
        DedupKey = $"backup/{target.Name}",
        RepeatAfter = TimeSpan.Zero, // the state knows what was said
        Page = Page,
    };

    private IReadOnlyList<string> DescribeParts(MysqlTargetConfig target, BackupRun run) =>
    [
        .. run.Parts.Select(part => DescribePart(target, part)),
        run.CleanupProblem != null ? "Old backups could not be removed." : run.Removed > 0 ? $"{BackupTexts.Count(run.Removed, "old backup")} removed." : "No old backup removed.",
    ];

    private IReadOnlyList<string> DescribeSaved(MysqlTargetConfig target, BackupRun run) => run.Parts.Where(part => part.Error == null).Select(part => $"Good: {DescribePart(target, part)}").ToList();

    private string DescribePart(MysqlTargetConfig target, BackupPart part) =>
        string.Create(CultureInfo.InvariantCulture, $"{part.Database} ({inspector.EnvironmentOf(target)}): {ProgressLine.Format(part.Size)}, {BackupTexts.Count(part.Tables, "table")}, {part.Seconds:0.#} s");

    private string DescribeLastGood(BackupState state) => state.LastGood is { } good ? $"Last good backup: {LocalTime(good.EndedAt)}." : "There is no good backup by this schedule yet.";

    private string LocalTime(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), time.LocalTimeZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
