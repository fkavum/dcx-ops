using Main.Bootstrapper;

namespace Main.Features.Projects;

public sealed class ProjectsModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<ProjectEditor>();
        services.AddSingleton<ProjectCatalog>();
    }
}
