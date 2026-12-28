using System.Text;
using Main.Core.Streams;

namespace Main.Features.Logs;

/// <summary>
/// Reads what the commands of <see cref="LogCommands"/> send from another host. They speak to the app in lines that begin with the sign 30 ("record
/// separator"): h (still there), w (no file yet), s time (the clock there), p offset 0 inode path (a file begins there), f offset length inode path
/// (that many bytes of it follow).
/// </summary>
/// <param name="onBroken">The pieces do not fit any more, e.g. because a file was cut off while it was read. Begin again from <see cref="GetPositions"/>.</param>
public sealed class RemoteFileReader(IFileOutput output, string pattern, Action onBroken) : IOutputWriter
{
    private const int MaxHeader = 8 * 1024;

    private readonly List<byte> _header = [];
    private readonly Dictionary<string, FilePosition> _positions = [];
    private readonly object _lock = new();
    private string _path = "";
    private string _inode = "";
    private long _offset;
    private long _left;
    private bool _broken;

    /// <summary>What came although nothing was announced, e.g. a message of the shell there.</summary>
    public string? Stray { get; private set; }

    /// <summary>The first word from there: the command runs.</summary>
    public bool HasAnswered { get; private set; }

    public IReadOnlyList<FilePosition> GetPositions()
    {
        lock (_lock)
        {
            return _positions.Values.ToList();
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        while (!data.IsEmpty && !_broken)
        {
            if (_left > 0)
            {
                ReadOnlySpan<byte> piece = data[..(int)Math.Min(_left, data.Length)];
                output.Data(_path, _offset, piece);
                _left -= piece.Length;
                SetPosition(_offset + piece.Length);
                data = data[piece.Length..];
                continue;
            }

            int end = data.IndexOf((byte)'\n');
            _header.AddRange(end < 0 ? data : data[..end]);
            if (_header.Count > MaxHeader)
            {
                Break();
                return;
            }

            if (end < 0)
            {
                return;
            }

            string line = Encoding.UTF8.GetString(_header.ToArray());
            _header.Clear();
            data = data[(end + 1)..];
            Read(line);
        }
    }

    private void Read(string line)
    {
        if (!line.StartsWith('\u001e'))
        {
            if (_positions.Count > 0)
            {
                Break();
                return;
            }

            Stray = line.Trim().Length > 0 ? line.Trim() : Stray;
            return;
        }

        HasAnswered = true;
        string[] parts = line[1..].Split(' ', 5);
        if (parts[0] == "w")
        {
            output.Waiting(pattern);
        }
        else if (parts is ["f" or "p", _, _, _, _] && long.TryParse(parts[1], out long offset) && long.TryParse(parts[2], out long length))
        {
            (_left, _inode, _path) = (length, parts[3], parts[4]);
            SetPosition(offset);
        }
    }

    private void SetPosition(long offset)
    {
        _offset = offset;
        lock (_lock)
        {
            _positions[_path] = new FilePosition(_path, offset, _inode);
        }
    }

    private void Break()
    {
        _broken = true;
        onBroken();
    }
}

/// <summary>The output of a container on another host, without what the command says to the app in between.</summary>
/// <param name="onClock">The time there when it began.</param>
public sealed class RemoteLineFilter(IOutputWriter output, Action<string>? onClock = null) : IOutputWriter
{
    // The sign may come in the middle of a long line, so it is searched for everywhere, and an unfinished one is held back.
    private readonly List<byte> _held = [];

    public void Write(ReadOnlySpan<byte> data)
    {
        if (_held.Count > 0)
        {
            _held.AddRange(data);
            data = _held.ToArray();
            _held.Clear();
        }

        int sign;
        while ((sign = data.IndexOf((byte)0x1e)) >= 0)
        {
            output.Write(data[..sign]);
            data = data[sign..];
            if (data.Length > 1 && data[1] is not ((byte)'h' or (byte)'s'))
            {
                output.Write(data[..1]); // the container's own
                data = data[1..];
                continue;
            }

            int end = data.IndexOf((byte)'\n');
            if (end < 0 && data.Length < 64)
            {
                _held.AddRange(data);
                return;
            }

            if (end < 0 || end >= 64)
            {
                output.Write(data[..1]);
                data = data[1..];
                continue;
            }

            if (data[1] == 's')
            {
                onClock?.Invoke(Encoding.ASCII.GetString(data[3..end]));
            }

            data = data[(end + 1)..];
        }

        output.Write(data);
    }
}
