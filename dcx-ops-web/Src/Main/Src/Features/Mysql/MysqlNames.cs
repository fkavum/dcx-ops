using System.Globalization;
using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.Mysql;

/// <summary>Which names are accepted, and how dumps are named. Names end up in SQL, shell text, file paths and object keys.</summary>
public static partial class MysqlNames
{
    private static readonly string[] SystemDatabases = ["mysql", "sys", "information_schema", "performance_schema"];

    [GeneratedRegex(@"^[A-Za-z0-9_$][A-Za-z0-9_$-]{0,63}\z")]
    private static partial Regex DatabasePattern();

    [GeneratedRegex(@"^[^-\p{C}`'""\\][^\p{C}`'""\\]{0,63}\z")]
    private static partial Regex TablePattern();

    [GeneratedRegex(@"^(?<database>.+?)_\d{8}_\d{6}(_\d+)?$")]
    private static partial Regex DumpPattern();

    [GeneratedRegex(@"^(?<rest>.+)_\d{8}_\d{6}Z(_\d+)?\.sql(\.gz)?\z", RegexOptions.IgnoreCase)]
    private static partial Regex OriginPattern();

    [GeneratedRegex(@"^(?<time>[0-9]{8}_[0-9]{6})Z(_[0-9]+)?\.sql\.gz\z")]
    private static partial Regex StampPattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,62}\z")]
    private static partial Regex ServerPattern();

    [GeneratedRegex("[^A-Za-z0-9._-]")]
    private static partial Regex NotFileSafe();

    public static bool IsSystem(string database) => SystemDatabases.Contains(database, StringComparer.OrdinalIgnoreCase);

    public static string CheckDatabase(string database)
    {
        if (!DatabasePattern().IsMatch(database))
        {
            throw ApiException.BadRequest($"\"{database}\" cannot be used as a database name: letters, digits, _, $ and - only.");
        }

        return IsSystem(database) ? throw ApiException.BadRequest($"{database} belongs to MySQL itself.") : database;
    }

    public static string CheckTable(string table) =>
        TablePattern().IsMatch(table) ? table : throw ApiException.BadRequest($"\"{table}\" cannot be used as a table name here.");

    /// <summary>
    /// What belongs to this feature, in the bucket (which others use too) and in the dumps folder. A dump has the same name in both:
    /// mysql/&lt;server&gt;/&lt;database&gt;/&lt;database&gt;_&lt;environment&gt;_&lt;UTC time&gt;.sql.gz
    /// </summary>
    public const string Folder = "mysql/";

    /// <summary>Where earlier versions put the dumps of a target. They are still listed.</summary>
    public static string OldFolderOf(string target) => FileSafe(target);

    /// <summary>"mysql/shop/orders/orders_prod_20261231_225900Z.sql.gz"</summary>
    public static string DumpName(string server, string database, string environment, DateTime time) =>
        $"{Folder}{CheckServer(server)}/{CheckDatabase(database)}/{database}_{FileSafe(environment)}_{time.ToUniversalTime():yyyyMMdd_HHmmss}Z.sql.gz";

    /// <summary>Null when the file is not where this version puts dumps. The environment is empty for one that was named by hand.</summary>
    public static (string Server, string Database, string Environment)? OriginOf(string file)
    {
        string[] parts = file.Split('/');
        if (parts.Length != 4 || parts[0] + "/" != Folder)
        {
            return null;
        }

        Match match = OriginPattern().Match(parts[3]);
        bool isOurs = match.Success && match.Groups["rest"].Value.StartsWith(parts[2] + "_", StringComparison.Ordinal);
        return (parts[1], parts[2], isOurs ? match.Groups["rest"].Value[(parts[2].Length + 1)..] : "");
    }

    /// <summary>
    /// When a dump was made that has exactly the name <see cref="DumpName"/> gives for this place. Null for any other name, also when it only looks like one:
    /// "orders_prod_eu_…" is not of "prod".
    /// </summary>
    public static DateTime? TimeOf(string file, string server, string database, string environment)
    {
        string start = $"{Folder}{server}/{database}/{database}_{FileSafe(environment)}_";
        return file.StartsWith(start, StringComparison.Ordinal) && StampPattern().Match(file[start.Length..]) is { Success: true } match
               && DateTime.TryParseExact(match.Groups["time"].Value, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime time)
            ? time : null;
    }

    /// <summary>For everything that touches the bucket: the rest of it is not ours.</summary>
    public static string CheckInFolder(string file) => file.StartsWith(Folder, StringComparison.Ordinal) && OriginOf(file) != null
        ? file
        : throw ApiException.BadRequest($"{file} is not in {Folder}<server>/<database>/. Move it there on this PC first (below the dumps folder), then it can go to S3.");

    public static string CheckServer(string server) => ServerPattern().IsMatch(server)
        ? server
        : throw ApiException.BadRequest($"\"{server}\" cannot be a server name: letters, digits, ., _ and - only.");

    /// <summary>The same rule: serverNameOf in features/mysql/api.ts.</summary>
    public static string ServerNameOf(string? configured, EMysqlMode mode, string? container, string address, string? host)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return FileSafe(configured.Trim());
        }

        bool isHere = address.ToLowerInvariant() is "" or "localhost" or "127.0.0.1" or "::1";
        string name = mode == EMysqlMode.Container ? container ?? "" : isHere ? host ?? "localhost" : address;
        foreach (string ending in mode == EMysqlMode.Container ? new[] { "-container", "-mysql" } : [])
        {
            name = name.Length > ending.Length && name.EndsWith(ending, StringComparison.OrdinalIgnoreCase) ? name[..^ending.Length] : name;
        }

        return FileSafe(name).TrimStart('.', '-', '_') is { Length: > 0 } safe ? safe : "mysql";
    }

    private static string FileSafe(string text) => NotFileSafe().Replace(text, "_") is var name && name.Trim('.').Length > 0 ? name : "_";

    public static bool IsDump(string file) =>
        file.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".sql.gz", StringComparison.OrdinalIgnoreCase);

    public static bool IsZipped(string file) => file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder it is in; elsewhere what its name says: the part before the time, or the whole name without extension.</summary>
    public static string DatabaseOf(string file)
    {
        if (OriginOf(file) is { } origin)
        {
            return origin.Database;
        }

        string name = file[(file.LastIndexOf('/') + 1)..];
        name = name[..name.LastIndexOf(".sql", StringComparison.OrdinalIgnoreCase)];
        Match match = DumpPattern().Match(name);
        return match.Success ? match.Groups["database"].Value : name;
    }
}
