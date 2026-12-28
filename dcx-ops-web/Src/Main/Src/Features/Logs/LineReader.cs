using System.Text;
using Main.Core.Streams;

namespace Main.Features.Logs;

/// <summary>Cuts output into lines. Of a line that is longer than the limit only the beginning is kept, so that no log can fill the memory.</summary>
public sealed class LineReader(Action<string> onLine, int maxBytes = LineReader.DefaultMax) : IOutputWriter
{
    public const int DefaultMax = 16 * 1024;

    private readonly object _lock = new();
    private byte[] _line = new byte[256];
    private int _length;

    public void Write(ReadOnlySpan<byte> data)
    {
        lock (_lock)
        {
            while (!data.IsEmpty)
            {
                int end = data.IndexOf((byte)'\n');
                Append(end < 0 ? data : data[..end]);
                if (end < 0)
                {
                    return;
                }

                Emit();
                data = data[(end + 1)..];
            }
        }
    }

    /// <summary>What came after the last line break, when nothing more will come.</summary>
    public void Flush()
    {
        lock (_lock)
        {
            if (_length > 0)
            {
                Emit();
            }
        }
    }

    private void Append(ReadOnlySpan<byte> data)
    {
        data = data[..Math.Min(data.Length, maxBytes - _length)];
        if (_length + data.Length > _line.Length)
        {
            Array.Resize(ref _line, Math.Min(maxBytes, Math.Max(_line.Length * 2, _length + data.Length)));
        }

        data.CopyTo(_line.AsSpan(_length));
        _length += data.Length;
    }

    private void Emit()
    {
        int length = _length > 0 && _line[_length - 1] == '\r' ? _length - 1 : _length;
        string line = Encoding.UTF8.GetString(_line, 0, length);
        _length = 0;
        onLine(line);
    }
}

/// <summary>
/// Puts the two outputs of a program into one, whole lines only: a piece of one in the middle of a line of the other would tear both. Give each
/// output its own <see cref="NewWriter"/>.
/// </summary>
public sealed class LineMerger(IOutputWriter output)
{
    /// <summary>A line that is longer is passed on in pieces.</summary>
    private const int MaxHeld = 64 * 1024;

    public IOutputWriter NewWriter() => new Part(output);

    private sealed class Part(IOutputWriter output) : IOutputWriter
    {
        private readonly List<byte> _held = [];

        public void Write(ReadOnlySpan<byte> data)
        {
            int end = data.LastIndexOf((byte)'\n') + 1;
            if (end > 0 || _held.Count + data.Length > MaxHeld)
            {
                end = end > 0 ? end : data.Length;
                if (_held.Count == 0)
                {
                    output.Write(data[..end]);
                }
                else
                {
                    _held.AddRange(data[..end]);
                    output.Write(_held.ToArray());
                    _held.Clear();
                }

                data = data[end..];
            }

            _held.AddRange(data);
        }
    }
}

public static class LogText
{
    /// <summary>The line as one reads it: without colours and other escape sequences, and without signs that cannot be shown.</summary>
    public static string Clean(string line)
    {
        int first = 0;
        while (first < line.Length && !IsSpecial(line[first]))
        {
            first++;
        }

        if (first == line.Length)
        {
            return line;
        }

        var result = new StringBuilder(line, 0, first, line.Length);
        for (int i = first; i < line.Length; i++)
        {
            char sign = line[i];
            if (sign == '\u001b')
            {
                i = SkipEscape(line, i);
            }
            else if (sign == '\r')
            {
                result.Append(' '); // a progress line that is written over
            }
            else if (!IsSpecial(sign))
            {
                result.Append(sign);
            }
        }

        return result.ToString();
    }

    private static bool IsSpecial(char sign) => sign is < ' ' and not '\t' or '\u007f' or >= '\u0080' and < '\u00a0' or '\ufffd';

    /// <returns>The index of the last character of the sequence.</returns>
    private static int SkipEscape(string line, int start)
    {
        int i = start + 1;
        if (i >= line.Length)
        {
            return start;
        }

        switch (line[i])
        {
            case '[': // colours, cursor: parameters, then one letter
                for (i++; i < line.Length && line[i] is >= ' ' and <= '?'; i++)
                {
                }

                return Math.Min(i, line.Length - 1);
            case ']' or 'P' or '_' or '^' or 'X': // a text up to BEL or ESC \
                for (i++; i < line.Length; i++)
                {
                    if (line[i] == '\a')
                    {
                        return i;
                    }

                    if (line[i] == '\u001b')
                    {
                        return i + 1 < line.Length && line[i + 1] == '\\' ? i + 1 : i - 1;
                    }
                }

                return line.Length - 1;
            case '(' or ')' or '#' or '%':
                return Math.Min(i + 1, line.Length - 1);
            default:
                return i;
        }
    }

    /// <summary>What "docker logs --timestamps" puts in front: 2026-01-02T03:04:05.123456789Z, always as long, so texts sort like times.</summary>
    public const int StampLength = 30;

    /// <returns>Null without a time: then docker itself says something, not the container.</returns>
    public static string? StampOf(string line) =>
        line.Length > StampLength && line[4] == '-' && line[10] == 'T' && line[19] == '.' && line[StampLength - 1] == 'Z' && line[StampLength] == ' ' ? line[..StampLength] : null;

    public static DateTime TimeOf(string stamp) => DateTime.Parse(stamp.AsSpan(0, 23), null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal);

    /// <summary>For a message or a list: at most so long, with <paramref name="around"/> in it.</summary>
    public static string Cut(string line, int max, int around = 0)
    {
        if (line.Length <= max)
        {
            return line;
        }

        int start = around < max * 3 / 4 ? 0 : Math.Min(around - max / 4, line.Length - max);
        return $"{(start > 0 ? "…" : "")}{line.Substring(start, max)}{(start + max < line.Length ? "…" : "")}";
    }
}
