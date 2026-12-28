using Main.Core.Config;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Status;

[ApiController]
[Route("api/status")]
public sealed class StatusController(StatusBoard board, StatusRoundsService rounds) : ControllerBase
{
    /// <summary>The last answers. Checks nothing.</summary>
    [HttpGet]
    public IReadOnlyList<StatusEntry> Get() => board.GetAll();

    /// <summary>Starts checks and returns at once, with "checking" set on what they are about.</summary>
    [HttpPost("check")]
    public IReadOnlyList<StatusEntry> Check(CheckRequest request) => board.Check(request);

    /// <summary>The checks that run by themselves, whether or not a page is open.</summary>
    [HttpGet("rounds")]
    public StatusRounds GetRounds() => rounds.Get();

    [HttpPut("rounds")]
    public StatusRounds SetRounds(RoundsRequest request) => rounds.Set(request);

    /// <summary>For a form: the check of one endpoint, which need not be in the config.</summary>
    [HttpPost("test-endpoint")]
    public Task<StatusResult> TestEndpoint(EndpointConfig endpoint, CancellationToken cancellationToken) => NetworkProbe.CheckAsync(endpoint, cancellationToken);
}
