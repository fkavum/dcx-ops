using System.Collections.Concurrent;
using System.Security.Cryptography;
using Main.Core.Common;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.S3;

namespace Main.Features.Mysql;

/// <summary>
/// Dumps in the S3 bucket. An object has the same name as the file below the dumps folder. The bucket is used for other things too: only
/// what is in <see cref="MysqlNames.Folder"/> is listed, read, written or deleted here.
/// </summary>
public sealed class DumpBucket(S3Storage storage, DumpStore store, IJobService jobs, MysqlInspector inspector)
{
    /// <summary>They name every table, so they can be some KB.</summary>
    private const int MaxDetails = 4 * 1024 * 1024;

    /// <summary>By name, size and time of the dump.</summary>
    private readonly ConcurrentDictionary<S3File, DumpDetails?> _details = new();

    public S3Status Status => storage.Status;

    public async Task<IReadOnlyList<BucketDump>> ListAsync(CancellationToken cancellationToken) =>
        (await storage.ListAsync(MysqlNames.Folder, cancellationToken))
        .Where(item => MysqlNames.IsDump(item.Name) && MysqlNames.OriginOf(item.Name) != null)
        .Select(item => new BucketDump(item.Name, MysqlNames.DatabaseOf(item.Name), item.Size, item.ModifiedAt) { Origin = inspector.OriginOf(item.Name, null) })
        .OrderByDescending(dump => dump.UploadedAt)
        .ToList();

    /// <summary>With the details, which are read once for each object: they do not change without it. For dumps of others they are null.</summary>
    /// <param name="folder">"mysql/", or a folder in it, with "/" at the end.</param>
    public async Task<IReadOnlyList<(S3File File, DumpDetails? Details)>> ListWithDetailsAsync(string folder, CancellationToken cancellationToken)
    {
        if (!folder.StartsWith(MysqlNames.Folder, StringComparison.Ordinal) || !folder.EndsWith('/'))
        {
            throw new ArgumentException($"Not a folder of the dumps: {folder}", nameof(folder));
        }

        IReadOnlyList<S3File> all = await storage.ListAsync(folder, cancellationToken);
        HashSet<string> names = all.Select(item => item.Name).ToHashSet();
        List<S3File> dumps = all.Where(item => MysqlNames.IsDump(item.Name) && MysqlNames.OriginOf(item.Name) != null).ToList();
        await Parallel.ForEachAsync(dumps.Where(item => names.Contains(DumpStore.DetailsNameOf(item.Name)) && !_details.ContainsKey(item)),
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken }, async (item, token) =>
            {
                string text = await storage.ReadTextAsync(DumpStore.DetailsNameOf(item.Name), MaxDetails, token);
                _details[item] = DumpStore.ParseDetails(text);
            });
        return dumps.Select(item => (item, _details.GetValueOrDefault(item))).ToList();
    }

    public void RequireConfigured()
    {
        if (!Status.Configured)
        {
            throw ApiException.Conflict($"S3 is not set up: {Status.Problem}");
        }
    }

    public JobInfo StartUpload(string file)
    {
        RequireConfigured();
        store.Get(MysqlNames.CheckInFolder(file));
        return jobs.Start(NewRequest("s3-upload", $"Upload {file}", file, async (context, cancellationToken) =>
        {
            await UploadAsync(context, file, cancellationToken);
            return 0;
        }));
    }

    public JobInfo StartDownload(string file)
    {
        RequireConfigured();
        store.PathOf(MysqlNames.CheckInFolder(file));
        return jobs.Start(NewRequest("s3-download", $"Download {file}", file, async (context, cancellationToken) =>
        {
            await DownloadAsync(context, file, cancellationToken);
            return 0;
        }));
    }

    public async Task UploadAsync(IOutputWriter output, string file, CancellationToken cancellationToken)
    {
        LocalDump dump = store.Get(MysqlNames.CheckInFolder(file));
        string path = store.PathOf(file);
        output.WriteLine($"Uploading to {Status.Bucket}/{Status.Prefix}{file}");
        string sha256 = await HashAsync(path, cancellationToken);
        if (dump.Details is { Sha256.Length: > 0 } details && details.Sha256 != sha256)
        {
            throw new InvalidOperationException($"{file} has changed since it was dumped (checksum differs). It was not uploaded.");
        }

        // Details first: the dump itself is what makes the entry appear in the list.
        if (dump.Details != null)
        {
            await storage.UploadAsync(store.DetailsPathOf(file), DumpStore.DetailsNameOf(file), null, _ => { }, cancellationToken);
        }

        using (var progress = new ProgressLine(output, "Uploaded", dump.Size))
        {
            await storage.UploadAsync(path, file, sha256, progress.Report, cancellationToken);
        }

        output.WriteLine($"In the bucket, size checked. sha256 {sha256}");
    }

    /// <summary>Puts the dump into the local folder. An identical file that is there already is kept; a different one is an error.</summary>
    public async Task DownloadAsync(IOutputWriter output, string file, CancellationToken cancellationToken)
    {
        string path = store.PathOf(MysqlNames.CheckInFolder(file));
        (long size, string? sha256) = await storage.DescribeAsync(file, cancellationToken);
        if (File.Exists(path))
        {
            string localSha = await HashAsync(path, cancellationToken);
            if (sha256 != null ? sha256 == localSha : size == new FileInfo(path).Length)
            {
                output.WriteLine($"{file} is already on this PC.");
                return;
            }

            throw new InvalidOperationException($"A different file named {file} is already on this PC. Delete it first to use the one from the bucket.");
        }

        output.WriteLine($"Downloading {Status.Bucket}/{Status.Prefix}{file}");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string part = path + ".part";
        try
        {
            using (var progress = new ProgressLine(output, "Downloaded", size))
            {
                await storage.DownloadAsync(file, part, progress.Report, cancellationToken);
            }

            await TryDownloadDetailsAsync(file, cancellationToken);
            string actual = await HashAsync(part, cancellationToken);
            if (sha256 != null && actual != sha256)
            {
                throw new InvalidOperationException($"The downloaded file is damaged: sha256 is {actual}, expected {sha256}.");
            }

            File.Move(part, path);
            output.WriteLine(sha256 == null ? $"Saved. The bucket has no checksum for it; sha256 is {actual}" : $"Saved, checksum equal. sha256 {actual}");
        }
        finally
        {
            File.Delete(part);
            if (!File.Exists(path))
            {
                File.Delete(store.DetailsPathOf(file));
            }
        }
    }

    public async Task DeleteAsync(string file, CancellationToken cancellationToken)
    {
        store.PathOf(MysqlNames.CheckInFolder(file)); // only dumps can be deleted
        await storage.DescribeAsync(file, cancellationToken); // 404 when it is not there
        await storage.DeleteAsync(file, cancellationToken);
        await storage.DeleteAsync(DumpStore.DetailsNameOf(file), cancellationToken);
    }

    /// <summary>After an upload, before the file here is deleted: asks the bucket again what it has.</summary>
    public async Task RequireStoredAsync(string file, CancellationToken cancellationToken)
    {
        LocalDump dump = store.Get(MysqlNames.CheckInFolder(file));
        (long size, string? sha256) = await storage.DescribeAsync(file, cancellationToken);
        if (size != dump.Size || sha256 == null || sha256 != dump.Details?.Sha256)
        {
            throw new InvalidOperationException($"The bucket does not hold the same file: {size} bytes, sha256 {sha256 ?? "unknown"}.");
        }
    }

    private async Task TryDownloadDetailsAsync(string file, CancellationToken cancellationToken)
    {
        try
        {
            await storage.DownloadAsync(DumpStore.DetailsNameOf(file), store.DetailsPathOf(file), _ => { }, cancellationToken);
        }
        catch (ApiException e) when (e.Status == StatusCodes.Status404NotFound)
        {
            // Stored by something else.
        }
    }

    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken)).ToLowerInvariant();
    }

    private JobRequest NewRequest(string kind, string title, string file, Func<IJobContext, CancellationToken, Task<int>> body)
    {
        string? target = inspector.OriginOf(file, store.Find(file)?.Details).Target;
        return new JobRequest(kind, title)
        {
            Project = target == null ? null : inspector.ProjectOf(target),
            CommandLine = kind == "s3-upload" ? $"{file} → {Status.Bucket}/{Status.Prefix}{file}" : $"{Status.Bucket}/{Status.Prefix}{file} → {file}",
            ConcurrencyKey = $"dump-file|{file}",
            Meta = new Dictionary<string, string> { ["file"] = file },
            Body = body,
        };
    }
}
