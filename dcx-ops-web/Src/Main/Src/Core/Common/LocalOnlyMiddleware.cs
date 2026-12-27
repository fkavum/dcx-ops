namespace Main.Core.Common;

/// <summary>
/// The API can start processes and has no login, so a web page open in the same browser must not reach it. Two checks:
/// the Host must be a loopback name (stops DNS rebinding), and an Origin, when sent, must be this app itself
/// (stops cross-site POSTs and WebSockets). Consequence for features: a GET must never change anything.
/// </summary>
public sealed class LocalOnlyMiddleware(RequestDelegate next)
{
    private static readonly string[] LoopbackHosts = ["localhost", "127.0.0.1"];

    public async Task InvokeAsync(HttpContext context)
    {
        if (IsAllowed(context.Request))
        {
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new ApiError("DCX Ops only answers its own page on localhost."), AppJson.Options);
    }

    private static bool IsAllowed(HttpRequest request)
    {
        if (!LoopbackHosts.Contains(request.Host.Host, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        string origin = request.Headers.Origin.ToString();
        return origin.Length == 0 || string.Equals(origin, $"http://{request.Host.Value}", StringComparison.OrdinalIgnoreCase);
    }
}
