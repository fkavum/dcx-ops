using Main.Bootstrapper;

namespace Main.Features.Services;

public sealed class ServicesModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment) 
    {
        services.AddSingleton<PortCleaner>();
        services.AddSingleton<ServiceManager>();
    }
}
