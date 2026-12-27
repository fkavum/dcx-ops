namespace Main.Bootstrapper;

public static class FeatureModules
{
    private static readonly IReadOnlyList<IFeatureModule> Modules = typeof(FeatureModules).Assembly.GetTypes()
        .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IFeatureModule).IsAssignableFrom(type))
        .OrderBy(type => type.FullName, StringComparer.Ordinal)
        .Select(type => (IFeatureModule)Activator.CreateInstance(type)!)
        .ToList();

    public static void AddFeatureModules(this IServiceCollection services, IHostEnvironment environment)
    {
        foreach (IFeatureModule module in Modules)
        {
            module.AddServices(services, environment);
        }
    }

    public static void MapFeatureModules(this IEndpointRouteBuilder endpoints)
    {
        foreach (IFeatureModule module in Modules)
        {
            module.MapEndpoints(endpoints);
        }
    }
}
