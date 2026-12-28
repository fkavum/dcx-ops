using Main.Bootstrapper;
using Main.Core.Scheduling;
using Main.Features.Logs.Alerts;

namespace Main.Features.Logs;

public sealed class LogsModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<LogService>();
        services.AddSingleton<LogGroups>();
        services.AddSingleton<ContainerList>();
        services.AddSingleton<HostLinks>();
        services.AddSingleton<LogHistory>();

        services.AddSingleton<AlertStore>();
        services.AddSingleton<RuleTester>();
        services.AddSingleton<LogWatcher>();
        services.AddHostedService(provider => provider.GetRequiredService<LogWatcher>());
        services.AddSingleton<IBackgroundTaskSource, LogAlertTask>();
    }
}
