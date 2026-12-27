using Main.Core.Processes;

namespace Main.Core.Streams;

/// <summary>A live stream that is not a job: nothing is stored, and it stops when nobody watches.</summary>
public sealed record TailRequest(string Title, string? Project = null)
{
    /// <summary>What to run, e.g. docker logs -f. Set this or <see cref="Body"/>.</summary>
    public ProcessPipeline? Pipeline { get; init; }

    /// <summary>For a source that is not a program, e.g. following a file in C#. Returns an exit code.</summary>
    public Func<IOutputWriter, CancellationToken, Task<int>>? Body { get; init; }

    /// <summary>Shown to the user; default: the pipeline as text.</summary>
    public string? CommandLine { get; init; }
}

public sealed record TailInfo(string Id, string Title, string? Project, string CommandLine, ERunState State, int? ExitCode, string? Error, DateTime StartedAt);

public interface ITailService
{
    /// <summary>
    /// Starts at once. Return the id to the client, which opens a terminal pane with it. The tail is stopped and
    /// forgotten 30 seconds after its last viewer has left (or if none came).
    /// </summary>
    TailInfo Start(TailRequest request);

    IReadOnlyList<TailInfo> List();

    /// <summary>False when there is no such tail.</summary>
    Task<bool> StopAsync(string id);
}
