using Main.Bootstrapper;
using Main.Core.Scheduling;
using Main.Features.Mysql.Backups;
using Main.Features.Mysql.Viewer;
using Main.Features.Status;

namespace Main.Features.Mysql;

public sealed class MysqlModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<MysqlCommands>();
        services.AddSingleton<MysqlInspector>();
        services.AddSingleton<MysqlSessions>();
        services.AddSingleton<ViewerService>();
        services.AddSingleton<TargetSettings>();
        services.AddSingleton<DumpStore>();
        services.AddSingleton<DumpBucket>();
        services.AddSingleton<DumpService>();
        services.AddSingleton<RestoreService>();

        services.AddSingleton<BackupStates>();
        services.AddSingleton<BackupSettings>();
        services.AddSingleton<BackupFiles>();
        services.AddSingleton<TargetProbe>(provider => provider.GetRequiredService<MysqlProbe>().CheckAsync);
        services.AddSingleton<BackupService>();
        services.AddSingleton<RestoreTest>();
        services.AddSingleton<IBackgroundTaskSource, BackupTasks>();
    }
}
