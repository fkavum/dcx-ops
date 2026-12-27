using Main.Core.Common;
using Main.Core.Streams;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Tails;

/// <summary>Like jobs, tails are started by the feature that knows the command.</summary>
[ApiController]
[Route("api/tails")]
public sealed class TailsController(ITailService tails) : ControllerBase
{
    [HttpGet]
    public IReadOnlyList<TailInfo> List() => tails.List();

    [HttpDelete("{id}")]
    public async Task<IActionResult> Stop(string id) => await tails.StopAsync(id) ? NoContent() : throw ApiException.NotFound($"No tail {id}");
}
