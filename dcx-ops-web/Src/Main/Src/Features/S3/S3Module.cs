using Main.Bootstrapper;

namespace Main.Features.S3;

public sealed class S3Module : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<S3Storage>();
        services.AddSingleton<S3Settings>();
    }
}
