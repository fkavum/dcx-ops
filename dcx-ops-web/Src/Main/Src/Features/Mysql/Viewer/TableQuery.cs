using System.Text;
using System.Text.RegularExpressions;
using Main.Core.Common;

namespace Main.Features.Mysql.Viewer;

/// <summary>The SELECT behind the rows of a table. Names are quoted, values are parameters.</summary>
public sealed partial class TableQuery
{
    /// <summary>What a cell shows of a long value. Enough to read; the rest does not travel.</summary>
    public const int CellSize = 16_000;

    private static readonly Dictionary<EFilterOperator, string> Comparisons = new()
    {
        [EFilterOperator.Equal] = "=",
        [EFilterOperator.NotEqual] = "<>",
        [EFilterOperator.Less] = "<",
        [EFilterOperator.LessOrEqual] = "<=",
        [EFilterOperator.Greater] = ">",
        [EFilterOperator.GreaterOrEqual] = ">=",
    };

    [GeneratedRegex(@"^0x([0-9A-Fa-f]{2})*\z")]
    private static partial Regex HexPattern();

    private readonly List<(string, object?)> _parameters = [];

    public string Sql { get; private init; } = "";
    public IReadOnlyList<(string Name, object? Value)> Parameters => _parameters;

    /// <summary>Which result column has the length of a long value; the length columns come after the real ones.</summary>
    public IReadOnlyDictionary<int, int> LengthColumns { get; private init; } = new Dictionary<int, int>();

    public static string Quote(string name) =>
        name.Length is 0 or > 64 || name.Contains('\0') ? throw ApiException.BadRequest("That is not a name.") : $"`{name.Replace("`", "``")}`";

    public static string Quote(string database, string table) => $"{Quote(database)}.{Quote(table)}";

    public static TableQuery Rows(RowsRequest request, IReadOnlyList<ViewerColumn> columns, int limit)
    {
        // The table has a name of its own, so that a sorted column is the whole one and not the shortened one of the same name.
        List<string> fields = columns.Select(column => $"{(IsLong(column) ? $"LEFT(t.{Quote(column.Name)}, {CellSize})" : $"t.{Quote(column.Name)}")} AS {Quote(column.Name)}").ToList();
        Dictionary<int, int> lengths = [];
        for (int i = 0; i < columns.Count; i++)
        {
            if (IsLong(columns[i]))
            {
                lengths[i] = fields.Count;
                fields.Add($"{(IsBinary(columns[i]) ? "LENGTH" : "CHAR_LENGTH")}(t.{Quote(columns[i].Name)})");
            }
        }

        List<string> order = [];
        if (!string.IsNullOrEmpty(request.Sort))
        {
            order.Add($"t.{Quote(Find(columns, request.Sort).Name)}{(request.Descending ? " DESC" : "")}");
        }

        // Without the key, rows that are equal in the sorted column could show up on two pages, or on none.
        order.AddRange(columns.Where(column => column.Key == "PRI" && column.Name != request.Sort).Select(column => $"t.{Quote(column.Name)}"));

        List<(string, object?)> parameters = [];
        string sql = $"SELECT {string.Join(", ", fields)} FROM {Quote(request.Database, request.Table)} AS t{Where(request.Filters, columns, parameters)}"
                     + (order.Count == 0 ? "" : $" ORDER BY {string.Join(", ", order)}")
                     + $" LIMIT {limit} OFFSET {Math.Max(0, request.Offset)}";
        return New(sql, parameters, lengths);
    }

    public static TableQuery Count(CountRequest request, IReadOnlyList<ViewerColumn> columns)
    {
        List<(string, object?)> parameters = [];
        return New($"SELECT COUNT(*) FROM {Quote(request.Database, request.Table)} AS t{Where(request.Filters, columns, parameters)}", parameters, []);
    }

    private static TableQuery New(string sql, List<(string, object?)> parameters, Dictionary<int, int> lengths)
    {
        var query = new TableQuery { Sql = sql, LengthColumns = lengths };
        query._parameters.AddRange(parameters);
        return query;
    }

    private static string Where(List<RowFilter>? filters, IReadOnlyList<ViewerColumn> columns, List<(string, object?)> parameters)
    {
        var sql = new StringBuilder();
        foreach (RowFilter filter in filters ?? [])
        {
            ViewerColumn column = Find(columns, filter.Column);
            string field = $"t.{Quote(column.Name)}";
            sql.Append(sql.Length == 0 ? " WHERE " : " AND ");
            if (filter.Operator is EFilterOperator.IsNull or EFilterOperator.IsNotNull)
            {
                sql.Append(field).Append(filter.Operator == EFilterOperator.IsNull ? " IS NULL" : " IS NOT NULL");
                continue;
            }

            string name = $"@p{parameters.Count}";
            string value = filter.Value ?? "";
            // JSON compares as JSON, where the text of a value is only a string.
            field = column.Type == "json" ? $"CAST({field} AS CHAR)" : field;
            if (filter.Operator == EFilterOperator.Contains)
            {
                sql.Append($"{field} LIKE {name}");
                parameters.Add((name, $"%{value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%"));
            }
            else
            {
                sql.Append($"{field} {Comparisons[filter.Operator]} {name}");
                // Binary values are shown as 0x…, so they can be given like that too.
                parameters.Add((name, IsBinary(column) && HexPattern().IsMatch(value) ? Convert.FromHexString(value[2..]) : value));
            }
        }

        return sql.ToString();
    }

    private static ViewerColumn Find(IReadOnlyList<ViewerColumn> columns, string name) =>
        columns.FirstOrDefault(column => column.Name == name) ?? throw ApiException.BadRequest($"The table has no column \"{name}\".");

    private static bool IsLong(ViewerColumn column) => column.Type is "json" or "text" or "mediumtext" or "longtext" or "blob" or "mediumblob" or "longblob";

    private static bool IsBinary(ViewerColumn column) => column.Type.EndsWith("blob") || column.Type.StartsWith("binary") || column.Type.StartsWith("varbinary");
}
