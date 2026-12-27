using Main.Bootstrapper;

namespace Main.Features.RemoteSessions;

public sealed class RemoteSessionsModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<RemoteSessionService>();
    }
}
