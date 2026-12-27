using System.Text;
using Main.Core.Streams;

namespace Main.Features.Mysql;

/// <summary>One line in the job's terminal that is rewritten in place, at most once a second.</summary>
public sealed class ProgressLine(IOutputWriter output, string label, long? total = null) : IDisposable
{
    private readonly object _lock = new();
    private long _nextAt;
    private long _count;
    private bool _shown;

    public void Report(long count)
    {
        lock (_lock)
        {
            _count = Math.Max(_count, count);
            if (Environment.TickCount64 >= _nextAt)
            {
                _nextAt = Environment.TickCount64 + 1000;
                Show();
            }
        }
    }

    /// <summary>Shows the last value and ends the line.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            Show();
            if (_shown)
            {
                output.WriteLine("");
            }
        }
    }

    public static string Format(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return FormattableString.Invariant($"{value:0.#} {units[unit]}");
    }

    private void Show()
    {
        if (_count == 0)
        {
            return;
        }

        string of = total is > 0 ? $" of {Format(total.Value)} ({Math.Min(100, _count * 100 / total.Value)}%)" : "";
        output.Write(Encoding.UTF8.GetBytes($"\r\u001b[K{label} {Format(_count)}{of}"));
        _shown = true;
    }
}
