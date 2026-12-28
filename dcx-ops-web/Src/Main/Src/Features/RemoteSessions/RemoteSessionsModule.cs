using Main.Bootstrapper;
using Main.Core.Scheduling;

namespace Main.Features.RemoteSessions;

public sealed class RemoteSessionsModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<RemoteSessionService>();
        services.AddSingleton<RunNotices>();
        services.AddSingleton<IBackgroundTaskSource, RunWatcher>();
    }
}
