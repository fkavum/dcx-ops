using Main.Core.Config;
using Main.Features.Jobs;
using Main.Features.Mysql.Backups;
using Main.Features.S3;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Mysql;

[ApiController]
[Route("api/mysql")]
public sealed class MysqlController(
    MysqlInspector inspector, DumpStore store, DumpBucket bucket, DumpService dumps, RestoreService restores, TargetSettings settings, BackupStates backupStates) : ControllerBase
{
    /// <summary>From the config only; connects to nothing.</summary>
    [HttpGet("targets")]
    public IReadOnlyList<TargetInfo> Targets() => inspector.List();

    [HttpPost("targets")]
    public IReadOnlyList<TargetInfo> AddTarget(TargetForm form)
    {
        settings.Save(null, form);
        return inspector.List();
    }

    [HttpPut("targets/{name}")]
    public IReadOnlyList<TargetInfo> ChangeTarget(string name, TargetForm form)
    {
        settings.Save(name, form);
        backupStates.Rename(name, (form.Name ?? "").Trim());
        return inspector.List();
    }

    /// <summary>Takes it out of the config. The database and its dumps stay.</summary>
    [HttpDelete("targets/{name}")]
    public IReadOnlyList<TargetInfo> RemoveTarget(string name)
    {
        settings.Remove(name);
        return inspector.List();
    }

    [HttpPost("targets/test")]
    public Task<IReadOnlyList<TargetCheck>> TestTarget(TestTargetRequest request, CancellationToken cancellationToken) => settings.TestAsync(request, cancellationToken);

    /// <summary>Connects to the server.</summary>
    [HttpGet("targets/{name}/databases")]
    public Task<ServerInfo> Databases(string name, CancellationToken cancellationToken) =>
        inspector.DescribeAsync(inspector.Get(name), cancellationToken);

    [HttpGet("targets/{name}/databases/{database}/tables")]
    public Task<IReadOnlyList<TableInfo>> Tables(string name, string database, CancellationToken cancellationToken) =>
        inspector.ListTablesAsync(inspector.Get(name), database, cancellationToken);

    [HttpPost("dump")]
    public JobInfo Dump(DumpRequest request) => dumps.Start(request);

    [HttpPost("restore")]
    public JobInfo Restore(RestoreRequest request) => restores.Start(request);

    [HttpGet("dumps")]
    public IReadOnlyList<LocalDump> LocalDumps() =>
        store.List().Select(dump => dump with { Origin = inspector.OriginOf(dump.File, dump.Details) }).ToList();

    [HttpDelete("dumps")]
    public void DeleteLocal(string file) => store.Delete(file);

    [HttpGet("bucket")]
    public S3Status BucketStatus() => bucket.Status;

    [HttpGet("bucket/dumps")]
    public Task<IReadOnlyList<BucketDump>> BucketDumps(CancellationToken cancellationToken) => bucket.ListAsync(cancellationToken);

    [HttpDelete("bucket/dumps")]
    public Task DeleteFromBucket(string file, CancellationToken cancellationToken) => bucket.DeleteAsync(file, cancellationToken);

    [HttpPost("bucket/upload")]
    public JobInfo Upload(DumpFileRequest request) => bucket.StartUpload(request.File);

    [HttpPost("bucket/download")]
    public JobInfo Download(DumpFileRequest request) => bucket.StartDownload(request.File);
}
