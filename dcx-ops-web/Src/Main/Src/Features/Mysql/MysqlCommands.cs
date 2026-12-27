using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Mysql;

/// <summary>
/// The command lines for all four ways to reach a target: tools on the machine or in a container, here or over ssh.
/// The password is never part of one: here it is passed in the environment, to a remote host as the first line of the input.
/// </summary>
public sealed class MysqlCommands(ISshCommandBuilder ssh)
{
    /// <summary>
    /// "loose": ignored with a warning by clients that do not know the option (5.7, MariaDB).
    /// set-gtid-purged: a dump with GTIDs cannot be restored next to other data. column-statistics: 8.x clients fail on 5.7 servers.
    /// no-tablespaces: would need the PROCESS privilege.
    /// </summary>
    private static readonly string[] DumpOptions =
    [
        "--single-transaction", "--quick", "--triggers", "--hex-blob", "--no-tablespaces", "--default-character-set=utf8mb4",
        "--loose-set-gtid-purged=OFF", "--loose-column-statistics=0",
    ];

    // ssh without a login shell has a short PATH; the usual bin folders are added by the ssh feature.
    private const string RemotePath = "PATH=\"$PATH:/usr/local/mysql/bin:/opt/homebrew/opt/mysql-client/bin\"";

    /// <summary>
    /// The dump as gzip in <paramref name="outputFile"/>. A remote host zips it before it is sent. The dump names no database,
    /// so it can be restored under any name.
    /// </summary>
    public ProcessPipeline Dump(MysqlTargetConfig target, string database, IReadOnlyList<string> tables, bool schemaOnly, string outputFile)
    {
        List<string> args = [..DumpOptions];
        if (tables.Count == 0)
        {
            args.AddRange(["--routines", "--events"]);
        }

        if (schemaOnly)
        {
            args.Add("--no-data");
        }

        args.Add(database);
        args.AddRange(tables);
        bool remote = !ssh.IsLocal(target.Host);
        return new ProcessPipeline(remote ? Remote(target, "mysqldump", args, false, "", " | gzip -c") : Local(target, "mysqldump", args, false))
        {
            OutputFile = outputFile,
            GzipOutput = !remote,
        };
    }

    /// <summary>
    /// binary-mode: the input is data only, client commands in it ("system …") are not run. Stops at the first error.
    /// </summary>
    public ProcessPipeline Restore(MysqlTargetConfig target, string database, string inputFile, Action<long>? progress = null)
    {
        List<string> args = ["--binary-mode", "--default-character-set=utf8mb4", "--max-allowed-packet=1G", $"--database={database}"];
        bool remote = !ssh.IsLocal(target.Host);
        bool zipped = MysqlNames.IsZipped(inputFile);
        ProcessSpec mysql = remote
            ? Remote(target, "mysql", args, true, zipped ? "gunzip -c | " : "", "")
            : Local(target, "mysql", args, true);
        return new ProcessPipeline(mysql) { InputFile = inputFile, GunzipInput = zipped && !remote, InputProgress = progress };
    }

    /// <summary>Runs SQL; the rows come as tab-separated lines without a header.</summary>
    public ProcessSpec Query(MysqlTargetConfig target, string sql)
    {
        List<string> args = ["--batch", "--skip-column-names", "--default-character-set=utf8mb4", "--connect-timeout=10", $"--execute={sql}"];
        return ssh.IsLocal(target.Host) ? Local(target, "mysql", args, false) : Remote(target, "mysql", args, false, "", "");
    }

    private static ProcessSpec Local(MysqlTargetConfig target, string tool, IEnumerable<string> args, bool input)
    {
        string[] command = CommandOf(target, tool, args, input);
        return new ProcessSpec(command[0], command[1..])
        {
            Env = new Dictionary<string, string?> { ["MYSQL_PWD"] = target.Password ?? "" },
        };
    }

    private ProcessSpec Remote(MysqlTargetConfig target, string tool, IEnumerable<string> args, bool input, string before, string after)
    {
        string password = target.Password ?? "";
        if (password.Contains('\n') || password.Contains('\r'))
        {
            throw ApiException.BadRequest($"{target.Name}: a password with a line break cannot be sent to a remote host.");
        }

        string command = string.Join(' ', CommandOf(target, tool, args, input).Select(Quote));
        string script = $"set -o pipefail; {RemotePath}; IFS= read -r MYSQL_PWD; export MYSQL_PWD; {before}{command}{after}";
        return ssh.BuildCommand(target.Host, script) with { StdinText = password + "\n" };
    }

    private static string[] CommandOf(MysqlTargetConfig target, string tool, IEnumerable<string> args, bool input)
    {
        string user = $"--user={target.User}";
        if (target.Mode == EMysqlMode.Container)
        {
            if (string.IsNullOrEmpty(target.Container))
            {
                throw ApiException.BadRequest($"{target.Name}: mode is container but no container is set in the config file.");
            }

            string[] interactive = input ? ["-i"] : [];
            return ["docker", "exec", ..interactive, "-e", "MYSQL_PWD", target.Container, tool, user, ..args];
        }

        // no-defaults (must come first): a my.cnf could bring another password or options that change the dump.
        // TCP: "localhost" would otherwise mean the socket and ignore the port.
        return [tool, "--no-defaults", $"--host={target.Address}", $"--port={target.Port}", "--protocol=TCP", user, ..args];
    }

    private static string Quote(string arg) =>
        arg.All(c => char.IsAsciiLetterOrDigit(c) || "-_./:=@%+,".Contains(c)) && arg.Length > 0 ? arg : Shell.Quote(arg);
}
