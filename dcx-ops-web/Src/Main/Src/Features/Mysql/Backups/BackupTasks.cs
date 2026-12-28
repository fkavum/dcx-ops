using Main.Core.Config;
using Main.Core.Scheduling;

namespace Main.Features.Mysql.Backups;

/// <summary>One task for each target with a schedule, and one that notices when backups do not happen.</summary>
public sealed class BackupTasks(IConfigStore configStore, MysqlInspector inspector, BackupService backups, BackupSettings settings) : IBackgroundTaskSource
{
    public const string WatchId = "backup-watch";

    public static string IdOf(string target) => $"backup/{target}";

    public IEnumerable<BackgroundTask> GetTasks()
    {
        backups.Observe();
        List<MysqlTargetConfig> targets = configStore.Config.MysqlTargets.Where(target => target.Backup != null).ToList();
        List<BackgroundTask> tasks = targets.Select(target => new BackgroundTask(IdOf(target.Name), $"Backup of {target.Name}", target.Backup!.Schedule, token => backups.RunAsync(target.Name, token))
        {
            Description = Describe(target, target.Backup),
            Project = inspector.ProjectOf(target.Name),
            Page = $"/general/databases?backup={Uri.EscapeDataString(target.Name)}",
            Enabled = target.Backup.Enabled,
            SetEnabled = enabled => settings.SetEnabled(target.Name, enabled),
            Timeout = backups.TimeLimit + TimeSpan.FromMinutes(5), // it has the limit itself, and says so
        }).ToList();
        if (targets.Count > 0)
        {
            tasks.Add(new BackgroundTask(WatchId, "Backup watch", ScheduleConfig.EveryMinutes(5), _ => Task.FromResult<string?>(backups.CheckOverdue()))
            {
                Description = "Notices when a scheduled backup did not happen for too long",
                Page = "/general/databases",
                RunAtStart = true, // before a missed backup is made up for
            });
        }

        return tasks;
    }

    private string Describe(MysqlTargetConfig target, BackupConfig backup)
    {
        string what = backup.AllDatabases ? "All databases" : backup.Databases is { Count: > 0 } chosen ? string.Join(", ", chosen) : target.Database;
        string where = !backup.Upload ? "stays on this PC" : backup.KeepLocal ? "to the bucket and on this PC" : "to the bucket";
        return $"{what} ({inspector.EnvironmentOf(target)}), {where}. {Retention.Describe(backup).Split(". ")[0].TrimEnd('.')}";
    }
}
