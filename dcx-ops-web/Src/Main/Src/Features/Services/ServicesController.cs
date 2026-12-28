using Main.Features.Jobs;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Services;

[ApiController]
[Route("api/services/{project}")]
public sealed class ServicesController(ServiceManager services) : ControllerBase
{
    [HttpGet]
    public Task<ProjectStatus> Get(string project, CancellationToken cancellationToken) => services.GetStatusAsync(project, cancellationToken);

    /// <summary>The job that starts them; each service then gets a job of its own (kind "service").</summary>
    [HttpPost("start")]
    public Task<JobInfo> Start(string project, StartRequest request) => services.StartAsync(project, request);

    [HttpPost("stop")]
    public Task<JobInfo> Stop(string project, StopRequest request) => services.StopAsync(project, request);

    /// <summary>The command lines of a start or stop, built by the code that runs them; also for a form that is not saved. Runs nothing.</summary>
    [HttpPost("preview")]
    public ServicePreview Preview(string project, PreviewRequest request) => services.Preview(project, request);
}
