using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Main.Features.Mysql;

/// <summary>What reading a dump from start to end found.</summary>
public sealed record SqlFileReport
{
    /// <summary>Of the file as it is on disk.</summary>
    public required string Sha256 { get; init; }

    /// <summary>Unzipped.</summary>
    public required long SqlSize { get; init; }

    /// <summary>Written by mysqldump, so it must end with the completed marker.</summary>
    public required bool IsMysqldump { get; init; }

    public required bool HasEndMarker { get; init; }
    public required IReadOnlyList<string> Tables { get; init; }
    public required IReadOnlyList<string> Views { get; init; }

    /// <summary>Databases that the file selects, creates, drops or alters by name.</summary>
    public required IReadOnlyList<string> Databases { get; init; }

    /// <summary>A statement about a database that <see cref="SqlFile.Redirect"/> cannot take out safely.</summary>
    public required string? Unsupported { get; init; }

    public string? Problem =>
        IsMysqldump && !HasEndMarker ? "The dump is cut off: the \"Dump completed\" line at the end is missing."
        : SqlSize == 0 ? "The file is empty."
        : null;
}

/// <summary>
/// Reads dumps line by line. mysqldump starts every statement on a new line and escapes line breaks in data, so looking at
/// line starts finds all of its statements. In a hand-written file a statement in the middle of a line is not seen.
/// </summary>
public static partial class SqlFile
{
    /// <summary>Longer lines (data) are passed on in pieces; every statement of interest is far shorter.</summary>
    private const int MaxLine = 64 * 1024;

    private const string Name = @"(?:`(?<name>(?:[^`]|``)+)`|(?<name>[A-Za-z0-9_$]+))";

    [GeneratedRegex(@"^\s*(?:/\*M?!\d*\s*)?(?:USE\s+(?!(?:INDEX|KEY)\b)|(?:CREATE|DROP|ALTER)\s+(?:/\*!\d*\s*)?(?:DATABASE|SCHEMA)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex DatabaseStatement();

    [GeneratedRegex(@"^\s*USE\s+" + Name + @"\s*;?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex UseLine();

    [GeneratedRegex(@"^\s*(?:/\*!\d*\s*)?(?:CREATE|DROP)\s+(?:DATABASE|SCHEMA)\s+(?:/\*!\d*\s*)?(?:IF\s+(?:NOT\s+)?EXISTS\s*)?(?:\*/\s*)?" + Name + @"[^;]*;\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex CreateOrDropLine();

    // Ends with ";;" among the events, where mysqldump changes the delimiter.
    [GeneratedRegex(@"^\s*ALTER\s+DATABASE\s+" + Name + @"\s[^;]*;{1,2}\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex AlterLine();

    [GeneratedRegex(@"^\s*CREATE\s+TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?" + Name, RegexOptions.IgnoreCase)]
    private static partial Regex CreateTable();

    [GeneratedRegex(@"^(?:/\*!\d+\s*)?(?:CREATE\s.*?)?VIEW\s+" + Name + @"\s+AS\b", RegexOptions.IgnoreCase)]
    private static partial Regex CreateView();

    private delegate void LineHandler(ReadOnlySpan<byte> piece, bool isStart, bool isEnd);

    /// <summary>Reads everything. A damaged gzip file throws <see cref="InvalidDataException"/>.</summary>
    public static SqlFileReport Inspect(string file, Action<long> progress, CancellationToken cancellationToken)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var raw = new HashingStream(File.OpenRead(file), sha, progress);
        long size = 0;
        int lineNumber = 0;
        bool isMysqldump = false;
        bool endMarker = false;
        string? unsupported = null;
        SortedSet<string> tables = new(StringComparer.Ordinal), views = new(StringComparer.Ordinal), databases = new(StringComparer.Ordinal);

        using (Stream sql = Open(raw, file))
        {
            ReadLines(sql, (piece, isStart, isEnd) =>
            {
                size += piece.Length;
                if (!isStart)
                {
                    return;
                }

                lineNumber++;
                if (lineNumber <= 5 && (StartsWith(piece, "-- MySQL dump") || StartsWith(piece, "-- MariaDB dump")))
                {
                    isMysqldump = true;
                }

                if (!piece.TrimEnd(" \t\r\n"u8).IsEmpty)
                {
                    endMarker = StartsWith(piece, "-- Dump completed");
                }

                if (!MayMatter(piece))
                {
                    return;
                }

                string line = Encoding.UTF8.GetString(piece);
                if (ParseDatabase(line, isEnd, out string? database))
                {
                    if (database == null)
                    {
                        unsupported ??= line.Trim() is { Length: > 100 } text ? text[..100] + "…" : line.Trim();
                    }
                    else
                    {
                        databases.Add(database);
                    }
                }
                else if (CreateTable().Match(line) is { Success: true } table)
                {
                    tables.Add(NameIn(table));
                }
                else if (CreateView().Match(line) is { Success: true } view)
                {
                    views.Add(NameIn(view));
                }
            }, cancellationToken);
        }

        raw.CopyTo(Stream.Null); // anything after the end of the gzip data belongs to the checksum too
        return new SqlFileReport
        {
            Sha256 = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant(),
            SqlSize = size,
            IsMysqldump = isMysqldump,
            HasEndMarker = endMarker,
            Tables = tables.ToList(),
            Views = views.ToList(),
            Databases = databases.ToList(),
            Unsupported = unsupported,
        };
    }

    /// <summary>
    /// A gzip copy that has its effect in <paramref name="database"/> only: USE, CREATE DATABASE and DROP DATABASE lines are left out,
    /// ALTER DATABASE (mysqldump writes it around routines with another collation) gets the new name.
    /// </summary>
    public static void Redirect(string file, string outputFile, string database, CancellationToken cancellationToken)
    {
        using FileStream raw = File.OpenRead(file);
        using Stream sql = Open(raw, file);
        using var output = new GZipStream(File.Create(outputFile), CompressionLevel.Fastest);
        ReadLines(sql, (piece, isStart, isEnd) =>
        {
            if (!isStart || !MayMatter(piece))
            {
                output.Write(piece);
                return;
            }

            string line = Encoding.UTF8.GetString(piece);
            if (!ParseDatabase(line, isEnd, out string? named))
            {
                output.Write(piece);
            }
            else if (named == null)
            {
                throw new InvalidOperationException($"Statement about a database that cannot be redirected: {line.Trim()}");
            }
            else if (AlterLine().Match(line) is { Success: true } alter)
            {
                Group name = alter.Groups["name"];
                bool quoted = line[name.Index - 1] == '`';
                string replacement = quoted ? database : $"`{database}`";
                output.Write(Encoding.UTF8.GetBytes(line[..name.Index] + replacement + line[(name.Index + name.Length)..]));
            }
        }, cancellationToken);
    }

    private static string NameIn(Match match) => match.Groups["name"].Value.Replace("``", "`");

    /// <summary>True for a statement about a database. The name is null when the line has a form that is not understood.</summary>
    private static bool ParseDatabase(string line, bool isWholeLine, out string? database)
    {
        database = null;
        if (!DatabaseStatement().IsMatch(line))
        {
            return false;
        }

        if (isWholeLine)
        {
            Match? match = new[] { UseLine(), CreateOrDropLine(), AlterLine() }.Select(regex => regex.Match(line)).FirstOrDefault(found => found.Success);
            database = match?.Groups["name"].Value;
        }

        return true;
    }

    private static Stream Open(Stream raw, string file) =>
        MysqlNames.IsZipped(file) ? new GZipStream(raw, CompressionMode.Decompress, leaveOpen: true) : raw;

    /// <summary>Cheap test before decoding: data lines start with INSERT.</summary>
    private static bool MayMatter(ReadOnlySpan<byte> line)
    {
        line = line.TrimStart(" \t"u8);
        return !line.IsEmpty && line[0] is (byte)'U' or (byte)'u' or (byte)'C' or (byte)'c' or (byte)'D' or (byte)'d' or (byte)'A' or (byte)'a' or (byte)'/';
    }

    private static bool StartsWith(ReadOnlySpan<byte> line, string text) =>
        line.Length >= text.Length && Encoding.ASCII.GetString(line[..text.Length]) == text;

    private static void ReadLines(Stream source, LineHandler handle, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[1024 * 1024];
        int length = 0;
        bool inLine = false; // the start of the current line has been handed over already
        bool atEnd = false;
        while (!atEnd)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = source.Read(buffer, length, buffer.Length - length);
            atEnd = count == 0;
            length += count;

            int start = 0;
            while (start < length)
            {
                int newLine = buffer.AsSpan(start, length - start).IndexOf((byte)'\n');
                int end = newLine < 0 ? length : start + newLine + 1;
                bool complete = newLine >= 0 || atEnd;
                if (!complete && !inLine && end - start < MaxLine)
                {
                    break; // wait for the rest
                }

                handle(buffer.AsSpan(start, end - start), !inLine, complete);
                inLine = !complete;
                start = end;
            }

            buffer.AsSpan(start, length - start).CopyTo(buffer);
            length -= start;
        }
    }

    private sealed class HashingStream(Stream inner, IncrementalHash hash, Action<long> progress) : Stream
    {
        private long _count;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _count; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int count = inner.Read(buffer);
            hash.AppendData(buffer[..count]);
            progress(_count += count);
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
