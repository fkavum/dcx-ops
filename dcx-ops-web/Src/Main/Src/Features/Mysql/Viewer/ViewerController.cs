using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Mysql.Viewer;

/// <summary>The read-only database viewer. Requests with a statement or values in them are POST, but none changes anything.</summary>
[ApiController]
[Route("api/mysql/viewer/{target}")]
public sealed class ViewerController(ViewerService viewer) : ControllerBase
{
    public sealed record RoutineText(string Sql);

    [HttpGet]
    public Task<ViewerServer> Server(string target, CancellationToken cancellationToken) => viewer.GetServerAsync(target, cancellationToken);

    [HttpGet("objects")]
    public Task<ViewerObjects> Objects(string target, string database, CancellationToken cancellationToken) => viewer.GetObjectsAsync(target, database, cancellationToken);

    [HttpGet("structure")]
    public Task<ViewerStructure> Structure(string target, string database, string table, CancellationToken cancellationToken) =>
        viewer.GetStructureAsync(target, database, table, cancellationToken);

    [HttpGet("routine")]
    public async Task<RoutineText> Routine(string target, string database, ERoutineKind kind, string name, CancellationToken cancellationToken) =>
        new(await viewer.GetRoutineAsync(target, database, kind, name, cancellationToken));

    [HttpPost("rows")]
    public Task<QueryResult> Rows(string target, RowsRequest request, CancellationToken cancellationToken) => viewer.GetRowsAsync(target, request, cancellationToken);

    [HttpPost("count")]
    public Task<CountResult> Count(string target, CountRequest request, CancellationToken cancellationToken) => viewer.CountAsync(target, request, cancellationToken);

    [HttpPost("checksum")]
    public Task<ChecksumResult> Checksum(string target, ChecksumRequest request, CancellationToken cancellationToken) => viewer.ChecksumAsync(target, request, cancellationToken);

    [HttpPost("sql")]
    public Task<QueryResult> Sql(string target, SqlRequest request, CancellationToken cancellationToken) => viewer.RunSqlAsync(target, request, cancellationToken);
}
