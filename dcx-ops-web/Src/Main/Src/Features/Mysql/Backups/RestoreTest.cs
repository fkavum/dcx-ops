using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;

namespace Main.Features.Mysql.Backups;

public sealed record RestoreTestRequest(EDumpSource Source, string File);

/// <summary>
/// Proves that a dump can be restored: into a MySQL container that is started for it on this PC, has no network, and is removed afterwards.
/// No target of the config takes part, so nothing of the user can be hit.
/// </summary>
public sealed partial class RestoreTest(MysqlCommands commands, MysqlInspector inspector, DumpStore store, DumpBucket bucket, IProcessRunner runner, IToolResolver tools, IJobService jobs)
{
    /// <summary>Also the time after which the container ends by itself, should the app die.</summary>
    private const int MaxSeconds = 2 * 60 * 60;

    private static readonly TimeSpan StartTime = TimeSpan.FromMinutes(3);

    [GeneratedRegex(@"^(?<version>5\.7|[89]\.\d+)\.")]
    private static partial Regex KnownVersion();

    [GeneratedRegex(@"^[A-Za-z0-9_]+\z")]
    private static partial Regex CharsetPattern();

    public JobInfo Start(RestoreTestRequest request)
    {
        tools.Require("docker");
        MysqlNames.CheckDatabase(MysqlNames.DatabaseOf(request.File));
        if (request.Source == EDumpSource.Local)
        {
            store.Get(request.File);
        }
        else
        {
            bucket.RequireConfigured();
            store.PathOf(MysqlNames.CheckInFolder(request.File));
        }

        string? target = inspector.OriginOf(request.File, store.Find(request.File)?.Details).Target;
        return jobs.Start(new JobRequest("mysql-restore-test", $"Test restore of {request.File}")
        {
            Project = target == null ? null : inspector.ProjectOf(target),
            CommandLine = $"{request.File} → a new MySQL container, removed afterwards",
            ConcurrencyKey = "mysql-restore-test",
            Meta = new Dictionary<string, string> { ["file"] = request.File },
            Body = (context, cancellationToken) => RunAsync(context, request, cancellationToken),
        });
    }

    private async Task<int> RunAsync(IJobContext context, RestoreTestRequest request, CancellationToken cancellationToken)
    {
        bool wasHere = store.Find(request.File) != null;
        string container = $"dcx-ops-restore-test-{context.JobId[^6..]}";
        bool started = false;
        try
        {
            if (request.Source == EDumpSource.S3)
            {
                await bucket.DownloadAsync(context, request.File, cancellationToken);
            }

            LocalDump dump = store.Get(request.File);
            string path = store.PathOf(request.File);
            SqlFileReport report = await Task.Run(() => SqlFile.Inspect(path, _ => { }, cancellationToken), cancellationToken);
            if (report.Problem != null || !report.IsMysqldump || report.Databases.Count > 1 || report.Unsupported != null)
            {
                throw new InvalidOperationException(report.Problem ?? "Only a dump of one database, written by mysqldump, can be tested.");
            }

            string image = ImageFor(dump.Details?.ServerVersion);
            var server = new MysqlTargetConfig { Name = "the test container", Mode = EMysqlMode.Container, Container = container, User = "root", Password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)) };
            // The name in the file, when it has one: then its statements about the database are right as they are.
            string database = MysqlNames.CheckDatabase(report.Databases.FirstOrDefault() ?? dump.Database);

            started = true;
            await RequireAsync(context, new ProcessSpec("docker", "run", "-d", "--rm", "--name", container, "--network", "none", "-e", "MYSQL_ROOT_PASSWORD", "--entrypoint", "timeout", image,
                MaxSeconds.ToString(CultureInfo.InvariantCulture), "docker-entrypoint.sh", "mysqld", "--log-bin-trust-function-creators=1", "--event-scheduler=OFF")
            {
                Env = new Dictionary<string, string?> { ["MYSQL_ROOT_PASSWORD"] = server.Password },
            }, "The container could not be started", cancellationToken);
            await WaitUntilReadyAsync(context, server, cancellationToken);

            string options = dump.Details is { } details && CharsetPattern().IsMatch(details.Charset) && CharsetPattern().IsMatch(details.Collation) ? $" CHARACTER SET {details.Charset} COLLATE {details.Collation}" : "";
            await RequireAsync(context, commands.Query(server, $"CREATE DATABASE `{database}`{options}"), "The database could not be created", cancellationToken);
            using (var progress = new ProgressLine(context, "Sent", dump.Size))
            {
                await RequireAsync(context, commands.Restore(server, database, path, progress.Report), "The dump cannot be restored", cancellationToken);
            }

            await CompareAsync(context, server, database, report, cancellationToken);
            return 0;
        }
        finally
        {
            if (started)
            {
                CapturedResult removed = await runner.CaptureAsync(new ProcessSpec("docker", "rm", "-f", "-v", container), TimeSpan.FromSeconds(30), CancellationToken.None);
                context.WriteLine(removed.Succeeded || removed.StdErr.Contains("No such container") || removed.StdErr.Contains("already in progress")
                    ? "The container is removed." : $"The container {container} could not be removed: {removed.StdErr.Trim()}. It ends by itself within {MaxSeconds / 3600} hours.");
            }

            if (!wasHere && request.Source == EDumpSource.S3 && store.Find(request.File) != null)
            {
                store.Delete(request.File);
                context.WriteLine("The downloaded file is removed.");
            }
        }
    }

    /// <summary>The same version as where it came from, as far as there is an image of it.</summary>
    internal static string ImageFor(string? serverVersion) =>
        serverVersion == null || KnownVersion().Match(serverVersion) is { Success: true } && !serverVersion.Contains("MariaDB", StringComparison.OrdinalIgnoreCase)
            ? $"mysql:{(serverVersion == null ? "8.0" : KnownVersion().Match(serverVersion).Groups["version"].Value)}"
            : throw new InvalidOperationException($"There is no test for a dump of MySQL {serverVersion}.");

    /// <summary>Over TCP: the image first starts a server for its own setup, which has only a socket.</summary>
    private async Task WaitUntilReadyAsync(IJobContext context, MysqlTargetConfig server, CancellationToken cancellationToken)
    {
        context.WriteLine("Waiting for MySQL to start");
        var ask = new ProcessSpec("docker", "exec", "-e", "MYSQL_PWD", server.Container!, "mysql", "--host=127.0.0.1", "--protocol=TCP", "--user=root", "--execute=SELECT 1")
        {
            Env = new Dictionary<string, string?> { ["MYSQL_PWD"] = server.Password },
        };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(StartTime);
        string last = "";
        try
        {
            while (true)
            {
                CapturedResult answer = await runner.CaptureAsync(ask, TimeSpan.FromSeconds(10), limit.Token);
                if (answer.Succeeded)
                {
                    return;
                }

                last = answer.StdErr.Trim();
                if (last.Contains("No such container") || last.Contains("is not running"))
                {
                    break;
                }

                await Task.Delay(1000, limit.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }

        throw new InvalidOperationException($"MySQL did not start in the container: {last}");
    }

    /// <summary>With what is in the file. The source goes on changing, so its rows are no measure.</summary>
    private async Task CompareAsync(IJobContext context, MysqlTargetConfig server, string database, SqlFileReport report, CancellationToken cancellationToken)
    {
        IReadOnlyList<TableInfo> restored = await inspector.ListTablesAsync(server, database, cancellationToken);
        List<string> expected = report.Tables.Union(report.Views).ToList(), missing = expected.Except(restored.Select(table => table.Name)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"Restored without an error, but these are missing: {string.Join(", ", missing)}");
        }

        long rows = 0;
        List<TableInfo> tables = restored.Where(table => !table.IsView).ToList();
        foreach (TableInfo[] some in tables.Chunk(50))
        {
            string sql = string.Join(" UNION ALL ", some.Select((table, i) => $"SELECT {i}, COUNT(*) FROM `{database}`.`{table.Name.Replace("`", "``")}`"));
            CapturedResult counts = await runner.CaptureAsync(commands.Query(server, sql), TimeSpan.FromMinutes(10), cancellationToken);
            if (!counts.Succeeded)
            {
                throw new InvalidOperationException($"The restored tables cannot be read: {counts.StdErr.Trim()}");
            }

            foreach (string[] line in counts.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim().Split('\t')))
            {
                long count = long.Parse(line[1], CultureInfo.InvariantCulture);
                rows += count;
                context.WriteLine($"  {some[int.Parse(line[0], CultureInfo.InvariantCulture)].Name}: {count.ToString("N0", CultureInfo.InvariantCulture)} rows");
            }
        }

        string result = $"{BackupTexts.Count(tables.Count, "table")}, {BackupTexts.Count(restored.Count - tables.Count, "view")}, {rows.ToString("N0", CultureInfo.InvariantCulture)} rows";
        context.SetMeta("result", result);
        context.WriteLine($"This dump can be restored: {result}. Every table and view of the file is there.");
    }

    private static async Task RequireAsync(IJobContext context, ProcessPipeline pipeline, string otherwise, CancellationToken cancellationToken)
    {
        int exitCode = await context.RunAsync(pipeline, cancellationToken);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"{otherwise} (exit code {exitCode}).");
        }
    }
}
