using System.Text;
using Main.Core.Streams;

namespace Main.Features.Logs;

/// <summary>How far a file was read.</summary>
/// <param name="Mark">Tells a new file of the same name from the old one: when it was made, or its number on another host.</param>
public sealed record FilePosition(string Path, long Offset, string Mark);

/// <summary>Where the content of followed files goes. The pieces are as they were read: they may end inside a line.</summary>
public interface IFileOutput
{
    /// <summary>There is no file of this name yet.</summary>
    void Waiting(string pattern);

    /// <param name="offset">Of the first byte in the file.</param>
    void Data(string path, long offset, ReadOnlySpan<byte> data);
}

/// <summary>
/// For a pane: one stream with a headline where another file goes on, as tail does it. With marks it also says where in the file the text is, so
/// that the page can ask for what comes before: an escape sequence that no terminal shows, "ESC ] 7777 ; offset ; path BEL".
/// Twin: dcx-ops-client/src/components/terminal/lines.ts
/// </summary>
public sealed class PaneFileOutput(IOutputWriter output, bool marks = false) : IFileOutput
{
    private string? _last;

    public void Waiting(string pattern) => output.WriteLine($"\u001b[90m[no file matches {pattern} yet, waiting]\u001b[0m");

    public void Data(string path, long offset, ReadOnlySpan<byte> data)
    {
        if (_last != path)
        {
            output.WriteLine($"\u001b[90m==> {path} <==\u001b[0m");
            _last = path;
        }

        if (marks)
        {
            output.Write(Encoding.UTF8.GetBytes($"\u001b]7777;{offset};{path}\a"));
        }

        output.Write(data);
    }
}

/// <summary>For what reads the lines: each file by itself, so that two that are written at the same time do not tear each other's lines.</summary>
/// <param name="onLine">The path and the line.</param>
public sealed class LineFileOutput(Action<string, string> onLine) : IFileOutput
{
    private readonly Dictionary<string, (LineReader Reader, long Next)> _files = [];

    public void Waiting(string pattern)
    {
    }

    public void Data(string path, long offset, ReadOnlySpan<byte> data)
    {
        if (!_files.TryGetValue(path, out (LineReader Reader, long Next) file))
        {
            file = (new LineReader(line => onLine(path, line)), offset);
        }
        else if (file.Next != offset)
        {
            file.Reader.Flush(); // another file took its name
        }

        file.Reader.Write(data);
        _files[path] = (file.Reader, offset + data.Length);
    }
}
