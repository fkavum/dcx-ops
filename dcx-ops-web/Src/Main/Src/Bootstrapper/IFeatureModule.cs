namespace Main.Bootstrapper;

/// <summary>
/// One per folder under Src/Features. Any non-abstract implementation with a parameterless constructor is found at
/// startup, so adding a feature touches no shared file. Controllers are found by ASP.NET itself.
/// </summary>
public interface IFeatureModule
{
    void AddServices(IServiceCollection services, IHostEnvironment environment);

    /// <summary>Only for endpoints that are not controllers (WebSockets, minimal APIs).</summary>
    void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
    }
}
