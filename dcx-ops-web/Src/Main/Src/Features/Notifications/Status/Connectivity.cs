using System.Net.Sockets;

namespace Main.Features.Notifications.Status;

/// <summary>Whether this PC has a network at all. Asked only when something elsewhere does not answer.</summary>
public interface IConnectivity
{
    Task<bool> IsOnlineAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Connects to a few servers that are always there, and sends nothing. By name: without a name server everything else fails too. The providers of the
/// messages are among them, so in a network that lets nothing else out it still answers what matters: could a message be delivered?
/// </summary>
public sealed class Connectivity : IConnectivity
{
    private static readonly string[] Servers = ["api.telegram.org", "discord.com", "one.one.one.one", "dns.google"];
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(4);

    public async Task<bool> IsOnlineAsync(CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(Limit);
        List<Task<bool>> tries = Servers.Select(server => ConnectAsync(server, stop.Token)).ToList();
        while (tries.Count > 0)
        {
            Task<bool> done = await Task.WhenAny(tries);
            tries.Remove(done);
            if (await done)
            {
                await stop.CancelAsync();
                return true;
            }
        }

        return false;
    }

    private static async Task<bool> ConnectAsync(string server, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(server, 443, cancellationToken);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            return false;
        }
    }
}
