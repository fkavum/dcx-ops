using System.Text;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Ssh;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Logs;

/// <summary>Where in a log something is: before this line.</summary>
/// <param name="Stamp">Of a container: the time of the line, as docker writes it.</param>
/// <param name="File">Of a file: which one; with <paramref name="Offset"/>, its first byte that is not wanted.</param>
/// <param name="Have">Of a container: how many lines there are from that line on, about. docker can only count from the end.</param>
public sealed record LogCursor(string? Stamp = null, string? File = null, long Offset = 0, int Have = 0);

/// <param name="Lines">The oldest first. Of a container each has its time in front.</param>
/// <param name="File">Of a file: which one they are from.</param>
/// <param name="Offset">Where the first of them begins in it.</param>
/// <param name="AtStart">There is nothing before them.</param>
public sealed record LogPart(IReadOnlyList<string> Lines, string? File, long Offset, bool AtStart);

/// <summary>Reads what is in a log already: the last lines, or those before a line that is known. Follows nothing.</summary>
public sealed class LogHistory(IConfigStore configStore, IToolResolver tools, ISshCommandBuilder ssh, IProcessRunner runner, HostLinks links)
{
    public const int MaxLines = 20_000;

    /// <summary>Of a file at once.</summary>
    private const int MaxBytes = 8 * 1024 * 1024;

    /// <summary>Lines that may have come since the page counted.</summary>
    private const int Spare = 50;

    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(30);

    /// <param name="before">Null: the last lines of all.</param>
    /// <exception cref="ApiException">It cannot be read.</exception>
    public async Task<LogPart> ReadAsync(LogPlace place, LogCursor? before, int lines, CancellationToken cancellationToken)
    {
        lines = Math.Clamp(lines, 1, MaxLines);
        string target = place.Target;
        string? host = configStore.Config.HostOf(place.Environment);
        ConfigPaths paths = ConfigPaths.For(configStore.Config, place.Project, host);
        try
        {
            return place.Source.Type == ELogSourceType.Docker ? await ReadContainerAsync(host, target, before, lines, cancellationToken)
                : host == null ? await ReadFileAsync(place.Source, target, paths, before, lines, cancellationToken)
                : await ReadRemoteFileAsync(host, place.Source, paths.Resolve(target), before, lines, cancellationToken);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw ApiException.BadRequest(e.Message);
        }
    }

    // ---- containers

    private async Task<LogPart> ReadContainerAsync(string? host, string container, LogCursor? before, int lines, CancellationToken cancellationToken)
    {
        int tail = before == null ? lines : Math.Max(0, before.Have) + lines + Spare;
        // The oldest of the tail are wanted, so the rest need not travel.
        int wanted = before == null ? lines : lines + Spare;
        List<string> found = [];
        int count = 0;
        string? message = null;
        var reader = new LineReaderPair(line =>
        {
            if (LogText.StampOf(line) is not { } stamp)
            {
                message = line;
                return;
            }

            count++;
            if (before?.Stamp == null || string.CompareOrdinal(stamp, before.Stamp) < 0)
            {
                found.Add(line);
            }
        });
        var errors = new LastLines();
        int code;
        if (host == null)
        {
            tools.Require("docker");
            code = await RunAsync(new ProcessSpec("docker", "logs", "-t", "--tail", tail.ToString(), container), reader.NewWriter(), reader.NewWriter(), cancellationToken);
        }
        else
        {
            string command = $"docker logs -t --tail {tail} {Shell.Quote(container)} 2>&1 | head -n {wanted}";
            code = await RunRemoteAsync(host, command, reader.NewWriter(), errors, cancellationToken);
        }

        if (count == 0 && (code != 0 || message != null))
        {
            throw Failed(host, errors.Text, message, code);
        }

        // Its two outputs come one after the other here; the times put them in order. A stable sort: several lines may have one time.
        List<string> sorted = found.OrderBy(line => line[..LogText.StampLength], StringComparer.Ordinal).ToList();
        // Fewer than asked for: that was all of it.
        return new LogPart(sorted.TakeLast(lines).ToList(), null, 0, AtStart: count < Math.Min(tail, wanted) && sorted.Count <= lines);
    }

    /// <summary>Lines of both outputs of a program, one at a time.</summary>
    private sealed class LineReaderPair(Action<string> onLine)
    {
        private readonly object _lock = new();

        public IOutputWriter NewWriter() => new LineReader(line =>
        {
            lock (_lock)
            {
                onLine(line);
            }
        });
    }

    // ---- files

    /// <summary>The files that a log can go back to: with a date in the name those of other days, with "newest" the older ones. Null: only the one.</summary>
    private static string? OlderFiles(LogSourceConfig source, string path)
    {
        string any = LogPath.DateToken().Replace(path, "*");
        return any != path || source.NewestOnly ? any : null;
    }

    private static async Task<LogPart> ReadFileAsync(LogSourceConfig source, string target, ConfigPaths paths, LogCursor? before, int lines, CancellationToken cancellationToken)
    {
        string? all = OlderFiles(source, paths.Resolve(target));
        (string? file, long end) = (before?.File, before?.Offset ?? 0);
        if (file == null || end == 0)
        {
            List<string> files = FileFollower.Find(file == null ? LogCommands.LocalPattern(target, paths, DateTime.Now) : all ?? file);
            int at = file == null ? files.Count : files.IndexOf(file);
            if (at <= 0 || (file != null && all == null))
            {
                return new LogPart([], file, 0, AtStart: true);
            }

            file = files[at - 1];
            end = new FileInfo(file).Length;
        }

        await using FileStream stream = FileFollower.Open(file);
        end = Math.Min(end, stream.Length);
        byte[] data = new byte[Math.Min(end, MaxBytes)];
        stream.Position = end - data.Length;
        await stream.ReadExactlyAsync(data, cancellationToken);
        return Cut(file, end, data, lines, all != null);
    }

    private async Task<LogPart> ReadRemoteFileAsync(string host, LogSourceConfig source, string path, LogCursor? before, int lines, CancellationToken cancellationToken)
    {
        string? all = before?.File == null ? path : OlderFiles(source, path);
        var output = new MemoryStream();
        var errors = new LastLines();
        int code = await RunRemoteAsync(host, LogCommands.RemoteOlder(before?.File, before?.Offset ?? 0, all, lines, MaxBytes), new StreamOutput(output), errors, cancellationToken);
        byte[] data = output.ToArray();
        int head = Array.IndexOf(data, (byte)'\n');
        string[] parts = head < 0 ? [] : Encoding.UTF8.GetString(data, 0, head).Split(' ', 3);
        if (parts is not ["\u001eo", _, _])
        {
            return code == 0 ? new LogPart([], before?.File, 0, AtStart: true) : throw Failed(host, errors.Text, null, code);
        }

        return Cut(parts[2], long.Parse(parts[1]), data[(head + 1)..], lines, OlderFiles(source, path) != null);
    }

    /// <param name="data">What is in the file right before <paramref name="end"/>.</param>
    private static LogPart Cut(string file, long end, byte[] data, int lines, bool hasOlderFiles)
    {
        // From the back: the last line break only ends the last line.
        int start = data.Length, count = 0;
        for (int i = data.Length - 2; i >= -1 && count < lines; i--)
        {
            if (i < 0 ? end == data.Length : data[i] == '\n')
            {
                start = i + 1;
                count++;
            }
        }

        if (count == 0 && data.Length > 0)
        {
            start = 0; // one endless line
        }

        long offset = end - data.Length + start;
        List<string> result = [];
        new LineReader(result.Add).Write(data.AsSpan(start));
        if (data.Length > start && data[^1] != '\n')
        {
            var last = new LineReader(result.Add);
            last.Write(data.AsSpan(Array.LastIndexOf(data, (byte)'\n') is var cut && cut >= start ? cut + 1 : start));
            last.Flush();
        }

        return new LogPart(result, file, offset, AtStart: offset == 0 && !hasOlderFiles);
    }

    // ---- both

    private async Task<int> RunRemoteAsync(string host, string command, IOutputWriter output, IOutputWriter errors, CancellationToken cancellationToken)
    {
        ProcessSpec spec = SshFailure.Quick(ssh.BuildCommand(host, command));
        using IDisposable? hold = links.Find(host)?.TryHold();
        return await RunAsync(hold == null ? spec : links.For(host).Through(spec), output, errors, cancellationToken);
    }

    private async Task<int> RunAsync(ProcessSpec command, IOutputWriter output, IOutputWriter errors, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeLimit);
        try
        {
            return await runner.RunAsync(command, output, errors, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw ApiException.BadRequest("No answer in time.");
        }
    }

    private ApiException Failed(string? host, string errors, string? message, int code) => ApiException.BadRequest(
        host != null && SshFailure.IsIn(errors) ? SshFailure.Explain(errors, false, links.HostOf(host)).Message : message ?? SshFailure.LastLine(errors) ?? $"It ended with code {code}.");

    private sealed class StreamOutput(MemoryStream stream) : IOutputWriter
    {
        public void Write(ReadOnlySpan<byte> data) => stream.Write(data);
    }
}
