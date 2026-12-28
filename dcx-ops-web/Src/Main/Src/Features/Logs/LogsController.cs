using Main.Core.Streams;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Logs;

[ApiController]
[Route("api/logs")]
public sealed class LogsController(LogService logs, LogGroups groups, ContainerList containers) : ControllerBase
{
    /// <summary>The log sources of every project by where they run. Asks no host.</summary>
    [HttpGet("groups")]
    public IReadOnlyList<ProjectLogGroups> GetGroups() => groups.GetAll();

    /// <summary>Starts a tail; close it with DELETE /api/tails/{id}.</summary>
    [HttpPost("open")]
    public TailInfo Open(OpenLogRequest request) => logs.Open(request);

    /// <summary>For a form: is the container or the file there. Starts nothing.</summary>
    [HttpPost("test")]
    public Task<LogTest> Test(TestLogRequest request, CancellationToken cancellationToken) => logs.TestAsync(request, cancellationToken);

    /// <summary>For a form: the containers to choose from. A POST because it logs in to the host.</summary>
    [HttpPost("containers")]
    public Task<ContainerListing> GetContainers(ContainersRequest request, CancellationToken cancellationToken) => containers.GetAsync(request.Host, cancellationToken);
}
