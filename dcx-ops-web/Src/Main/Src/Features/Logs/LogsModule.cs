using Main.Bootstrapper;

namespace Main.Features.Logs;

public sealed class LogsModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<LogService>();
        services.AddSingleton<LogGroups>();
        services.AddSingleton<ContainerList>();
    }
}
