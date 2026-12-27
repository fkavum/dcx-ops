using Main.Bootstrapper;

namespace Main.Features.Scripts;

public sealed class ScriptsModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<ScriptService>();
    }
}
