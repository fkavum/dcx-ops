using Main.Bootstrapper;
using Main.Core.Processes;

namespace Main.Features.Repos;

public sealed class ReposModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<RepoInspector>();
        services.AddSingleton<RepoSetupService>();
        services.AddSingleton<RepoDetector>();
        services.AddSingleton(new ToolDefinition("git", "Setting up projects: cloning their repositories",
            "Mac: xcode-select --install. Linux: apt install git. Windows: install Git for Windows.", ["--version"],
            [@"C:\Program Files\Git\cmd", @"~\AppData\Local\Programs\Git\cmd"]));
    }
}
