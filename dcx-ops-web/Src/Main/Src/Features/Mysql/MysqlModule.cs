using Main.Bootstrapper;
using Main.Features.Mysql.Viewer;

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
    }
}
