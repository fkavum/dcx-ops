using System.Net;
using System.Net.Sockets;
using Main.Core.Processes;

namespace Main.Features.Mysql.Viewer;

/// <summary>
/// One connection to a MySQL server that only a program can reach: what the driver sends to a port of this PC goes to the
/// program's input, and its output comes back. The port takes one connection and is closed then.
/// </summary>
internal sealed class MysqlBridge : IAsyncDisposable
{
    private readonly IOpenProgram _program;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _relay;

    private MysqlBridge(IOpenProgram program, TcpListener listener)
    {
        _program = program;
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _relay = Task.Run(RelayAsync);
    }

    public int Port { get; }

    /// <summary>
    /// For the program's side: connects its input and output to an address, with nothing but bash and dd (cat would do, but
    /// busybox's holds small packets back). Ends when either side does, so that no session stays behind on the server.
    /// </summary>
    /// <param name="address">Shell text.</param>
    /// <param name="port">Shell text.</param>
    public static string ScriptFor(string address, string port) =>
        $$"""exec 3<>"/dev/tcp/{{address}}/{{port}}" || exit 1; exec 4<&0; dd bs=65536 <&3 2>/dev/null & down=$!; { dd bs=65536 <&4 >&3; kill $down; } 2>/dev/null & up=$!; wait $down; kill $up 2>/dev/null; exit 0""";

    public static MysqlBridge Open(IProcessRunner runner, ProcessSpec spec)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        try
        {
            return new MysqlBridge(runner.Open(spec), listener);
        }
        catch
        {
            listener.Stop();
            throw;
        }
    }

    /// <summary>Why the program ended; empty when it did not, or said nothing.</summary>
    public async Task<string> ExplainAsync()
    {
        await _program.WaitAsync(TimeSpan.FromSeconds(1));
        return _program.ErrorText.Trim();
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _relay;
        await _program.DisposeAsync();
        _stop.Dispose();
    }

    private async Task RelayAsync()
    {
        try
        {
            using Socket socket = await _listener.AcceptSocketAsync(_stop.Token);
            _listener.Stop();
            socket.NoDelay = true;
            await using var stream = new NetworkStream(socket);
            // Whichever side ends first ends the other: leaving closes the socket, and the program is closed by the owner.
            await Task.WhenAny(CopyAsync(stream, _program.Input), CopyAsync(_program.Output, stream));
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or IOException)
        {
        }
        finally
        {
            _listener.Stop();
        }
    }

    private async Task CopyAsync(Stream from, Stream to)
    {
        byte[] buffer = new byte[64 * 1024];
        try
        {
            int count;
            while ((count = await from.ReadAsync(buffer, _stop.Token)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, count), _stop.Token);
                await to.FlushAsync(_stop.Token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
        }
    }
}
