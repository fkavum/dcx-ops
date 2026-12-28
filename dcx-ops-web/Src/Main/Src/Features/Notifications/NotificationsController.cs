using Main.Core.Config;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Notifications;

[ApiController]
[Route("api/notifications")]
public sealed class NotificationsController(Notifier notifier, NotificationSettings settings, NotificationLog log, NotificationMutes mutes) : ControllerBase
{
    /// <summary>Newest first.</summary>
    [HttpGet("sent")]
    public IReadOnlyList<NotificationEntry> GetSent(int limit = 200) => log.List(limit);

    [HttpPost("sent/{id}/again")]
    public NotificationEntry Resend(string id) => notifier.Resend(id);

    [HttpGet("mutes")]
    public MuteState GetMutes() => mutes.Get();

    [HttpPut("mutes")]
    public MuteState SetMute(MuteRequest request) => mutes.Set(request);

    [HttpPut("channels")]
    public void Save(ChannelRequest request) => settings.Save(request.Original, request.Form);

    [HttpDelete("channels")]
    public void Remove(string name) => settings.Remove(name);

    /// <summary>When the status checks lead to a message.</summary>
    [HttpPut("status-rules")]
    public void SaveRules(StatusRulesConfig rules) => settings.SaveRules(rules);

    /// <summary>With the values of the form, saved or not. Sends one message.</summary>
    [HttpPost("channels/test")]
    public Task<ChannelTestResult> Test(ChannelRequest request, CancellationToken cancellationToken) => settings.TestAsync(request, cancellationToken);
}
