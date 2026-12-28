using Main.Core.Common;

namespace Main.Features.Notifications;

/// <summary>What was sent, newest first. Kept in the data folder; the oldest go when there are too many.</summary>
public sealed class NotificationLog(AppPaths paths, ILogger<NotificationLog> logger)
{
    public const int MaxEntries = 500;

    /// <summary>Characters of all texts together.</summary>
    private const int MaxSize = 1_000_000;

    /// <summary>Several changes that come together are written once.</summary>
    private static readonly TimeSpan WriteAfter = TimeSpan.FromMilliseconds(300);

    private readonly string _file = Path.Combine(paths.DataDir, "notifications", "sent.json");
    private readonly object _lock = new();
    private readonly object _writeLock = new();
    private List<NotificationEntry>? _entries;
    private bool _willWrite;
    private bool _closed;

    private List<NotificationEntry> Entries => _entries ??= DataFile.Read<List<NotificationEntry>>(_file) ?? [];

    public IReadOnlyList<NotificationEntry> List(int limit = MaxEntries)
    {
        lock (_lock)
        {
            return Entries.Take(limit).ToList();
        }
    }

    public NotificationEntry? Find(string id)
    {
        lock (_lock)
        {
            return Entries.Find(entry => entry.Id == id);
        }
    }

    /// <summary>Adds what <paramref name="make"/> returns, or replaces the entry of the same id. It sees all entries, and nobody else changes them meanwhile.</summary>
    public NotificationEntry Put(Func<IReadOnlyList<NotificationEntry>, NotificationEntry> make)
    {
        lock (_lock)
        {
            NotificationEntry entry = make(Entries);
            int index = Entries.FindIndex(known => known.Id == entry.Id);
            if (index >= 0)
            {
                Entries[index] = entry;
            }
            else
            {
                Entries.Insert(0, entry);
                Shorten();
            }

            WriteSoon();
            return entry;
        }
    }

    /// <summary>Nothing happens when the entry is not there any more.</summary>
    public void Change(string id, Func<NotificationEntry, NotificationEntry> change)
    {
        lock (_lock)
        {
            int index = Entries.FindIndex(entry => entry.Id == id);
            if (index >= 0)
            {
                Entries[index] = change(Entries[index]);
                WriteSoon();
            }
        }
    }

    /// <summary>The app stops: what is written now is the last.</summary>
    public void Close()
    {
        Write();
        _closed = true;
    }

    private void Write()
    {
        lock (_writeLock)
        {
            if (_closed)
            {
                return;
            }

            List<NotificationEntry> entries;
            lock (_lock)
            {
                _willWrite = false;
                entries = [..Entries];
            }

            try
            {
                DataFile.Write(_file, entries);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("The list of sent notifications cannot be written: {Message}", e.Message);
            }
        }
    }

    private void Shorten()
    {
        int size = 0, keep = 0;
        while (keep < Entries.Count && keep < MaxEntries && (size += SizeOf(Entries[keep])) <= MaxSize)
        {
            keep++;
        }

        Entries.RemoveRange(keep, Entries.Count - keep);

        static int SizeOf(NotificationEntry entry) => 300 + entry.Title.Length + entry.Lines.Sum(line => line.Length);
    }

    private void WriteSoon()
    {
        if (!_willWrite)
        {
            _willWrite = true;
            _ = Task.Delay(WriteAfter).ContinueWith(_ => Write(), TaskScheduler.Default);
        }
    }
}
