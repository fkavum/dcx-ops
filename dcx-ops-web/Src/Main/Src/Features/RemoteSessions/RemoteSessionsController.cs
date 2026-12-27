using Main.Core.Streams;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.RemoteSessions;

/// <param name="Host">Empty = this PC.</param>
public sealed record SessionRequest(string? Host, string Session, bool FromStart = false);

public sealed record RemoveSessionsRequest(string? Host, List<string> Sessions);

[ApiController]
[Route("api/remote-sessions")]
public sealed class RemoteSessionsController(RemoteSessionService sessions) : ControllerBase
{
    /// <summary>Connects to the host.</summary>
    [HttpGet]
    public Task<SessionList> List(string? host, CancellationToken cancellationToken) => sessions.ListAsync(host, cancellationToken);

    [HttpPost("follow")]
    public TailInfo Follow(SessionRequest request) => sessions.Follow(request.Host, request.Session, request.FromStart);

    [HttpPost("stop")]
    public Task Stop(SessionRequest request) => sessions.StopAsync(request.Host, request.Session);

    [HttpPost("remove")]
    public Task Remove(RemoveSessionsRequest request) => sessions.RemoveAsync(request.Host, request.Sessions);
}
