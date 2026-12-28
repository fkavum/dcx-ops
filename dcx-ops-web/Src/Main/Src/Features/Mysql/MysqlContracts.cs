using System.Text.Json.Serialization;
using Main.Core.Config;

namespace Main.Features.Mysql;

/// <param name="Where">Where the tools run and what they talk to, for people.</param>
/// <param name="Problem">Why it cannot be used from this PC, with what to do; null when nothing is known to be wrong.</param>
public sealed record TargetInfo(
    string Name, EMysqlMode Mode, string Where, bool Remote, string Database, bool Protected, IReadOnlyList<string> Projects, string? Problem)
{
    /// <summary>The group it is shown in: "local", "dev", "prod", …</summary>
    public string Environment { get; init; } = "";

    public EEnvironmentKind EnvironmentKind { get; init; }

    /// <summary>First folder of its dumps.</summary>
    public string Server { get; init; } = "";

    /// <summary>The same for the viewer, which needs less than a dump does.</summary>
    public string? BrowseProblem { get; init; }
}

/// <param name="Tables">Views included.</param>
public sealed record DatabaseInfo(string Name, string Charset, string Collation, int Tables, int Routines, long Bytes)
{
    [JsonIgnore] public bool IsEmpty => Tables == 0 && Routines == 0;
}

public sealed record ServerInfo(string Version, IReadOnlyList<DatabaseInfo> Databases);

/// <param name="Rows">The server's estimate.</param>
public sealed record TableInfo(string Name, bool IsView, long Rows, long Bytes);

/// <param name="Database">Null: the one in the config.</param>
/// <param name="Tables">Null or empty: the whole database, with routines and events.</param>
public sealed record DumpRequest(string Target, string? Database = null, List<string>? Tables = null, bool SchemaOnly = false, bool Upload = false);

public enum EDumpSource
{
    Local,
    S3,
}

/// <param name="Confirm">The database name as typed by the user.</param>
/// <param name="DumpFirst">Save the destination before touching it. Without effect when it is empty.</param>
/// <param name="Clean">Drop the destination database first. Otherwise only tables that are in the dump are replaced.</param>
public sealed record RestoreRequest(
    EDumpSource Source, string File, string Target, string Database, string Confirm, bool DumpFirst = true, bool Clean = false);

public sealed record DumpFileRequest(string File);

/// <summary>Written next to a dump, "&lt;dump&gt;.json". A dump without one can still be restored.</summary>
public sealed record DumpDetails(string Target, string Database, string ServerVersion, DateTime TakenAt, double Seconds)
{
    /// <summary>The server as in the file's path, the environment, and where that was, for people.</summary>
    public string Server { get; init; } = "";
    public string Environment { get; init; } = "";
    public string Where { get; init; } = "";

    /// <summary>Of the compressed file.</summary>
    public long Size { get; init; }

    public long SqlSize { get; init; }
    public string Sha256 { get; init; } = "";
    public string Charset { get; init; } = "";
    public string Collation { get; init; } = "";
    public bool SchemaOnly { get; init; }

    /// <summary>Only some tables of the database, without its routines and events.</summary>
    public bool Partial { get; init; }

    /// <summary>Taken by a restore, of what it was about to overwrite.</summary>
    public bool BeforeRestore { get; init; }

    /// <summary>Made by the schedule of the target. Only such a dump is ever removed by itself.</summary>
    public bool Scheduled { get; init; }

    /// <summary>Tables and views that the database had on the server, counted for a scheduled dump: all of them are in it.</summary>
    public int? TablesAtSource { get; init; }

    public IReadOnlyList<string> Tables { get; init; } = [];
    public IReadOnlyList<string> Views { get; init; } = [];
}

/// <param name="File">Path below the dumps folder, with "/", see <see cref="MysqlNames.DumpName"/>. The same name is used in the bucket.</param>
/// <param name="TakenAt">From the details, else the file's date.</param>
public sealed record LocalDump(string File, string Database, long Size, DateTime TakenAt, DumpDetails? Details)
{
    public DumpOrigin? Origin { get; init; }
}

public sealed record BucketDump(string File, string Database, long Size, DateTime UploadedAt)
{
    public DumpOrigin? Origin { get; init; }
}

/// <summary>Where a dump came from, as far as its details and its name tell.</summary>
/// <param name="Target">The target of the present config that stands for that place; null when there is none.</param>
public sealed record DumpOrigin(string? Target, string? Server, string? Environment);
