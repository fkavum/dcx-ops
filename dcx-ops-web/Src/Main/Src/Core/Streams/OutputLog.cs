namespace Main.Core.Streams;

/// <summary>
/// Output that is written once and read by any number of readers, each at its own speed: a reader first gets what is
/// already there, then follows. Readers pull by position, so a slow browser costs no memory and misses nothing.
/// </summary>
public abstract class OutputLog : IOutputWriter, IDisposable
{
    private readonly object _lock = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _length;
    private bool _completed;

    protected OutputLog(long length, bool completed)
    {
        _length = length;
        _completed = completed;
    }

    public long Length
    {
        get
        {
            lock (_lock)
            {
                return _length;
            }
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        TaskCompletionSource changed;
        lock (_lock)
        {
            if (_completed)
            {
                return; // a left-over background process of a finished job
            }

            Append(data, _length);
            _length += data.Length;
            changed = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        changed.SetResult();
    }

    /// <summary>No more output: readers that have read everything get "end".</summary>
    public void Complete()
    {
        lock (_lock)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            Close();
        }

        _changed.SetResult();
    }

    /// <param name="tailBytes">Start at most this far from the end; null = from the beginning.</param>
    public Reader OpenReader(long? tailBytes = null)
    {
        lock (_lock)
        {
            long start = tailBytes == null ? 0 : Math.Max(0, _length - tailBytes.Value);
            return new Reader(this, start);
        }
    }

    public void Dispose() => Complete();

    /// <summary>Called under the lock.</summary>
    protected abstract void Append(ReadOnlySpan<byte> data, long position);

    /// <summary>Called once, under the lock, when no more data will come.</summary>
    protected abstract void Close();

    /// <summary>
    /// Copies stored bytes from <paramref name="position"/>, which is moved forward first if those are gone already.
    /// </summary>
    protected abstract int Read(ref long position, Span<byte> buffer, long length);

    public sealed class Reader
    {
        private readonly OutputLog _log;
        private long _position;

        internal Reader(OutputLog log, long position)
        {
            _log = log;
            _position = position;
            SkippedBytes = position;
        }

        /// <summary>Bytes this reader never saw: before its start, or overwritten in a tail before it got there.</summary>
        public long SkippedBytes { get; private set; }

        /// <summary>Waits for the next output. 0 means the end.</summary>
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            while (true)
            {
                Task changed;
                lock (_log._lock)
                {
                    if (_position < _log._length)
                    {
                        long before = _position;
                        int count = _log.Read(ref _position, buffer.Span, _log._length);
                        SkippedBytes += _position - before;
                        _position += count;
                        return count;
                    }

                    if (_log._completed)
                    {
                        return 0;
                    }

                    changed = _log._changed.Task;
                }

                await changed.WaitAsync(cancellationToken);
            }
        }
    }
}

/// <summary>Persisted output, for jobs.</summary>
public sealed class FileOutputLog : OutputLog
{
    private readonly string _path;
    private readonly FileStream? _file;

    private FileOutputLog(string path, FileStream? file, long length) : base(length, completed: file == null)
    {
        _path = path;
        _file = file;
    }

    /// <summary>A new, empty log. Unbuffered: what a reader is told is there must be in the file.</summary>
    public static FileOutputLog Create(string path) => new(
        path, new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0), 0);

    /// <summary>The finished output of an earlier run.</summary>
    public static FileOutputLog OpenStored(string path) => new(path, null, File.Exists(path) ? new FileInfo(path).Length : 0);

    protected override void Append(ReadOnlySpan<byte> data, long position) => _file!.Write(data);

    protected override void Close() => _file!.Dispose();

    protected override int Read(ref long position, Span<byte> buffer, long length)
    {
        using var file = File.OpenHandle(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        int count = (int)Math.Min(buffer.Length, length - position);
        int read = RandomAccess.Read(file, buffer[..count], position);
        return read > 0 ? read : throw new EndOfStreamException($"{_path} is shorter than expected.");
    }
}

/// <summary>Only the most recent output, in memory, for tails.</summary>
public sealed class RingOutputLog(int capacity) : OutputLog(0, completed: false)
{
    private readonly byte[] _ring = new byte[capacity];

    protected override void Append(ReadOnlySpan<byte> data, long position)
    {
        if (data.Length > capacity)
        {
            position += data.Length - capacity;
            data = data[^capacity..];
        }

        int start = (int)(position % capacity);
        int first = Math.Min(data.Length, capacity - start);
        data[..first].CopyTo(_ring.AsSpan(start));
        data[first..].CopyTo(_ring);
    }

    protected override void Close()
    {
    }

    protected override int Read(ref long position, Span<byte> buffer, long length)
    {
        position = Math.Max(position, length - capacity);
        int start = (int)(position % capacity);
        int count = (int)Math.Min(Math.Min(buffer.Length, length - position), capacity - start);
        _ring.AsSpan(start, count).CopyTo(buffer);
        return count;
    }
}
