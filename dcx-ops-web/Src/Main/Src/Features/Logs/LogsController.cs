using Main.Core.Streams;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Logs;

[ApiController]
[Route("api/logs")]
public sealed class LogsController(LogService logs, LogGroups groups) : ControllerBase
{
    /// <summary>The log sources of every project by where they run. Asks no host.</summary>
    [HttpGet("groups")]
    public IReadOnlyList<ProjectLogGroups> GetGroups() => groups.GetAll();

    /// <summary>Starts a tail; close it with DELETE /api/tails/{id}.</summary>
    [HttpPost("open")]
    public TailInfo Open(OpenLogRequest request) => logs.Open(request);
}
