using System.Text;
using System.Text.RegularExpressions;

namespace Main.Features.Ssh.Alias;

/// <summary>
/// The marked lines of DCX Ops inside a file that belongs to the user. Everything outside them stays as it is, byte for byte:
/// adding and then removing the block gives the original text back.
/// </summary>
public static partial class ManagedBlock
{
    public const string Begin = ">>> DCX Ops ssh alias >>>";
    public const string End = "<<< DCX Ops ssh alias <<<";

    [GeneratedRegex(@"^(?:#|@rem) >>> DCX Ops ssh alias >>>", RegexOptions.Multiline)]
    private static partial Regex BeginLine();

    [GeneratedRegex(@"^(?:#|@rem) <<< DCX Ops ssh alias <<<", RegexOptions.Multiline)]
    private static partial Regex EndLine();

    /// <summary>The block without the line break after it; null when there is none.</summary>
    /// <exception cref="FormatException">The marker lines do not form one block.</exception>
    public static string? Find(string text) => Locate(text) is { } range ? text[range] : null;

    public static string Put(string text, string block, string newLine)
    {
        if (Locate(text) is { } range)
        {
            string rest = text[range.End..];
            // Something was appended to the file without a line break first; it must not stay part of the marker line.
            bool glued = rest.Length > 0 && rest[0] is not ('\r' or '\n');
            return text[..range.Start] + block + (glued ? newLine : "") + rest;
        }

        // The file ends with a line break afterwards exactly when it did before. Remove relies on that.
        return text.Length == 0 || text.EndsWith('\n') ? text + block + newLine : text + newLine + block;
    }

    public static string Remove(string text)
    {
        if (Locate(text) is not { } range)
        {
            return text;
        }

        string before = text[..range.Start];
        string after = text[range.End..];
        if (after.Length == 0)
        {
            return before.EndsWith("\r\n") ? before[..^2] : before.EndsWith('\n') ? before[..^1] : before;
        }

        return before + (after.StartsWith("\r\n") ? after[2..] : after.StartsWith('\n') ? after[1..] : after);
    }

    /// <summary>The kind of line break the file uses.</summary>
    public static string NewLineOf(string text, string whenNone)
    {
        int index = text.IndexOf('\n');
        return index < 0 ? whenNone : index > 0 && text[index - 1] == '\r' ? "\r\n" : "\n";
    }

    private static Range? Locate(string text)
    {
        MatchCollection begins = BeginLine().Matches(text);
        MatchCollection ends = EndLine().Matches(text);
        return (begins.Count, ends.Count) switch
        {
            (0, 0) => null,
            (1, 1) when begins[0].Index < ends[0].Index => begins[0].Index..(ends[0].Index + ends[0].Length),
            _ => throw new FormatException($"the lines \"{Begin}\" and \"{End}\" are not there exactly once, in this order"),
        };
    }
}

/// <summary>A file as text that turns back into the same bytes, whatever its encoding.</summary>
/// <param name="Path">After following links.</param>
/// <param name="Text">Not for display: outside UTF-16, one character per byte.</param>
public sealed record ShellFile(string Path, bool Exists, string Text, byte[] Bytes, Encoding Encoding)
{
    public static ShellFile Read(string path)
    {
        var link = new FileInfo(path);
        string target = link.LinkTarget == null ? path : link.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
        if (!File.Exists(target))
        {
            return new ShellFile(target, false, "", [], Encoding.Latin1);
        }

        byte[] bytes = File.ReadAllBytes(target);
        // Windows PowerShell 5 writes UTF-16 with ">", so its profile may be that.
        Encoding encoding = bytes switch
        {
            [0xFF, 0xFE, ..] => Encoding.Unicode,
            [0xFE, 0xFF, ..] => Encoding.BigEndianUnicode,
            _ => Encoding.Latin1,
        };
        string text = encoding.GetString(bytes);
        return encoding.GetBytes(text).AsSpan().SequenceEqual(bytes) ? new ShellFile(target, true, text, bytes, encoding) : throw new FormatException("it is not a text file");
    }

    public string Encode(string text) => Encoding == Encoding.Latin1 ? Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(text)) : text;

    public string Decode(string text) => Encoding == Encoding.Latin1 ? Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(text)) : text;

    /// <summary>Writes into the same file, which keeps its rights, owner and links, and only from the first changed byte on.</summary>
    public void Write(string text)
    {
        byte[] content = Encoding.GetBytes(text);
        using FileStream stream = Open();
        byte[] current = new byte[stream.Length];
        stream.ReadExactly(current);
        if (!current.AsSpan().SequenceEqual(Bytes))
        {
            throw new IOException("it was changed at the same moment by another program");
        }

        int same = content.AsSpan().CommonPrefixLength(Bytes);
        stream.Position = same;
        stream.Write(content.AsSpan(same));
        stream.SetLength(content.Length);
    }

    public FileStream Open() => new(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
}
