using Main.Core.Config;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Repos;

[ApiController]
[Route("api/repos")]
public sealed class ReposController(IConfigStore configStore, RepoInspector inspector, RepoSetupService setup, RepoDetector detector) : ControllerBase
{
    [HttpGet]
    public Task<RepoReport> Get() => inspector.InspectAsync(configStore.Config);

    /// <summary>Clones what is missing, one job per repository.</summary>
    [HttpPost("set-up")]
    public async Task<SetUpResult> SetUp(SetUpRequest request) => new(await setup.StartAsync(request.Folders));

    /// <summary>The repositories in the projects folder, compared with the config. Changes nothing.</summary>
    [HttpGet("found")]
    public Task<FoundRepos> Find() => detector.FindAsync();

    [HttpPost("found")]
    public async Task<RepoReport> Save(SaveReposRequest request)
    {
        await detector.SaveAsync(request);
        return await inspector.InspectAsync(configStore.Config);
    }
}
