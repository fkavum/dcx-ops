using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Scheduling;
using Main.Features.Jobs;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Mysql.Backups;

public sealed record EnabledRequest(bool Enabled);

[ApiController]
[Route("api/mysql/backups")]
public sealed class BackupsController(
    IConfigStore configStore, MysqlInspector inspector, BackupSettings settings, BackupStates states, BackupService backups, BackupFiles files, RestoreTest restoreTest, IBackgroundScheduler scheduler, TimeProvider time)
    : ControllerBase
{
    /// <summary>Every target. Connects to nothing.</summary>
    [HttpGet]
    public BackupOverview Get()
    {
        Dictionary<string, BackgroundTaskInfo> tasks = scheduler.List().ToDictionary(task => task.Id);
        return new BackupOverview(scheduler.IsOff, configStore.Config.MysqlTargets.Select(target =>
        {
            if (target.Backup is not { } backup)
            {
                return new BackupInfo(target.Name, null, "", "", null, null, null, null, 0, false, null);
            }

            BackgroundTaskInfo? task = tasks.GetValueOrDefault(BackupTasks.IdOf(target.Name));
            return states.Use(target.Name, state =>
            {
                DateTime? overdueAt = backup.Enabled ? backups.OverdueAt(backup, state) : null;
                return new BackupInfo(target.Name, backup, ScheduleTimes.Describe(backup.Schedule), Retention.Describe(backup), task?.NextRun, task?.RunningSince, state.Last, state.LastGood, state.Skips,
                    overdueAt < time.GetUtcNow().UtcDateTime, overdueAt);
            }, save: false);
        }).ToList());
    }

    [HttpPut("{target}")]
    public BackupOverview Save(string target, BackupConfig form)
    {
        settings.Save(target, form);
        return Get();
    }

    [HttpPut("{target}/enabled")]
    public BackupOverview SetEnabled(string target, EnabledRequest request)
    {
        scheduler.SetEnabled(BackupTasks.IdOf(target), request.Enabled);
        return Get();
    }

    /// <summary>Ends the schedule. The backups stay.</summary>
    [HttpDelete("{target}")]
    public BackupOverview Remove(string target)
    {
        settings.Remove(target);
        return Get();
    }

    /// <summary>Also while the schedule is off. Returns at once.</summary>
    [HttpPost("{target}/run")]
    public BackupOverview Run(string target)
    {
        backups.ExpectByHand(target, true);
        try
        {
            scheduler.RunNow(BackupTasks.IdOf(target));
        }
        catch
        {
            backups.ExpectByHand(target, false);
            throw;
        }

        return Get();
    }

    /// <summary>What a schedule would mean, saved or not, and which files its rules would remove. Changes nothing.</summary>
    [HttpPost("preview")]
    public async Task<BackupPreview> Preview(BackupPreviewRequest request, CancellationToken cancellationToken)
    {
        MysqlTargetConfig target = inspector.Get(request.Target);
        BackupConfig backup = request.Backup;
        backup.FormerNames = target.Backup?.FormerNames;
        string overdue = $"{BackupTexts.Duration(BackupService.OverdueAfter(backup))} without a good backup";
        if (backup.FindProblem() is { } problem)
        {
            return new BackupPreview(problem, "", overdue, 0, [], [], null, null);
        }

        (IReadOnlyList<StoredDump> dumps, string? bucketProblem) = await files.ReadAsync(files.OwnerOf(target, backup).Folder, cancellationToken);
        DateTime? next = ScheduleTimes.Next(backup.Schedule, time.GetUtcNow().UtcDateTime, time.LocalTimeZone);
        return new BackupPreview(null, Retention.Describe(backup), overdue, files.GroupsOf(target, backup, dumps).Sum(group => group.Count()),
            files.FindOld(target, backup, dumps, null), files.FindOld(target, backup, dumps, next), next, backup.Upload ? bucketProblem : null);
    }

    /// <summary>For the list of dumps: which ones a schedule made, and which ones go next.</summary>
    [HttpGet("files")]
    public async Task<BackupFileMarks> Files(CancellationToken cancellationToken)
    {
        (IReadOnlyList<StoredDump> dumps, string? bucketProblem) = await files.ReadAsync(MysqlNames.Folder, cancellationToken);
        Dictionary<string, BackgroundTaskInfo> tasks = scheduler.List().ToDictionary(task => task.Id);
        return new BackupFileMarks(
            dumps.Where(dump => dump.Details?.Scheduled == true).Select(dump => dump.File).Distinct().ToList(),
            configStore.Config.MysqlTargets.Where(target => target.Backup is { Enabled: true })
                .SelectMany(target => tasks.GetValueOrDefault(BackupTasks.IdOf(target.Name))?.NextRun is { } next ? files.FindOld(target, target.Backup!, dumps, next) : []).ToList(),
            bucketProblem);
    }

    /// <summary>Restores a dump into a MySQL container that is made for it and removed again.</summary>
    [HttpPost("restore-test")]
    public JobInfo TestRestore(RestoreTestRequest request) => restoreTest.Start(request);
}
