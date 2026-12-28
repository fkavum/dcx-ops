using Main.Core.Common;
using Main.Core.Config;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Notifications.Status;

[ApiController]
[Route("api/status/notify")]
public sealed class StatusNotifyController(StatusWatch watch, StatusNotifySettings settings) : ControllerBase
{
    /// <summary>The switch of every item, and what was told about it.</summary>
    [HttpGet]
    public StatusNotifyState Get() => watch.Get();

    /// <summary>For one item or many.</summary>
    [HttpPut]
    public StatusNotifyState Set(StatusNotifyRequest request)
    {
        settings.Save(request);
        return watch.Get();
    }
}
