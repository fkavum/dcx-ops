using Main.Bootstrapper;

namespace Main.Features.Transfer;

public sealed class TransferModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<ExportService>();
        services.AddSingleton<ImportService>();
    }
}
