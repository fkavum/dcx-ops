using System.Diagnostics;
using Main.Core.Common;
using Main.Core.Config;
using MySqlConnector;

namespace Main.Features.Mysql.Viewer;

/// <summary>What the viewer asks a server. Nothing here is a job, and nothing is stored.</summary>
public sealed class ViewerService(IConfigStore configStore, MysqlInspector inspector, MysqlSessions sessions)
{
    /// <summary>For the app's own questions, whose length the database decides (tables, columns).</summary>
    private const int OwnMaxRows = 1_000_000;

    /// <summary>Counting and checksums read a whole table, and only when somebody asks for it.</summary>
    private const int SlowFactor = 4;

    private const int SqlCellSize = 1_000_000;

    private DatabaseViewerConfig Settings => configStore.Config.DatabaseViewer;
    private int MaxRows => Math.Max(1, Settings.MaxRows);
    private int PageSize => Math.Clamp(Settings.PageSize, 1, MaxRows);
    private TimeSpan Time => TimeSpan.FromSeconds(Math.Max(1, Settings.TimeoutSeconds));

    public Task<ViewerServer> GetServerAsync(string target, CancellationToken cancellationToken) => ReadAsync(target, null, async session =>
    {
        string version = await session.ReadValueAsync("SELECT VERSION()") ?? "";
        string user = await session.ReadValueAsync("SELECT CURRENT_USER()") ?? "";
        List<string> names = await session.ListAsync("SELECT schema_name FROM information_schema.schemata", reader => reader.GetString(0));
        return new ViewerServer(version, user, PageSize, MaxRows, (int)Time.TotalSeconds,
            names.Select(name => new ViewerDatabase(name, MysqlNames.IsSystem(name)))
                .OrderBy(database => database.IsSystem).ThenBy(database => database.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }, cancellationToken);

    public Task<ViewerObjects> GetObjectsAsync(string target, string database, CancellationToken cancellationToken) => ReadAsync(target, null, async session =>
    {
        (string, object?) schema = ("@db", database);
        List<ViewerTable> tables = await session.ListAsync(
            """
            SELECT table_name, table_type, table_rows, IFNULL(data_length, 0) + IFNULL(index_length, 0), engine, table_comment
            FROM information_schema.tables WHERE table_schema = @db
            """,
            reader => new ViewerTable(reader.GetString(0), reader.GetString(1).Contains("VIEW"), Number(reader, 2), Number(reader, 3) ?? 0, Text(reader, 4),
                Text(reader, 5) is { Length: > 0 } comment and not "VIEW" ? comment : null), schema);
        List<ViewerRoutine> routines = await session.ListAsync(
            """
            SELECT routine_type, routine_name, IFNULL(dtd_identifier, '') FROM information_schema.routines WHERE routine_schema = @db
            UNION ALL SELECT 'TRIGGER', trigger_name, CONCAT(action_timing, ' ', event_manipulation, ' on ', event_object_table) FROM information_schema.triggers WHERE trigger_schema = @db
            UNION ALL SELECT 'EVENT', event_name, CONCAT(IFNULL(CONCAT('every ', interval_value, ' ', interval_field), CONCAT('at ', execute_at)), ', ', status) FROM information_schema.events WHERE event_schema = @db
            """,
            reader => new ViewerRoutine(Enum.Parse<ERoutineKind>(reader.GetString(0), ignoreCase: true), reader.GetString(1), Text(reader, 2) ?? ""), schema);
        return new ViewerObjects(
            tables.OrderBy(table => table.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            routines.OrderBy(routine => routine.Kind).ThenBy(routine => routine.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }, cancellationToken);

    public Task<ViewerStructure> GetStructureAsync(string target, string database, string table, CancellationToken cancellationToken) => ReadAsync(target, null, async session =>
    {
        IReadOnlyList<ViewerColumn> columns = await GetColumnsAsync(session, database, table);
        (string, object?)[] names = [("@db", database), ("@table", table)];
        var indexes = await session.ListAsync(
            """
            SELECT index_name, non_unique, index_type, column_name, sub_part, collation
            FROM information_schema.statistics WHERE table_schema = @db AND table_name = @table ORDER BY index_name <> 'PRIMARY', index_name, seq_in_index
            """,
            reader => (Name: reader.GetString(0), Unique: Number(reader, 1) == 0, Type: reader.GetString(2),
                // No column name: an index on an expression.
                Column: (Text(reader, 3) ?? "(expression)") + (Number(reader, 4) is { } length ? $"({length})" : "") + (Text(reader, 5) == "D" ? " DESC" : "")), names);
        var keys = await session.ListAsync(
            """
            SELECT k.constraint_name, k.column_name, k.referenced_table_schema, k.referenced_table_name, k.referenced_column_name, r.update_rule, r.delete_rule
            FROM information_schema.key_column_usage k
            JOIN information_schema.referential_constraints r ON r.constraint_schema = k.constraint_schema AND r.constraint_name = k.constraint_name AND r.table_name = k.table_name
            WHERE k.table_schema = @db AND k.table_name = @table AND k.referenced_table_name IS NOT NULL ORDER BY k.constraint_name, k.ordinal_position
            """,
            reader => (Name: reader.GetString(0), Column: reader.GetString(1),
                Table: reader.GetString(2) == database ? reader.GetString(3) : $"{reader.GetString(2)}.{reader.GetString(3)}", Reference: reader.GetString(4),
                OnUpdate: reader.GetString(5), OnDelete: reader.GetString(6)), names);
        bool isView = (await session.ReadValueAsync("SELECT table_type FROM information_schema.tables WHERE table_schema = @db AND table_name = @table", null, names))?.Contains("VIEW") == true;
        string create = await session.ReadValueAsync($"SHOW CREATE TABLE {TableQuery.Quote(database, table)}", isView ? "Create View" : "Create Table") ?? "";
        return new ViewerStructure(isView, columns,
            indexes.GroupBy(index => index.Name).Select(group => new ViewerIndex(group.Key, group.First().Unique, group.First().Type, group.Select(item => item.Column).ToList())).ToList(),
            keys.GroupBy(key => key.Name).Select(group => new ViewerForeignKey(group.Key, group.Select(item => item.Column).ToList(), group.First().Table,
                group.Select(item => item.Reference).ToList(), group.First().OnUpdate, group.First().OnDelete)).ToList(),
            create);
    }, cancellationToken);

    public Task<string> GetRoutineAsync(string target, string database, ERoutineKind kind, string name, CancellationToken cancellationToken) => ReadAsync(target, null, async session =>
    {
        string column = kind == ERoutineKind.Trigger ? "SQL Original Statement" : $"Create {kind}";
        return await session.ReadValueAsync($"SHOW CREATE {kind.ToString().ToUpperInvariant()} {TableQuery.Quote(database, name)}", column)
               ?? throw ApiException.NotFound($"The login may not see the text of {name}.");
    }, cancellationToken);

    public Task<QueryResult> GetRowsAsync(string target, RowsRequest request, CancellationToken cancellationToken) => ReadAsync(target, null, async session =>
    {
        IReadOnlyList<ViewerColumn> columns = await GetColumnsAsync(session, request.Database, request.Table);
        int limit = LimitOf(request.Limit);
        TableQuery query = TableQuery.Rows(request, columns, limit + 1); // one more, to know whether there is a next page
        QueryResult result = await session.QueryAsync(query.Sql, limit, TableQuery.CellSize, [..query.Parameters]);
        foreach (object?[] row in result.Rows)
        {
            foreach ((int column, int lengthColumn) in query.LengthColumns)
            {
                long length = row[lengthColumn] is string text ? long.Parse(text) : 0;
                row[column] = row[column] switch
                {
                    string value when length > TableQuery.CellSize => new SpecialCell(value, length, true, false),
                    SpecialCell cell => cell with { Length = length, Cut = cell.Cut || (cell.Binary && length > TableQuery.CellSize) },
                    var same => same,
                };
            }
        }

        // LEFT(…) has a type of its own; the table's is the one to show.
        return result with { Columns = columns.Select((column, i) => result.Columns[i] with { Type = column.Type }).ToList(), Rows = result.Rows.Select(row => row[..columns.Count]).ToList() };
    }, cancellationToken);

    public Task<CountResult> CountAsync(string target, CountRequest request, CancellationToken cancellationToken) => ReadAsync(target, Time * SlowFactor, async session =>
    {
        TableQuery query = TableQuery.Count(request, await GetColumnsAsync(session, request.Database, request.Table));
        var watch = Stopwatch.StartNew();
        string? rows = await session.ReadValueAsync(query.Sql, null, [..query.Parameters]);
        return new CountResult(long.Parse(rows!), Math.Round(watch.Elapsed.TotalMilliseconds, 1));
    }, cancellationToken);

    public Task<ChecksumResult> ChecksumAsync(string target, ChecksumRequest request, CancellationToken cancellationToken) => ReadAsync(target, Time * SlowFactor, async session =>
    {
        var watch = Stopwatch.StartNew();
        string? checksum = await session.ReadValueAsync($"CHECKSUM TABLE {TableQuery.Quote(request.Database, request.Table)}", "Checksum");
        return new ChecksumResult(checksum, Math.Round(watch.Elapsed.TotalMilliseconds, 1));
    }, cancellationToken);

    /// <summary>A statement the user wrote.</summary>
    public Task<QueryResult> RunSqlAsync(string target, SqlRequest request, CancellationToken cancellationToken)
    {
        string sql = SqlGuard.Check(request.Sql);
        int limit = LimitOf(request.Limit);
        return sessions.ReadAsync(inspector.Get(target), new SessionLimits(Time, limit + 1), async session =>
        {
            if (!string.IsNullOrEmpty(request.Database))
            {
                await session.UseAsync(request.Database);
            }

            return await session.QueryAsync(sql, limit, SqlCellSize);
        }, cancellationToken);
    }

    private int LimitOf(int? asked) => Math.Clamp(asked ?? PageSize, 1, MaxRows);

    private Task<T> ReadAsync<T>(string target, TimeSpan? time, Func<MysqlSession, Task<T>> read, CancellationToken cancellationToken) =>
        sessions.ReadAsync(inspector.Get(target), new SessionLimits(time ?? Time, OwnMaxRows), read, cancellationToken);

    private static async Task<IReadOnlyList<ViewerColumn>> GetColumnsAsync(MysqlSession session, string database, string table)
    {
        List<ViewerColumn> columns = await session.ListAsync(
            """
            SELECT column_name, column_type, is_nullable, column_default, extra, column_key, collation_name, column_comment, generation_expression
            FROM information_schema.columns WHERE table_schema = @db AND table_name = @table ORDER BY ordinal_position
            """,
            reader => new ViewerColumn(reader.GetString(0), reader.GetString(1), reader.GetString(2) == "YES", Text(reader, 3), Text(reader, 4) ?? "", Text(reader, 5) ?? "",
                Text(reader, 6), Text(reader, 7) is { Length: > 0 } comment ? comment : null, Text(reader, 8) is { Length: > 0 } expression ? expression : null),
            ("@db", database), ("@table", table));
        return columns.Count > 0 ? columns : throw ApiException.NotFound($"There is no table {database}.{table} here.");
    }

    // Some of these columns are text in one version of MySQL and binary in another.
    private static string? Text(MySqlDataReader reader, int column) => reader.IsDBNull(column) ? null
        : reader.GetValue(column) is byte[] bytes ? System.Text.Encoding.UTF8.GetString(bytes) : Convert.ToString(reader.GetValue(column), System.Globalization.CultureInfo.InvariantCulture);

    private static long? Number(MySqlDataReader reader, int column) => reader.IsDBNull(column) ? null : Convert.ToInt64(reader.GetValue(column));
}
