using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Status;

[ApiController]
[Route("api/status")]
public sealed class StatusController(StatusBoard board) : ControllerBase
{
    /// <summary>The last answers. Checks nothing.</summary>
    [HttpGet]
    public IReadOnlyList<StatusEntry> Get() => board.GetAll();

    /// <summary>Starts checks and returns at once, with "checking" set on what they are about.</summary>
    [HttpPost("check")]
    public IReadOnlyList<StatusEntry> Check(CheckRequest request) => board.Check(request);
}
