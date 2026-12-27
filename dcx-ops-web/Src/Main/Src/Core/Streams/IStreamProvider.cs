namespace Main.Core.Streams;

/// <summary>State of a job or a tail.</summary>
public enum ERunState
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled,

    /// <summary>The app stopped or died while it was running.</summary>
    Interrupted,
}

public static class RunStateExtensions
{
    public static bool IsFinished(this ERunState state) => state is not (ERunState.Queued or ERunState.Running);
}

/// <summary>What the terminal pane needs to know besides the output itself.</summary>
public sealed record StreamStatus(string Id, string Kind, string Title, string CommandLine, ERunState State, int? ExitCode, string? Error);

/// <summary>Makes ids available on the stream WebSocket. Jobs and tails are the two providers; features do not need their own.</summary>
public interface IStreamProvider
{
    /// <summary>Null when the id is not one of this provider's.</summary>
    IStreamHandle? Open(string id);
}

/// <summary>One viewer. Disposed when it leaves.</summary>
public interface IStreamHandle : IDisposable
{
    OutputLog Output { get; }

    /// <summary>The status now; the final one once the output has ended.</summary>
    StreamStatus Status { get; }
}
