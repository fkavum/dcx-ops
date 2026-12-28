using Main.Core.Config;
using Main.Core.Streams;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Logs;

[ApiController]
[Route("api/logs")]
public sealed class LogsController(LogService logs, LogGroups groups, ContainerList containers, LogHistory history, IConfigStore configStore) : ControllerBase
{
    /// <summary>The log sources of every project by where they run. Asks no host.</summary>
    [HttpGet("groups")]
    public IReadOnlyList<ProjectLogGroups> GetGroups() => groups.GetAll();

    /// <summary>Starts a tail; close it with DELETE /api/tails/{id}.</summary>
    [HttpPost("open")]
    public TailInfo Open(OpenLogRequest request) => logs.Open(request);

    /// <summary>Lines from before those that a pane has. A POST because it may log in to a host.</summary>
    [HttpPost("older")]
    public Task<LogPart> GetOlder(OlderRequest request, CancellationToken cancellationToken) =>
        history.ReadAsync(LogPlace.Find(configStore.Config, request.Project, request.Service, request.Environment, request.Source), request.Before, request.Lines, cancellationToken);

    /// <summary>For a form: is the container or the file there. Starts nothing.</summary>
    [HttpPost("test")]
    public Task<LogTest> Test(TestLogRequest request, CancellationToken cancellationToken) => logs.TestAsync(request, cancellationToken);

    /// <summary>For a form: the containers to choose from. A POST because it logs in to the host.</summary>
    [HttpPost("containers")]
    public Task<ContainerListing> GetContainers(ContainersRequest request, CancellationToken cancellationToken) => containers.GetAsync(request.Host, cancellationToken);
}
