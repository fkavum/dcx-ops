using System.Globalization;
using Main.Core.Streams;

namespace Main.Features.Logs;

/// <summary>
/// "tail -F" for files on this PC, the same on every system. It also does what tail does not: wait for a file that does
/// not exist yet, pick up new files that match, and go on with the new day's file after midnight.
/// </summary>
/// <param name="newestOnly">Only the most recently written of the files that match, instead of all of them.</param>
/// <param name="resume">Where to go on, from <see cref="GetPositions"/>; other files are new from their first line. Without it the files that are there begin with their last lines.</param>
public sealed class FileFollower(Func<string> pattern, int lines, bool newestOnly = false, IReadOnlyList<FilePosition>? resume = null)
{
    /// <summary>What was written before a follower goes on is read up to this size; of more only the end.</summary>
    public const long MaxBehind = 5 * 1024 * 1024;

    private const int BlockSize = 64 * 1024;

    private readonly Dictionary<string, Position> _files = [];

    /// <summary>With newestOnly: how far a file was read before another one was newer.</summary>
    private readonly Dictionary<string, Position> _left = (resume ?? []).ToDictionary(file => file.Path, file => new Position(file.Offset, DateTime.Parse(file.Mark, null, DateTimeStyles.RoundtripKind)));

    private readonly object _lock = new();
    private string? _waitingFor;

    internal TimeSpan Interval { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>It has seen which files there are, so <see cref="GetPositions"/> is right.</summary>
    public bool HasLooked { get; private set; }

    /// <summary>How far each file was read.</summary>
    public IReadOnlyList<FilePosition> GetPositions()
    {
        lock (_lock)
        {
            return _left.Where(file => File.Exists(file.Key)).Concat(_files).Select(file => new FilePosition(file.Key, file.Value.Offset, file.Value.CreatedAt.ToString("O"))).ToList();
        }
    }

    public Task<int> RunAsync(IOutputWriter output, CancellationToken cancellationToken) => RunAsync(new PaneFileOutput(output), cancellationToken);

    public async Task<int> RunAsync(IFileOutput output, CancellationToken cancellationToken)
    {
        bool first = true;
        while (true)
        {
            // Read before looking for files: the last lines of a file that no longer matches are not lost.
            foreach (string path in _files.Keys.ToList())
            {
                await ReadNewAsync(path, output, cancellationToken);
            }

            await UpdateFilesAsync(first, output, cancellationToken);
            first = false;
            HasLooked = true;
            await Task.Delay(Interval, cancellationToken);
        }
    }

    private async Task UpdateFilesAsync(bool first, IFileOutput output, CancellationToken cancellationToken)
    {
        string current = pattern();
        List<string> found = Find(current);
        if (newestOnly && found.Count > 1)
        {
            found = [found[^1]];
        }

        if (found.Count == 0)
        {
            if (_waitingFor != current)
            {
                output.Waiting(current);
                _waitingFor = current;
            }

            return;
        }

        foreach (string gone in _files.Keys.Except(found).ToList())
        {
            lock (_lock)
            {
                _files.Remove(gone, out Position? position);
                _left[gone] = position!;
            }
        }

        foreach (string path in found.Where(path => !_files.ContainsKey(path)))
        {
            // Files that were there at the start show their last lines; one that appears later is new from its first line.
            long start = first && resume == null ? FindLastLines(path, lines) : 0;
            lock (_lock)
            {
                Position position = _left.Remove(path, out Position? before) ? before : new Position(start, File.GetCreationTimeUtc(path));
                _files[path] = first && resume != null ? position with { Offset = Math.Max(position.Offset, new FileInfo(path).Length - MaxBehind) } : position;
            }

            await ReadNewAsync(path, output, cancellationToken);
        }
    }

    private async Task ReadNewAsync(string path, IFileOutput output, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return; // being rotated, or deleted: UpdateFiles drops it
        }

        Position position = _files[path];
        if (info.Length < position.Offset || info.CreationTimeUtc != position.CreatedAt)
        {
            position = new Position(0, info.CreationTimeUtc); // truncated or replaced
            Set(position);
        }

        if (info.Length == position.Offset)
        {
            return;
        }

        await using FileStream file = Open(path);
        file.Position = position.Offset;
        byte[] buffer = new byte[BlockSize];
        int count;
        while ((count = await file.ReadAsync(buffer, cancellationToken)) > 0)
        {
            output.Data(path, position.Offset, buffer.AsSpan(0, count));
            Set(position = position with { Offset = position.Offset + count });
        }

        void Set(Position next)
        {
            lock (_lock)
            {
                _files[path] = next;
            }
        }
    }

    /// <summary>The writer keeps the file open, and on Windows may want to rename or delete it.</summary>
    internal static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>Where the last <paramref name="lines"/> lines begin.</summary>
    internal static long FindLastLines(string path, int lines)
    {
        using FileStream file = Open(path);
        long length = file.Length;
        if (lines <= 0)
        {
            return length;
        }

        byte[] buffer = new byte[BlockSize];
        int breaks = 0;
        for (long end = length; end > 0;)
        {
            long start = Math.Max(0, end - BlockSize);
            int count = (int)(end - start);
            file.Position = start;
            file.ReadExactly(buffer, 0, count);
            for (int i = count - 1; i >= 0; i--)
            {
                // The line break at the very end closes the last line, it does not start another one.
                if (buffer[i] == '\n' && start + i != length - 1 && ++breaks == lines)
                {
                    return start + i + 1;
                }
            }

            end = start;
        }

        return 0;
    }

    /// <summary>The end of a file as text, for a look into it.</summary>
    internal static IReadOnlyList<string> LastLines(string path, int lines)
    {
        using FileStream file = Open(path);
        file.Position = Math.Max(FindLastLines(path, lines), file.Length - BlockSize);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd().Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).ToList();
    }

    /// <summary>Files that match, the most recently written last. * and ? may be in any part of the path.</summary>
    internal static List<string> Find(string pattern)
    {
        string root = Path.GetPathRoot(pattern)!;
        string[] parts = pattern[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<string> found = [root];
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            bool last = i == parts.Length - 1;
            found = part.Contains('*') || part.Contains('?')
                ? found.Where(Directory.Exists).SelectMany(dir => last ? Directory.GetFiles(dir, part) : Directory.GetDirectories(dir, part))
                : found.Select(dir => Path.Combine(dir, part));
        }

        return found.Where(File.Exists).OrderBy(File.GetLastWriteTimeUtc).ToList();
    }

    private sealed record Position(long Offset, DateTime CreatedAt);
}
