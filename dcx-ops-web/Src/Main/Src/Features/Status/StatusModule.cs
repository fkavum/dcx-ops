using Main.Bootstrapper;
using Main.Core.Scheduling;

namespace Main.Features.Status;

public sealed class StatusModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<SshProbe>();
        services.AddSingleton<MysqlProbe>();
        services.AddSingleton<LocalProbe>();
        services.AddSingleton<StatusCatalog>();
        services.AddSingleton<StatusMonitor>();
        services.AddSingleton<IStatusMonitor>(provider => provider.GetRequiredService<StatusMonitor>());
        services.AddHostedService(provider => provider.GetRequiredService<StatusMonitor>());
        services.AddSingleton(provider => new StatusBoard(provider.GetRequiredService<StatusCatalog>().GetChecks, monitor: provider.GetRequiredService<StatusMonitor>()));
        services.AddSingleton<StatusRoundsService>();
        services.AddSingleton<IBackgroundTaskSource, StatusRoundsTask>();

        // Looking up a name blocks a pool thread. With the default minimum (one per core), a dead name server and a few dozen
        // checks at once would leave none for the rest of the app.
        ThreadPool.GetMinThreads(out int workers, out int ports);
        ThreadPool.SetMinThreads(Math.Max(workers, 64), ports);
    }
}
