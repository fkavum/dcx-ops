using System.Text.Json.Serialization;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Scheduling;

namespace Main.Features.Status;

// Twin: dcx-ops-client/src/features/status/api.ts

public enum EStatusState
{
    /// <summary>Not checked yet, or the check could not tell.</summary>
    Unknown,
    Online,

    /// <summary>It answers, but not as it should.</summary>
    Degraded,
    Offline,

    /// <summary>Nothing to check: the config or this PC is not set up for it.</summary>
    NotConfigured,
}

public enum EStatusGroup
{
    Endpoint,
    Host,
    Database,
    Storage,
    Service,
    Tool,
}

/// <param name="Id">Stable while the names in the config stay the same.</param>
/// <param name="Target">What is checked, as text.</param>
public sealed record StatusItem(string Id, EStatusGroup Group, string Title, string Target)
{
    /// <summary>Ids of the projects it belongs to; empty for what belongs to none.</summary>
    public IReadOnlyList<string> Projects { get; init; } = [];

    /// <summary>For an endpoint.</summary>
    public string? Environment { get; init; }

    /// <summary>The environment it runs in: also of a database, which the pages do not list there, and "local" for a service. Null for what has none.</summary>
    public string? RunsIn { get; init; }

    /// <summary>For a host, and for a database on one: the name of the host.</summary>
    public string? Host { get; init; }

    /// <summary>For a database in a container on this PC: the project whose Services page can start it.</summary>
    public string? ServiceProject { get; init; }

    public const string S3Id = "s3";

    public static string EndpointId(string project, string environment, string name) => $"endpoint/{project}/{environment}/{name}";
    public static string HostId(string name) => $"host/{name}";
    public static string DatabaseId(string name) => $"mysql/{name}";
    public static string ServiceId(string project, string name) => $"service/{project}/{name}";
}

/// <param name="Message">What was found; for a failure, why and what to do.</param>
/// <param name="LatencyMs">Null when there is nothing to measure.</param>
public sealed record StatusResult(EStatusState State, string Message, long? LatencyMs = null)
{
    public int? CertificateDays { get; init; }
    public DateTime? CertificateEnds { get; init; }

    /// <summary>It works; it is only degraded because of something that will happen, a certificate that ends soon.</summary>
    [JsonIgnore]
    public bool IsWarning { get; init; }

    /// <summary>It is being started right now: neither a failure nor a success.</summary>
    [JsonIgnore]
    public bool IsStarting { get; init; }

    /// <summary>Which of the known ones it is, for a host or a database; null when it works, or the reason is another one.</summary>
    public EProblem? Problem { get; init; }

    public DateTime CheckedAt { get; init; } = DateTime.UtcNow;

    /// <summary>How long automatic checks leave it alone. A check the user asks for always runs.</summary>
    [JsonIgnore]
    public TimeSpan? AutomaticPause { get; init; }
}

/// <param name="Result">Null until the first check has finished.</param>
public sealed record StatusEntry(StatusItem Item, bool Checking, StatusResult? Result);

/// <param name="Ids">Only these items; null = all.</param>
/// <param name="Project">Only what belongs to this project.</param>
/// <param name="MaxAgeSeconds">Set by the automatic checks: leave out what was checked more recently than this.</param>
/// <param name="FromPage">An open page asks by itself. Only for what concerns this PC and costs nothing, and for what nothing is known about yet, e.g. a
/// database that was just added: the rest is up to the rounds in the background.</param>
public sealed record CheckRequest(IReadOnlyList<string>? Ids = null, string? Project = null, int? MaxAgeSeconds = null, bool FromPage = false);

/// <summary>One question that is asked at once, with an answer for each of its items, in the same order.</summary>
/// <param name="IsLocal">Costs nothing and leaves this PC alone, so it may run more often than asked for.</param>
public sealed record StatusCheck(IReadOnlyList<StatusItem> Items, Func<CancellationToken, Task<IReadOnlyList<StatusResult>>> Run, bool IsLocal = false)
{
    public static StatusCheck For(StatusItem item, Func<CancellationToken, Task<StatusResult>> run, bool isLocal = false) =>
        new([item], async cancellationToken => [await run(cancellationToken)], isLocal);
}

// ---- the checks in the background

/// <param name="Schedule">Changed with <see cref="RoundsRequest"/>, or by hand in "statusChecks" of the config.</param>
/// <param name="IsOff">This instance does nothing by itself (DCX_OPS_BACKGROUND=off).</param>
/// <param name="NextRound">Null while paused.</param>
public sealed record StatusRounds(ScheduleConfig Schedule, string ScheduleText, bool Paused, bool IsOff, bool Running, DateTime? NextRound, TaskRun? LastRound);

/// <param name="Schedule">Null: not changed.</param>
/// <param name="Paused">Null: not changed.</param>
public sealed record RoundsRequest(ScheduleConfig? Schedule = null, bool? Paused = null);
