using Main.Core.Processes;
using Main.Core.Streams;

namespace Main.Features.Services;

/// <summary>Ends what still listens on a port of this PC. Leaves alone Docker, whose helper holds the ports of all containers, and the app.</summary>
public sealed class PortCleaner(IProcessRunner runner, IToolResolver tools)
{
    private static readonly string[] Docker = ["com.docke", "docker", "vpnkit", "rootlessk", "wslrelay"];

    /// <returns>Exit code: 0 also when there was nothing to do.</returns>
    public async Task<int> FreeAsync(IReadOnlyCollection<int> ports, IOutputWriter output, CancellationToken cancellationToken)
    {
        int result = 0;
        foreach (int port in ports.Distinct())
        {
            foreach ((int pid, string name) in await FindAsync(port, output, cancellationToken))
            {
                if (pid == Environment.ProcessId || Docker.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                {
                    output.WriteLine($"Port {port}: left to {name} ({pid})");
                    continue;
                }

                output.WriteLine($"Port {port}: ending {name} ({pid})");
                CapturedResult ended = await runner.CaptureAsync(OperatingSystem.IsWindows()
                    ? new ProcessSpec("taskkill", "/PID", pid.ToString(), "/T", "/F")
                    : new ProcessSpec("bash", "-c", "kill \"$1\"; for i in 1 2 3 4 5 6 7 8 9 10; do kill -0 \"$1\" 2>/dev/null || exit 0; sleep 0.3; done; kill -9 \"$1\"", "free-port", pid.ToString()),
                    TimeSpan.FromSeconds(15), cancellationToken);
                if (!ended.Succeeded)
                {
                    output.WriteLine($"Port {port}: {name} ({pid}) could not be ended. {ended.StdErr.Trim()}");
                    result = 1;
                }
            }
        }

        return result;
    }

    private async Task<List<(int Pid, string Name)>> FindAsync(int port, IOutputWriter output, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() && tools.Find("lsof") == null)
        {
            output.WriteLine($"Port {port}: not looked at, because lsof is not installed.");
            return [];
        }

        // One "pid<tab>name" per line.
        CapturedResult result = await runner.CaptureAsync(OperatingSystem.IsWindows()
            ? new ProcessSpec("powershell", "-NoProfile", "-Command",
                $"Get-NetTCPConnection -State Listen -LocalPort {port} -ErrorAction SilentlyContinue | Select-Object -ExpandProperty OwningProcess -Unique | ForEach-Object {{ \"$_`t$((Get-Process -Id $_).ProcessName)\" }}")
            : new ProcessSpec("bash", "-c", "lsof -nP -iTCP:\"$1\" -sTCP:LISTEN -Fpc | awk '/^p/ { pid = substr($0, 2) } /^c/ { print pid \"\\t\" substr($0, 2) }'", "find-port", port.ToString()),
            TimeSpan.FromSeconds(15), cancellationToken);
        return result.StdOut.Split('\n').Select(line => line.Trim().Split('\t')).Where(parts => parts.Length == 2 && int.TryParse(parts[0], out _))
            .Select(parts => (int.Parse(parts[0]), parts[1])).ToList();
    }
}
