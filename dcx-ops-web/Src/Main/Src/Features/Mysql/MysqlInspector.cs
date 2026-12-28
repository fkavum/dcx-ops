using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Mysql;

/// <summary>Read-only questions to a target.</summary>
public sealed class MysqlInspector(IConfigStore configStore, MysqlCommands commands, IProcessRunner runner, IToolResolver tools, ISshCommandBuilder ssh)
{
    private const string ContainerAdvice = "or use mode \"container\", which needs only Docker.";

    private const string DescribeSql =
        """
        SELECT 'version', VERSION();
        SELECT 'database', s.schema_name, s.default_character_set_name, s.default_collation_name,
          (SELECT COUNT(*) FROM information_schema.tables t WHERE t.table_schema = s.schema_name),
          (SELECT COUNT(*) FROM information_schema.routines r WHERE r.routine_schema = s.schema_name),
          (SELECT IFNULL(SUM(t.data_length + t.index_length), 0) FROM information_schema.tables t WHERE t.table_schema = s.schema_name)
        FROM information_schema.schemata s
        """;

    public MysqlTargetConfig Get(string name) =>
        configStore.Config.FindMysqlTarget(name) ?? throw ApiException.NotFound($"There is no mysql target \"{name}\" in the config file.");

    public IReadOnlyList<TargetInfo> List()
    {
        AppConfig config = configStore.Config;
        return config.MysqlTargets.Select(target => new TargetInfo(
            target.Name, target.Mode, DescribePlace(target), !ssh.IsLocal(target.Host), target.Database, target.Protected,
            config.Projects.Where(project => project.Databases.Contains(target.Name)).Select(project => project.Id).ToList(),
            FindProblem(target))
        {
            Environment = EnvironmentOf(target),
            EnvironmentKind = KindOf(config, target),
            Server = ServerNameOf(target),
            BrowseProblem = FindProblem(target, forDumps: false),
        }).ToList();
    }

    /// <summary>
    /// The name of an environment of its projects. When the target does not say: "local" on this PC, else the environment of them that runs on its
    /// host, and without one the name of the host.
    /// </summary>
    public string EnvironmentOf(MysqlTargetConfig target)
    {
        if (!string.IsNullOrWhiteSpace(target.Environment))
        {
            return target.Environment.Trim();
        }

        return ssh.IsLocal(target.Host) ? EnvironmentConfig.LocalName
            : configStore.Config.Projects.Where(project => project.Databases.Contains(target.Name)).SelectMany(project => project.Environments)
                .FirstOrDefault(environment => environment.Host == target.Host)?.Name ?? target.Host!;
    }

    /// <summary>What its projects say about the environment of this name, else any project.</summary>
    private EEnvironmentKind KindOf(AppConfig config, MysqlTargetConfig target)
    {
        string name = EnvironmentOf(target);
        return config.Projects.OrderByDescending(project => project.Databases.Contains(target.Name)).Select(project => project.FindEnvironment(name)).FirstOrDefault(found => found != null)?.Kind
               ?? (name.Equals(EnvironmentConfig.LocalName, StringComparison.OrdinalIgnoreCase) ? EEnvironmentKind.Local : EEnvironmentKind.Other);
    }

    public static string ServerNameOf(MysqlTargetConfig target) => MysqlNames.ServerNameOf(target.Server, target.Mode, target.Container, target.Address, target.Host);

    /// <summary>
    /// A dump is of a server and an environment, whichever target it was taken through: the one that names the database comes first, then
    /// the one in the details.
    /// </summary>
    public DumpOrigin OriginOf(string file, DumpDetails? details)
    {
        List<MysqlTargetConfig> targets = configStore.Config.MysqlTargets;
        if (MysqlNames.OriginOf(file) is not { } origin)
        {
            // An older version named the folder after the target.
            MysqlTargetConfig? old = targets.FirstOrDefault(target => target.Name == details?.Target) ?? targets.FirstOrDefault(target => MysqlNames.OldFolderOf(target.Name) == file.Split('/')[0]);
            return new DumpOrigin(old?.Name, old == null ? null : ServerNameOf(old), old == null ? null : EnvironmentOf(old));
        }

        List<MysqlTargetConfig> same = targets.Where(target => ServerNameOf(target) == origin.Server
            && string.Equals(EnvironmentOf(target), details?.Environment is { Length: > 0 } known ? known : origin.Environment, StringComparison.OrdinalIgnoreCase)).ToList();
        MysqlTargetConfig? found = same.FirstOrDefault(target => target.Database == origin.Database) ?? same.FirstOrDefault(target => target.Name == details?.Target) ?? same.FirstOrDefault();
        return new DumpOrigin(found?.Name, origin.Server, details?.Environment is { Length: > 0 } environment ? environment : origin.Environment is { Length: > 0 } named ? named : null);
    }

    /// <summary>The first project that lists the target; its jobs are shown there.</summary>
    public string? ProjectOf(string target) =>
        configStore.Config.Projects.FirstOrDefault(project => project.Databases.Contains(target))?.Id;

    /// <summary>The same text for two targets that are the same server, as far as the config tells.</summary>
    public string ServerOf(MysqlTargetConfig target)
    {
        string host = ssh.IsLocal(target.Host) ? "" : target.Host!;
        string address = target.Address.ToLowerInvariant() is "localhost" or "::1" ? "127.0.0.1" : target.Address.ToLowerInvariant();
        return target.Mode == EMysqlMode.Container ? $"{host}|{target.Container}" : $"{host}|{address}:{target.Port}";
    }

    /// <summary>Fails now, with a hint, when a needed program is missing on this PC. Remote hosts are not checked.</summary>
    public void RequireTools(MysqlTargetConfig target)
    {
        if (FindProblem(target) is { } problem)
        {
            throw new ApiException(StatusCodes.Status424FailedDependency, problem) { Problem = EProblem.Program };
        }
    }

    public async Task<ServerInfo> DescribeAsync(MysqlTargetConfig target, CancellationToken cancellationToken)
    {
        List<string[]> rows = await QueryAsync(target, DescribeSql, cancellationToken);
        return new ServerInfo(
            rows.First(row => row[0] == "version")[1],
            rows.Where(row => row[0] == "database" && !MysqlNames.IsSystem(row[1]))
                .Select(row => new DatabaseInfo(row[1], row[2], row[3], int.Parse(row[4]), int.Parse(row[5]), long.Parse(row[6])))
                .OrderBy(database => database.Name, StringComparer.Ordinal).ToList());
    }

    public async Task<IReadOnlyList<TableInfo>> ListTablesAsync(MysqlTargetConfig target, string database, CancellationToken cancellationToken)
    {
        string sql = "SELECT table_name, table_type, IFNULL(table_rows, 0), IFNULL(data_length + index_length, 0) "
                     + $"FROM information_schema.tables WHERE table_schema = '{MysqlNames.CheckDatabase(database)}'";
        List<string[]> rows = await QueryAsync(target, sql, cancellationToken);
        return rows.Select(row => new TableInfo(row[0], row[1] != "BASE TABLE", long.Parse(row[2]), long.Parse(row[3])))
            .OrderBy(table => table.Name, StringComparer.Ordinal).ToList();
    }

    private async Task<List<string[]>> QueryAsync(MysqlTargetConfig target, string sql, CancellationToken cancellationToken)
    {
        RequireTools(target);
        CapturedResult result = await runner.CaptureAsync(SshFailure.Quick(commands.Query(target, sql)), TimeSpan.FromSeconds(30), cancellationToken);
        if (!result.Succeeded)
        {
            throw Explain(target, result).ToException(target);
        }

        return result.StdOut.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).Select(line => line.Split('\t')).ToList();
    }

    /// <summary>A question that failed.</summary>
    public TargetFailure Explain(MysqlTargetConfig target, CapturedResult result) => result.TimedOut
        ? TargetFailure.NoServer(target, configStore.Config, "no answer in time")
        : TargetFailure.Explain(target, configStore.Config, result.StdErr.Trim() is { Length: > 0 } text ? text : $"Exit code {result.ExitCode}.");

    /// <summary>The programs for dumps are missing here, but the viewer needs none.</summary>
    public bool CanOnlyBrowse(MysqlTargetConfig target) => FindProblem(target) != null && FindProblem(target, forDumps: false) == null;

    public string DescribePlace(MysqlTargetConfig target)
    {
        string host = ssh.IsLocal(target.Host) ? "this PC" : target.Host!;
        return target.Mode == EMysqlMode.Container ? $"container {target.Container} on {host}" : $"{target.Address}:{target.Port} from {host}";
    }

    /// <param name="forDumps">False: for the viewer, which needs no mysql program.</param>
    private string? FindProblem(MysqlTargetConfig target, bool forDumps = true)
    {
        if (target.Mode == EMysqlMode.Container && string.IsNullOrEmpty(target.Container))
        {
            return "Mode is container but no container is set in the config file.";
        }

        if (!ssh.IsLocal(target.Host))
        {
            return tools.Find("ssh") == null ? "ssh was not found on this PC." : null;
        }

        if (target.Mode == EMysqlMode.Container)
        {
            return tools.Find("docker") == null ? "docker was not found on this PC." : null;
        }

        if (!forDumps)
        {
            return null;
        }

        string[] missing = new[] { "mysqldump", "mysql" }.Where(tool => tools.Find(tool) == null).ToArray();
        return missing.Length == 0
            ? null
            : $"{string.Join(" and ", missing)} not found on this PC. Install the MySQL client tools (Mac: brew install mysql-client) {ContainerAdvice}";
    }
}
