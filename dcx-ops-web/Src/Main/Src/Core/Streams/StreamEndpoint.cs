using System.Net.WebSockets;
using System.Text.Json;
using Main.Core.Common;

namespace Main.Core.Streams;

/// <summary>
/// WS /api/streams/{id}?tailBytes=N — for jobs and tails alike.
/// Binary frames are output bytes. Text frames are JSON: {"type":"info",…status} first, {"type":"skipped","bytes":n}
/// before output that does not start where the last one ended, {"type":"end",…status} last, or
/// {"type":"notFound"} alone. The server closes after "end" and "notFound"; nothing is expected from the client.
/// </summary>
public static class StreamEndpoint
{
    public static void MapStreamEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/streams/{id}", HandleAsync);
    }

    private static async Task HandleAsync(
        HttpContext context, string id, long? tailBytes, IEnumerable<IStreamProvider> providers, IHostApplicationLifetime lifetime)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            throw ApiException.BadRequest("This address only answers WebSocket connections.");
        }

        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        // An open viewer must not hold up the shutdown of the app.
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        Task watcher = WatchForCloseAsync(socket, gone);
        try
        {
            using IStreamHandle? stream = providers.Select(provider => provider.Open(id)).FirstOrDefault(handle => handle != null);
            if (stream == null)
            {
                await SendJsonAsync(socket, new { type = "notFound" }, gone.Token);
            }
            else
            {
                await SendStreamAsync(socket, stream, tailBytes, gone.Token);
            }

            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, gone.Token);
            // The browser answers the close; leaving before that would look like a broken connection to it.
            await watcher.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or TimeoutException)
        {
            // The viewer left or the app is stopping.
        }
        finally
        {
            await gone.CancelAsync();
            await watcher;
        }
    }

    private static async Task SendStreamAsync(WebSocket socket, IStreamHandle stream, long? tailBytes, CancellationToken cancellationToken)
    {
        await SendStatusAsync("info");

        OutputLog.Reader reader = stream.Output.OpenReader(tailBytes);
        byte[] buffer = new byte[64 * 1024];
        long skipped = 0;
        int count;
        while ((count = await reader.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (reader.SkippedBytes > skipped)
            {
                await SendJsonAsync(socket, new { type = "skipped", bytes = reader.SkippedBytes - skipped }, cancellationToken);
                skipped = reader.SkippedBytes;
            }

            await socket.SendAsync(buffer.AsMemory(0, count), WebSocketMessageType.Binary, true, cancellationToken);
        }

        await SendStatusAsync("end");

        Task SendStatusAsync(string type)
        {
            StreamStatus status = stream.Status;
            return SendJsonAsync(
                socket, new { type, status.Id, status.Kind, status.Title, status.CommandLine, status.State, status.ExitCode, status.Error },
                cancellationToken);
        }
    }

    private static async Task SendJsonAsync(WebSocket socket, object message, CancellationToken cancellationToken) =>
        await socket.SendAsync(
            JsonSerializer.SerializeToUtf8Bytes(message, AppJson.Options), WebSocketMessageType.Text, true, cancellationToken);

    /// <summary>Reading is the only way to notice that the browser has closed the socket.</summary>
    private static async Task WatchForCloseAsync(WebSocket socket, CancellationTokenSource gone)
    {
        byte[] buffer = new byte[256];
        try
        {
            while ((await socket.ReceiveAsync(buffer, gone.Token)).MessageType != WebSocketMessageType.Close)
            {
            }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException)
        {
        }

        await gone.CancelAsync();
    }
}
