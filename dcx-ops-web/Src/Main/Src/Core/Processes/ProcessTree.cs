using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Main.Core.Processes;

/// <summary>Stops programs together with everything they started.</summary>
internal static partial class ProcessTree
{
    private const int SigTerm = 15;
    private const int SigKill = 9;
    private static readonly TimeSpan GraceTime = TimeSpan.FromSeconds(3);

    public static async Task StopAsync(IReadOnlyCollection<Process> processes)
    {
        List<Process> running = processes.Where(process => !process.HasExited).ToList();
        if (running.Count == 0)
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            running.ForEach(process => process.Kill(entireProcessTree: true));
        }
        else
        {
            await StopUnixAsync(running.Select(process => process.Id).ToList());
        }

        await Task.WhenAll(running.Select(process => process.WaitForExitAsync())).WaitAsync(GraceTime);
    }

    /// <summary>
    /// Asks first (SIGTERM, so docker compose or a build can clean up), forces after the grace time. The tree is
    /// listed before the first signal: once a parent is gone its children can no longer be traced back to it.
    /// </summary>
    private static async Task StopUnixAsync(List<int> roots)
    {
        HashSet<int> tree = await ListTreeAsync(roots);
        Signal(tree, SigTerm);

        long deadline = Environment.TickCount64 + (long)GraceTime.TotalMilliseconds;
        while (tree.Any(IsAlive) && Environment.TickCount64 < deadline)
        {
            await Task.Delay(50);
        }

        List<int> survivors = tree.Where(IsAlive).ToList();
        if (survivors.Count > 0)
        {
            // Again with children: a script may have started something new while shutting down.
            Signal(await ListTreeAsync(survivors), SigKill);
        }
    }

    private static async Task<HashSet<int>> ListTreeAsync(IEnumerable<int> roots)
    {
        HashSet<int> tree = [..roots];
        using Process ps = Process.Start(new ProcessStartInfo("ps", ["-A", "-o", "pid=,ppid="]) { RedirectStandardOutput = true })!;
        string text = await ps.StandardOutput.ReadToEndAsync();
        await ps.WaitForExitAsync();

        ILookup<int, int> children = text.Split('\n')
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(columns => columns.Length == 2)
            .ToLookup(columns => int.Parse(columns[1]), columns => int.Parse(columns[0]));

        var queue = new Queue<int>(tree);
        while (queue.TryDequeue(out int pid))
        {
            foreach (int child in children[pid].Where(tree.Add))
            {
                queue.Enqueue(child);
            }
        }

        return tree;
    }

    private static void Signal(IEnumerable<int> pids, int signal)
    {
        foreach (int pid in pids)
        {
            Kill(pid, signal);
        }
    }

    private static bool IsAlive(int pid) => Kill(pid, 0) == 0;

    [LibraryImport("libc", EntryPoint = "kill")]
    private static partial int Kill(int pid, int signal);
}
