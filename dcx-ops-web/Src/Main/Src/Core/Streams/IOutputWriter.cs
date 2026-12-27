using System.Text;

namespace Main.Core.Streams;

/// <summary>Where a running program's output goes. Thread-safe; bytes are kept as they are, colours included.</summary>
public interface IOutputWriter
{
    void Write(ReadOnlySpan<byte> data);
}

public static class OutputWriterExtensions
{
    public static void WriteLine(this IOutputWriter output, string line) => output.Write(Encoding.UTF8.GetBytes(line + "\n"));
}

public sealed class MemoryOutputWriter : IOutputWriter
{
    private readonly MemoryStream _data = new();

    public void Write(ReadOnlySpan<byte> data)
    {
        lock (_data)
        {
            _data.Write(data);
        }
    }

    public override string ToString()
    {
        lock (_data)
        {
            return Encoding.UTF8.GetString(_data.GetBuffer(), 0, (int)_data.Length);
        }
    }
}
