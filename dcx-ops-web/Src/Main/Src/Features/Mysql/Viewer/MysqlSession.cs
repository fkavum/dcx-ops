using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using MySqlConnector;

namespace Main.Features.Mysql.Viewer;

/// <summary>A read-only session, for the length of one request.</summary>
public sealed class MysqlSession(MySqlConnection connection, Version version)
{
    /// <summary>Characters of one answer; what comes after that is cut to a preview. For the browser's sake.</summary>
    private const int AnswerSize = 16_000_000;

    private const int PreviewSize = 1000;

    public Version Version => version;

    /// <summary>Not everything was read, so the connection cannot be used again.</summary>
    public bool IsAbandoned { get; private set; }

    public Task UseAsync(string database) => connection.ChangeDatabaseAsync(database);

    /// <summary>Rows of the app's own questions.</summary>
    public async Task<List<T>> ListAsync<T>(string sql, Func<MySqlDataReader, T> convert, params (string Name, object? Value)[] parameters)
    {
        await using MySqlCommand command = NewCommand(sql, parameters);
        await using MySqlDataReader reader = await command.ExecuteReaderAsync();
        List<T> rows = [];
        while (await reader.ReadAsync())
        {
            rows.Add(convert(reader));
        }

        return rows;
    }

    /// <summary>One value; null when there is none, or it is NULL.</summary>
    public async Task<string?> ReadValueAsync(string sql, string? column = null, params (string Name, object? Value)[] parameters) =>
        (await ListAsync(sql, reader => (column == null ? reader.GetValue(0) : reader.GetValue(reader.GetOrdinal(column))) is var value and not DBNull
            ? Convert.ToString(value, CultureInfo.InvariantCulture)
            : null, parameters)).FirstOrDefault();

    /// <param name="maxRows">Reading stops there, also when the statement has a higher LIMIT of its own.</param>
    /// <param name="cellSize">Characters, or bytes of a binary value.</param>
    public async Task<QueryResult> QueryAsync(string sql, int maxRows, int cellSize, params (string Name, object? Value)[] parameters)
    {
        var watch = Stopwatch.StartNew();
        MySqlCommand command = NewCommand(sql, parameters);
        MySqlDataReader reader = await command.ExecuteReaderAsync();
        List<ResultColumn> columns = [];
        int[] scales = new int[reader.FieldCount];
        if (reader.FieldCount > 0)
        {
            foreach (DbColumn column in await reader.GetColumnSchemaAsync())
            {
                string type = reader.GetDataTypeName(columns.Count);
                scales[columns.Count] = column.NumericScale ?? 0;
                columns.Add(new ResultColumn(column.ColumnName, type, CellText.IsNumeric(type), CellText.IsBinary(type)));
            }
        }

        List<object?[]> rows = [];
        long size = 0;
        bool more = false;
        while (await reader.ReadAsync())
        {
            if (rows.Count == maxRows || size > AnswerSize * 2L)
            {
                more = true;
                break;
            }

            int longest = size > AnswerSize ? Math.Min(PreviewSize, cellSize) : cellSize;
            object?[] row = new object?[columns.Count];
            for (int i = 0; i < row.Length; i++)
            {
                // .NET's own decimal has 28 digits, MySQL's 65.
                object? value = reader.IsDBNull(i) ? null : columns[i].Type == "DECIMAL" ? reader.GetMySqlDecimal(i).ToString() : reader.GetValue(i);
                row[i] = value == null ? null : CellText.Of(value, columns[i], scales[i], longest);
                size += row[i] switch { string text => text.Length, SpecialCell cell => cell.Text.Length, _ => 0 } + 8;
            }

            rows.Add(row);
        }

        if (more && await reader.ReadAsync())
        {
            // Closing the reader would first read all that is left, however much that is.
            IsAbandoned = true;
        }
        else
        {
            await reader.DisposeAsync();
            await command.DisposeAsync();
        }

        return new QueryResult(columns, rows, more, Math.Round(watch.Elapsed.TotalMilliseconds, 1));
    }

    private MySqlCommand NewCommand(string sql, (string Name, object? Value)[] parameters)
    {
        MySqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }
}

/// <summary>Values as MySQL writes them, not as .NET does.</summary>
public static class CellText
{
    public static bool IsNumeric(string type) =>
        type.Contains("INT", StringComparison.Ordinal) && type != "POINT" || type is "DECIMAL" or "FLOAT" or "DOUBLE" or "YEAR" or "BIT";

    public static bool IsBinary(string type) => type.EndsWith("BLOB", StringComparison.Ordinal) || type is "BINARY" or "VARBINARY" or "GEOMETRY" or "VECTOR";

    /// <param name="scale">Digits of a fraction of a second.</param>
    public static object Of(object value, ResultColumn column, int scale, int maxSize)
    {
        if (value is byte[] bytes)
        {
            bool isCut = bytes.Length > maxSize;
            return new SpecialCell("0x" + Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, maxSize)), bytes.Length, isCut, true);
        }

        string text = value switch
        {
            string same => same,
            MySqlDateTime time => OfTime(time, column.Type == "DATE", scale),
            DateTime time => OfTime(new MySqlDateTime(time), column.Type == "DATE", scale),
            TimeSpan time => OfDuration(time, scale),
            // The shortest text that is read back as the same number, as MySQL has it.
            double number => number.ToString("R", CultureInfo.InvariantCulture),
            float number => number.ToString("R", CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
        };
        return text.Length <= maxSize ? text : Cut(text, text.Length, maxSize);
    }

    /// <summary>Not through the middle of an emoji.</summary>
    public static SpecialCell Cut(string text, long length, int maxSize)
    {
        int end = Math.Min(maxSize, text.Length);
        return new SpecialCell(end > 0 && end < text.Length && char.IsHighSurrogate(text[end - 1]) ? text[..(end - 1)] : text[..end], length, true, false);
    }

    private static string OfTime(MySqlDateTime time, bool isDate, int scale)
    {
        string date = $"{time.Year:0000}-{time.Month:00}-{time.Day:00}";
        return isDate ? date : $"{date} {time.Hour:00}:{time.Minute:00}:{time.Second:00}{Fraction(time.Microsecond, scale)}";
    }

    private static string OfDuration(TimeSpan time, int scale)
    {
        TimeSpan size = time.Duration();
        var text = new StringBuilder(time < TimeSpan.Zero ? "-" : "");
        return text.Append(CultureInfo.InvariantCulture, $"{(int)size.TotalHours:00}:{size.Minutes:00}:{size.Seconds:00}{Fraction((int)(size.Ticks % TimeSpan.TicksPerSecond / 10), scale)}").ToString();
    }

    private static string Fraction(int microseconds, int scale) => scale is < 1 or > 6 ? "" : "." + microseconds.ToString("000000", CultureInfo.InvariantCulture)[..scale];
}
