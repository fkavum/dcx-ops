namespace Main.Features.Mysql.Viewer;

// Twin: dcx-ops-client/src/features/mysql/viewer/api.ts

/// <param name="MaxRows">What a request may ask for at most.</param>
/// <param name="Databases">Everything the login may see, MySQL's own databases last.</param>
public sealed record ViewerServer(string Version, string User, int PageSize, int MaxRows, int TimeoutSeconds, IReadOnlyList<ViewerDatabase> Databases);

public sealed record ViewerDatabase(string Name, bool IsSystem);

/// <param name="Rows">The server's estimate; null for a view.</param>
public sealed record ViewerTable(string Name, bool IsView, long? Rows, long Bytes, string? Engine, string? Comment);

public enum ERoutineKind
{
    Procedure,
    Function,
    Trigger,
    Event,
}

/// <param name="Info">For people: what a trigger reacts to, when an event runs.</param>
public sealed record ViewerRoutine(ERoutineKind Kind, string Name, string Info);

public sealed record ViewerObjects(IReadOnlyList<ViewerTable> Tables, IReadOnlyList<ViewerRoutine> Routines);

public sealed record ViewerColumn(
    string Name, string Type, bool Nullable, string? Default, string Extra, string Key, string? Collation, string? Comment, string? Expression);

/// <param name="Columns">With the prefix length or "DESC" where there is one.</param>
public sealed record ViewerIndex(string Name, bool Unique, string Type, IReadOnlyList<string> Columns);

public sealed record ViewerForeignKey(string Name, IReadOnlyList<string> Columns, string Table, IReadOnlyList<string> References, string OnUpdate, string OnDelete);

public sealed record ViewerStructure(
    bool IsView, IReadOnlyList<ViewerColumn> Columns, IReadOnlyList<ViewerIndex> Indexes, IReadOnlyList<ViewerForeignKey> ForeignKeys, string CreateSql);

/// <param name="Type">As MySQL names it.</param>
/// <param name="Numeric">Shown on the right.</param>
public sealed record ResultColumn(string Name, string Type, bool Numeric, bool Binary);

/// <summary>A value that is not simply its text: cut off, or binary (Text is then "0x…").</summary>
/// <param name="Length">Of the whole value, in characters, or in bytes when binary.</param>
public sealed record SpecialCell(string Text, long Length, bool Cut, bool Binary);

/// <param name="Rows">Cells: null, a string (numbers too, so that no digit is lost), or a <see cref="SpecialCell"/>.</param>
/// <param name="More">There are more rows than these.</param>
public sealed record QueryResult(IReadOnlyList<ResultColumn> Columns, IReadOnlyList<object?[]> Rows, bool More, double Milliseconds);

public enum EFilterOperator
{
    Contains,
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
    IsNull,
    IsNotNull,
}

public sealed record RowFilter(string Column, EFilterOperator Operator, string? Value = null);

public sealed record RowsRequest(
    string Database, string Table, long Offset = 0, int? Limit = null, string? Sort = null, bool Descending = false, List<RowFilter>? Filters = null);

public sealed record CountRequest(string Database, string Table, List<RowFilter>? Filters = null);

public sealed record CountResult(long Rows, double Milliseconds);

public sealed record ChecksumRequest(string Database, string Table);

/// <param name="Checksum">Null when the table cannot be read.</param>
public sealed record ChecksumResult(string? Checksum, double Milliseconds);

public sealed record SqlRequest(string? Database, string Sql, int? Limit = null);
