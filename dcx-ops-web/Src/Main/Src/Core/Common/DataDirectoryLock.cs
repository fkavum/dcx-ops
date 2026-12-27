namespace Main.Core.Common;

public sealed class DataDirectoryInUseException(string message) : Exception(message);

/// <summary>One process per data folder: a second one would mark the first one's running jobs as interrupted.</summary>
public sealed class DataDirectoryLock(AppPaths paths) : IDisposable
{
    private FileStream? _file;

    public void Acquire()
    {
        Directory.CreateDirectory(paths.DataDir);
        try
        {
            _file = new FileStream(Path.Combine(paths.DataDir, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException e)
        {
            throw new DataDirectoryInUseException($"Another DCX Ops is already using {paths.DataDir}. ({e.Message})");
        }
    }

    public void Dispose() => _file?.Dispose();
}
