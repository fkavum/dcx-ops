using Main.Core.Streams;

namespace Main.Core.Processes;

public sealed record CapturedResult(int ExitCode, string StdOut, string StdErr, bool TimedOut)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut;
}

public interface IProcessRunner
{
    /// <summary>
    /// Runs to the end and returns the exit code: 0, or that of the last stage that failed (bash "pipefail").
    /// Cancelling stops every stage with all its child processes, then throws <see cref="OperationCanceledException"/>.
    /// Features normally do not call this directly but start a job or a tail.
    /// </summary>
    Task<int> RunAsync(ProcessPipeline pipeline, IOutputWriter output, CancellationToken cancellationToken);

    /// <summary>The same with the error output by itself, for a program whose lines are read and not only shown.</summary>
    Task<int> RunAsync(ProcessPipeline pipeline, IOutputWriter output, IOutputWriter errors, CancellationToken cancellationToken);

    /// <summary>For short questions whose answer the code needs ("docker ps", "ssh host screen -ls"). A timeout is a result, not an exception.</summary>
    Task<CapturedResult> CaptureAsync(ProcessSpec spec, TimeSpan timeout, CancellationToken cancellationToken = default);

    /// <summary>For a program the code talks to through its input and output. Neither a job nor a tail: whoever opens it closes it.</summary>
    IOpenProgram Open(ProcessSpec spec);
}

/// <summary>Disposing closes the input and gives the program a moment to end by itself before it is stopped.</summary>
public interface IOpenProgram : IAsyncDisposable
{
    Stream Input { get; }
    Stream Output { get; }

    /// <summary>What it wrote to its error output so far.</summary>
    string ErrorText { get; }

    /// <summary>Waits for the end; null when it still runs after this time.</summary>
    Task<int?> WaitAsync(TimeSpan time);
}
