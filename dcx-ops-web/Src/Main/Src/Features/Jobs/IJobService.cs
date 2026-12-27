using Main.Core.Processes;
using Main.Core.Streams;

namespace Main.Features.Jobs;

/// <summary>What a feature hands over to run something that is kept in the history.</summary>
/// <param name="Kind">The feature's own label, lowercase with dashes: "script", "mysql-dump". Used for filtering.</param>
public sealed record JobRequest(string Kind, string Title)
{
    /// <summary>Project id; null for general jobs.</summary>
    public string? Project { get; init; }

    /// <summary>The programs to run. Set this or <see cref="Body"/>.</summary>
    public ProcessPipeline? Pipeline { get; init; }

    /// <summary>
    /// For jobs of several steps (dump, then upload) or with work done in C#. Returns the exit code; an exception
    /// makes the job fail with its message.
    /// </summary>
    public Func<IJobContext, CancellationToken, Task<int>>? Body { get; init; }

    /// <summary>Shown to the user and stored; default: the pipeline as text. Must not hold passwords.</summary>
    public string? CommandLine { get; init; }

    /// <summary>Jobs with the same key run one after the other (state "queued" while waiting). Null: start at once.</summary>
    public string? ConcurrencyKey { get; init; }

    /// <summary>The feature's own data, stored with the job, e.g. the screen session name or the dump file. No secrets.</summary>
    public IReadOnlyDictionary<string, string> Meta { get; init; } = new Dictionary<string, string>();
}

/// <summary>What a <see cref="JobRequest.Body"/> works with. Anything written to it lands in the job's output.</summary>
public interface IJobContext : IOutputWriter
{
    string JobId { get; }

    /// <summary>The job's own folder, .data/jobs/&lt;id&gt;, for files that belong to it.</summary>
    string Directory { get; }

    /// <summary>Prints "$ command" and runs it into the job's output. Returns the exit code, also when it is not 0.</summary>
    Task<int> RunAsync(ProcessPipeline pipeline, CancellationToken cancellationToken);

    /// <summary>Adds to or changes the stored meta while the job runs.</summary>
    void SetMeta(string key, string value);
}

/// <summary>A job as stored in job.json and returned by the API. Times are UTC.</summary>
public sealed record JobInfo(string Id, string Kind, string Title, string? Project, string CommandLine)
{
    public ERunState State { get; init; } = ERunState.Queued;

    /// <summary>Null while running, and when the job ended without one (cancelled, interrupted, exception).</summary>
    public int? ExitCode { get; init; }

    public string? Error { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? StartedAt { get; init; }
    public DateTime? EndedAt { get; init; }
    public IReadOnlyDictionary<string, string> Meta { get; init; } = new Dictionary<string, string>();
}

/// <param name="Active">True: only queued and running jobs. False: only finished ones.</param>
public sealed record JobQuery(string? Project = null, string? Kind = null, bool? Active = null, int Limit = 200);

public interface IJobService
{
    /// <summary>Returns at once; the job goes on by itself. Its id is also its stream id.</summary>
    JobInfo Start(JobRequest request);

    JobInfo? Get(string id);

    /// <summary>Newest first.</summary>
    IReadOnlyList<JobInfo> List(JobQuery? query = null);

    /// <summary>Stops the job with all its child processes and waits until it has ended. Null when there is no such job; a finished job is returned as it is.</summary>
    Task<JobInfo?> CancelAsync(string id);

    /// <summary>Waits for the end of a job and returns its final state. Throws KeyNotFoundException for an unknown id.</summary>
    Task<JobInfo> WaitAsync(string id, CancellationToken cancellationToken = default);
}
