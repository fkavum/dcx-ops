using System.Text.RegularExpressions;
using Main.Core.Common;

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

    /// <summary>The folder of a target's dumps.</summary>
    public static string FolderOf(string target) => NotFileSafe().Replace(target, "_") is var name && name.Trim('.').Length > 0 ? name : "_";

    /// <summary>"shop-local/shop_20261231_235900.sql.gz", in local time.</summary>
    public static string DumpName(string target, string database, DateTime localTime) =>
        $"{FolderOf(target)}/{database}_{localTime:yyyyMMdd_HHmmss}.sql.gz";

    public static bool IsDump(string file) =>
        file.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".sql.gz", StringComparison.OrdinalIgnoreCase);

    public static bool IsZipped(string file) => file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);

    /// <summary>What a file name says about its database: the part before the time, or the whole name without extension.</summary>
    public static string DatabaseOf(string file)
    {
        string name = file[(file.LastIndexOf('/') + 1)..];
        name = name[..name.LastIndexOf(".sql", StringComparison.OrdinalIgnoreCase)];
        Match match = DumpPattern().Match(name);
        return match.Success ? match.Groups["database"].Value : name;
    }
}
