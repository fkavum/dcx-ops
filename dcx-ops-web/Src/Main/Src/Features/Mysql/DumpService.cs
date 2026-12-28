using System.Diagnostics;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;

namespace Main.Features.Mysql;

public sealed class DumpService(MysqlInspector inspector, MysqlCommands commands, DumpStore store, DumpBucket bucket, IJobService jobs, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;


    public JobInfo Start(DumpRequest request)
    {
        MysqlTargetConfig target = inspector.Get(request.Target);
        string database = MysqlNames.CheckDatabase(string.IsNullOrEmpty(request.Database) ? target.Database : request.Database);
        List<string> tables = (request.Tables ?? []).Select(MysqlNames.CheckTable).Distinct().ToList();
        inspector.RequireTools(target);
        if (request.Upload)
        {
            bucket.RequireConfigured();
        }

        string what = (tables.Count, request.SchemaOnly) switch
        {
            (0, false) => "",
            (0, true) => " (structure only)",
            (_, false) => $" ({tables.Count} tables)",
            _ => $" ({tables.Count} tables, structure only)",
        };
        // The real name has the time at which the dump starts, which is later when it has to wait.
        string shownPath = store.PathOf(MysqlNames.DumpName(MysqlInspector.ServerNameOf(target), database, inspector.EnvironmentOf(target), DateTime.UtcNow));
        return jobs.Start(new JobRequest("mysql-dump", $"Dump {database} from {target.Name}{what}")
        {
            Project = inspector.ProjectOf(target.Name),
            CommandLine = commands.Dump(target, database, tables, request.SchemaOnly, shownPath).Display,
            ConcurrencyKey = KeyOf(target, database),
            Meta = new Dictionary<string, string> { ["target"] = target.Name, ["database"] = database },
            Body = async (context, cancellationToken) =>
            {
                string file = await RunAsync(context, target, database, tables, request.SchemaOnly, false, cancellationToken);
                if (request.Upload)
                {
                    await bucket.UploadAsync(context, file, cancellationToken);
                }

                return 0;
            },
        });
    }

    /// <summary>
    /// One database of a schedule. The job succeeds only when the dump is complete, checked against the server, and where it belongs. When the
    /// upload fails, the dump stays on this PC.
    /// </summary>
    /// <param name="keepLocal">Leave the file here when it is in the bucket.</param>
    /// <param name="onSaved">Called with the name and the details as soon as the dump itself is good.</param>
    public JobInfo StartScheduled(MysqlTargetConfig target, string database, bool upload, bool keepLocal, Action<string, DumpDetails> onSaved)
    {
        MysqlNames.CheckDatabase(database);
        inspector.RequireTools(target);
        if (upload)
        {
            bucket.RequireConfigured();
        }

        string shownPath = store.PathOf(MysqlNames.DumpName(MysqlInspector.ServerNameOf(target), database, inspector.EnvironmentOf(target), Now));
        return jobs.Start(new JobRequest("mysql-dump", $"Scheduled backup of {database} from {target.Name}")
        {
            Project = inspector.ProjectOf(target.Name),
            CommandLine = commands.Dump(target, database, [], false, shownPath).Display,
            ConcurrencyKey = KeyOf(target, database),
            Meta = new Dictionary<string, string> { ["target"] = target.Name, ["database"] = database, ["scheduled"] = "true" },
            Body = async (context, cancellationToken) =>
            {
                string file = await RunAsync(context, target, database, [], false, false, cancellationToken, scheduled: true);
                onSaved(file, store.Get(file).Details!);
                if (upload)
                {
                    await UploadScheduledAsync(context, file, keepLocal, cancellationToken);
                }

                return 0;
            },
        });
    }

    private async Task UploadScheduledAsync(IJobContext context, string file, bool keepLocal, CancellationToken cancellationToken)
    {
        try
        {
            await bucket.UploadAsync(context, file, cancellationToken);
            await bucket.RequireStoredAsync(file, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new InvalidOperationException($"The dump is good and stays on this PC, but it did not get into the bucket: {e.Message}", e);
        }

        if (!keepLocal)
        {
            store.Delete(file);
            context.WriteLine("The bucket has it, so the file on this PC was removed.");
        }
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <summary>Jobs that read or write the same database run one after the other.</summary>
    public string KeyOf(MysqlTargetConfig target, string database) => $"mysql|{inspector.ServerOf(target)}|{database}";

    /// <summary>
    /// Dumps and checks the result. Whatever goes wrong is an exception, and then no file is left: a dump that is in the
    /// folder is complete.
    /// </summary>
    public async Task<string> RunAsync(
        IJobContext context, MysqlTargetConfig target, string database, IReadOnlyList<string> tables, bool schemaOnly, bool beforeRestore,
        CancellationToken cancellationToken, bool scheduled = false)
    {
        ServerInfo server = await inspector.DescribeAsync(target, cancellationToken);
        DatabaseInfo info = server.Databases.FirstOrDefault(item => item.Name == database)
                            ?? throw ApiException.NotFound($"There is no database {database} on {target.Name}.");
        context.WriteLine($"MySQL {server.Version}, {database}: {info.Tables} tables, about {ProgressLine.Format(info.Bytes)}");

        string file = store.NewName(MysqlInspector.ServerNameOf(target), database, inspector.EnvironmentOf(target), Now);
        string path = store.PathOf(file);
        context.SetMeta(beforeRestore ? "savedAs" : "file", file);
        DateTime takenAt = Now;
        var watch = Stopwatch.StartNew();
        int exitCode;
        using (var stop = new CancellationTokenSource())
        {
            Task progress = ShowProgressAsync(context, path + ".part", stop.Token);
            try
            {
                exitCode = await context.RunAsync(commands.Dump(target, database, tables, schemaOnly, path), cancellationToken);
            }
            finally
            {
                await stop.CancelAsync();
                await progress;
            }
        }

        if (exitCode != 0)
        {
            throw new InvalidOperationException($"The dump failed with exit code {exitCode}. Nothing was saved.");
        }

        double seconds = Math.Round(watch.Elapsed.TotalSeconds, 1);
        SqlFileReport report;
        try
        {
            report = await Task.Run(() => SqlFile.Inspect(path, _ => { }, cancellationToken), cancellationToken);
            if (report.Problem != null || !report.IsMysqldump)
            {
                throw new InvalidOperationException($"{report.Problem ?? "The output is not that of mysqldump."} Nothing was saved.");
            }

            int? atSource = scheduled ? await RequireAllTablesAsync(target, info, report, cancellationToken) : null;
            store.SaveDetails(file, new DumpDetails(target.Name, database, server.Version, takenAt, seconds)
            {
                Server = MysqlInspector.ServerNameOf(target),
                Environment = inspector.EnvironmentOf(target),
                Where = inspector.DescribePlace(target),
                Size = new FileInfo(path).Length,
                SqlSize = report.SqlSize,
                Sha256 = report.Sha256,
                Charset = info.Charset,
                Collation = info.Collation,
                SchemaOnly = schemaOnly,
                Partial = tables.Count > 0,
                BeforeRestore = beforeRestore,
                Scheduled = scheduled,
                TablesAtSource = atSource,
                Tables = report.Tables,
                Views = report.Views,
            });
        }
        catch
        {
            File.Delete(path);
            File.Delete(store.DetailsPathOf(file));
            throw;
        }

        string size = ProgressLine.Format(new FileInfo(path).Length);
        context.SetMeta("size", size);
        context.WriteLine($"Saved {file}: {size} ({ProgressLine.Format(report.SqlSize)} of SQL), {report.Tables.Count} tables, {seconds} s");
        context.WriteLine($"Checked: gzip readable, \"Dump completed\" line present{(scheduled ? ", as many tables and views as on the server" : "")}. sha256 {report.Sha256}");
        return file;
    }

    /// <summary>One that came or went during the dump may be in it or not, so the smaller number counts.</summary>
    private async Task<int> RequireAllTablesAsync(MysqlTargetConfig target, DatabaseInfo before, SqlFileReport report, CancellationToken cancellationToken)
    {
        int found = report.Tables.Union(report.Views).Count();
        if (found >= before.Tables)
        {
            return before.Tables;
        }

        int after = (await inspector.DescribeAsync(target, cancellationToken)).Databases.FirstOrDefault(item => item.Name == before.Name)?.Tables ?? 0;
        return found >= after ? after
            : throw new InvalidOperationException($"The dump holds only {found} of the {Math.Min(before.Tables, after)} tables and views of {before.Name}. Nothing was saved.");
    }

    private static async Task ShowProgressAsync(IOutputWriter output, string partFile, CancellationToken cancellationToken)
    {
        using var line = new ProgressLine(output, "Received (zipped)");
        try
        {
            while (true)
            {
                await Task.Delay(1000, cancellationToken);
                if (new FileInfo(partFile) is { Exists: true } part)
                {
                    line.Report(part.Length);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
