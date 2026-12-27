using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;

namespace Main.Features.Mysql;

public sealed partial class RestoreService(
    IConfigStore configStore, MysqlInspector inspector, MysqlCommands commands, DumpStore store, DumpBucket bucket, DumpService dumps, IJobService jobs)
{
    [GeneratedRegex(@"^[A-Za-z0-9_]+\z")]
    private static partial Regex CharsetPattern();

    public JobInfo Start(RestoreRequest request)
    {
        MysqlTargetConfig target = CheckAllowed(request.Target, request.Database);
        string database = MysqlNames.CheckDatabase(request.Database);
        if (request.Confirm != database)
        {
            throw ApiException.BadRequest($"Type the database name {database} to confirm the restore.");
        }

        inspector.RequireTools(target);
        string path = store.PathOf(request.File);
        if (request.Source == EDumpSource.Local)
        {
            store.Get(request.File);
        }
        else
        {
            bucket.RequireConfigured();
            MysqlNames.CheckInFolder(request.File);
        }

        return jobs.Start(new JobRequest("mysql-restore", $"Restore {request.File} into {database} on {target.Name}")
        {
            Project = inspector.ProjectOf(target.Name),
            CommandLine = commands.Restore(target, database, path).Display,
            ConcurrencyKey = dumps.KeyOf(target, database),
            Meta = new Dictionary<string, string> { ["target"] = target.Name, ["database"] = database, ["file"] = request.File },
            Body = (context, cancellationToken) => RunAsync(context, request, cancellationToken),
        });
    }

    /// <summary>
    /// Locked are a protected target, and a database that a protected target points to under another name.
    /// </summary>
    public MysqlTargetConfig CheckAllowed(string targetName, string database)
    {
        MysqlTargetConfig target = inspector.Get(targetName);
        MysqlTargetConfig? locking = target.Protected
            ? target
            : configStore.Config.MysqlTargets.FirstOrDefault(other =>
                other.Protected && inspector.ServerOf(other) == inspector.ServerOf(target)
                && string.Equals(other.Database, database, StringComparison.OrdinalIgnoreCase));
        return locking == null
            ? target
            : throw new ApiException(StatusCodes.Status403Forbidden,
                $"Restore into {database} is locked: {locking.Name} is protected. Only the settings of that target can change this.");
    }

    private async Task<int> RunAsync(IJobContext context, RestoreRequest request, CancellationToken cancellationToken)
    {
        // Everything that can be checked is checked before the destination is touched.
        if (request.Source == EDumpSource.S3)
        {
            await bucket.DownloadAsync(context, request.File, cancellationToken);
        }

        LocalDump dump = store.Get(request.File);
        string path = store.PathOf(request.File);
        SqlFileReport report = await CheckFileAsync(context, dump, path, cancellationToken);

        // Again: the job may have waited in a queue while the config changed.
        MysqlTargetConfig target = CheckAllowed(request.Target, request.Database);
        ServerInfo server = await inspector.DescribeAsync(target, cancellationToken);
        DatabaseInfo? existing = server.Databases.FirstOrDefault(item => item.Name == request.Database);
        await ShowEffectAsync(context, target, request, report, server, existing, cancellationToken);

        string? savedAs = null;
        if (existing is { IsEmpty: false })
        {
            if (request.DumpFirst)
            {
                context.WriteLine("\nSaving the destination first");
                savedAs = await dumps.RunAsync(context, target, request.Database, [], false, true, cancellationToken);
            }
            else
            {
                context.WriteLine("The destination is not saved first, as chosen.");
            }
        }

        string? redirected = null;
        try
        {
            if (report.Databases.Count > 0)
            {
                context.WriteLine($"\nThe file switches to the database {report.Databases[0]} by itself; preparing a copy that stays in {request.Database}");
                redirected = Path.Combine(context.Directory, "redirected.sql.gz");
                await Task.Run(() => SqlFile.Redirect(path, redirected, request.Database, cancellationToken), cancellationToken);
            }

            context.WriteLine("");
            await PrepareDatabaseAsync(context, target, request, dump.Details, existing, savedAs, cancellationToken);
            await LoadAsync(context, target, request.Database, redirected ?? path, savedAs, cancellationToken);
        }
        finally
        {
            if (redirected != null)
            {
                File.Delete(redirected);
            }
        }

        DatabaseInfo? after = (await inspector.DescribeAsync(target, cancellationToken)).Databases.FirstOrDefault(item => item.Name == request.Database);
        context.WriteLine($"Restored. {request.Database} on {target.Name} now has {after?.Tables ?? 0} tables and views; the dump holds {report.Tables.Count + report.Views.Count}.");
        return 0;
    }

    private static async Task<SqlFileReport> CheckFileAsync(IJobContext context, LocalDump dump, string path, CancellationToken cancellationToken)
    {
        context.WriteLine($"Checking {dump.File}");
        SqlFileReport report;
        try
        {
            using var progress = new ProgressLine(context, "Read", dump.Size);
            report = await Task.Run(() => SqlFile.Inspect(path, progress.Report, cancellationToken), cancellationToken);
        }
        catch (InvalidDataException e)
        {
            throw new InvalidOperationException($"The file is damaged: {e.Message} Nothing was changed.", e);
        }

        string? problem = report.Problem
                          ?? (dump.Details is { Sha256.Length: > 0 } details && details.Sha256 != report.Sha256 ? "The file has changed since it was dumped (checksum differs)." : null)
                          ?? (report.Unsupported != null ? $"The file has a statement about a database that cannot be redirected: {report.Unsupported}" : null)
                          ?? (report.Databases.Count > 1 ? $"The file holds several databases ({string.Join(", ", report.Databases)}); only dumps of one database can be restored." : null);
        if (problem != null)
        {
            throw new InvalidOperationException($"{problem} Nothing was changed.");
        }

        context.WriteLine(report.IsMysqldump
            ? $"Complete: {report.Tables.Count} tables, {report.Views.Count} views, {ProgressLine.Format(report.SqlSize)} of SQL"
            : $"Not written by mysqldump, so it cannot be told whether it is complete. {ProgressLine.Format(report.SqlSize)} of SQL");
        return report;
    }

    private async Task ShowEffectAsync(
        IJobContext context, MysqlTargetConfig target, RestoreRequest request, SqlFileReport report, ServerInfo server, DatabaseInfo? existing,
        CancellationToken cancellationToken)
    {
        string place = $"{request.Database} on {target.Name} (MySQL {server.Version})";
        if (existing == null)
        {
            context.WriteLine($"Destination: {place} does not exist and is created.");
        }
        else if (existing.IsEmpty)
        {
            context.WriteLine($"Destination: {place} is empty.");
        }
        else if (request.Clean)
        {
            context.WriteLine($"Destination: {place} is dropped with its {existing.Tables} tables and views and created again.");
        }
        else
        {
            HashSet<string> incoming = new([..report.Tables, ..report.Views], StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<TableInfo> tables = await inspector.ListTablesAsync(target, request.Database, cancellationToken);
            int replaced = tables.Count(table => incoming.Contains(table.Name));
            context.WriteLine($"Destination: {place}: {replaced} tables and views are replaced, {tables.Count - replaced} that are not in the dump stay as they are.");
        }
    }

    private async Task PrepareDatabaseAsync(
        IJobContext context, MysqlTargetConfig target, RestoreRequest request, DumpDetails? details, DatabaseInfo? existing, string? savedAs,
        CancellationToken cancellationToken)
    {
        bool drop = request.Clean && existing != null;
        if (existing != null && !drop)
        {
            return;
        }

        string charset = details?.Charset is { Length: > 0 } dumped ? dumped : existing?.Charset ?? "";
        string collation = details?.Collation is { Length: > 0 } dumpedCollation ? dumpedCollation : existing?.Collation ?? "";
        string options = CharsetPattern().IsMatch(charset) && CharsetPattern().IsMatch(collation) ? $" CHARACTER SET {charset} COLLATE {collation}" : "";
        string sql = (drop ? $"DROP DATABASE `{request.Database}`; " : "") + $"CREATE DATABASE `{request.Database}`{options}";
        int exitCode = await context.RunAsync(commands.Query(target, sql), cancellationToken);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"The database could not be created (exit code {exitCode})."
                + (savedAs == null ? "" : $" Its earlier content is in {savedAs}."));
        }
    }

    private async Task LoadAsync(
        IJobContext context, MysqlTargetConfig target, string database, string path, string? savedAs, CancellationToken cancellationToken)
    {
        string advice = $"{database} on {target.Name} is now only partly restored."
                        + (savedAs == null ? "" : $" Its earlier content is in {savedAs}.");
        int exitCode;
        try
        {
            using var progress = new ProgressLine(context, "Sent", new FileInfo(path).Length);
            exitCode = await context.RunAsync(commands.Restore(target, database, path, progress.Report), cancellationToken);
        }
        catch (Exception e)
        {
            context.WriteLine($"\n{advice}");
            if (e is OperationCanceledException)
            {
                throw;
            }

            throw new InvalidOperationException($"{e.Message} {advice}", e);
        }

        if (exitCode != 0)
        {
            throw new InvalidOperationException($"The restore failed with exit code {exitCode}. {advice}");
        }
    }
}
