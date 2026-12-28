using Main.Core.Config;
using Main.Core.Streams;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.RemoteSessions;

/// <param name="Host">Empty = this PC.</param>
public sealed record SessionRequest(string? Host, string Session, bool FromStart = false);

public sealed record SessionNotifyRequest(string? Host, string Session, ENotifyEnd Notify);

public sealed record RemoveSessionsRequest(string? Host, List<string> Sessions);

public enum ESessionKey
{
    Enter,
    CtrlC,
    CtrlD,
}

/// <param name="Text">One line, sent exactly as it is. Or <paramref name="Key"/>.</param>
/// <param name="Enter">Press Enter after the text.</param>
/// <param name="Hidden">Only while the terminal does not show what is typed, else 409: the log would keep it.</param>
public sealed record SessionInputRequest(string? Host, string Session, string? Text = null, ESessionKey? Key = null, bool Enter = true, bool Hidden = false)
{
    /// <summary>Without the text: ASP.NET can log the arguments of an action.</summary>
    public override string ToString() => $"Input for {Session}";
}

[ApiController]
[Route("api/remote-sessions")]
public sealed class RemoteSessionsController(RemoteSessionService sessions) : ControllerBase
{
    /// <summary>Connects to the host.</summary>
    [HttpGet]
    public Task<SessionList> List(string? host, CancellationToken cancellationToken) => sessions.ListAsync(host, cancellationToken);

    [HttpPost("follow")]
    public TailInfo Follow(SessionRequest request) => sessions.Follow(request.Host, request.Session, request.FromStart);

    /// <summary>Whether a message is sent when it ends.</summary>
    [HttpPut("notify")]
    public Task SetNotify(SessionNotifyRequest request, CancellationToken cancellationToken) => sessions.SetNotifyAsync(request.Host, request.Session, request.Notify, cancellationToken);

    [HttpPost("stop")]
    public Task Stop(SessionRequest request) => sessions.StopAsync(request.Host, request.Session);

    /// <summary>Answers a script that asks something. Returns nothing; what the script does with it is in the log.</summary>
    [HttpPost("input")]
    public Task Input(SessionInputRequest request) => sessions.SendInputAsync(request);

    [HttpPost("remove")]
    public Task Remove(RemoveSessionsRequest request) => sessions.RemoveAsync(request.Host, request.Sessions);
}
