namespace Main.Features.Services;

public enum EServiceState
{
    Stopped,

    /// <summary>A job of the app is building it or waits for what it needs, or Docker keeps restarting it.</summary>
    Starting,
    Running,
}

public enum EServiceOrigin
{
    Docker,

    /// <summary>Run from source by a job of the app: ends with the app.</summary>
    Source,

    /// <summary>A process the app did not start, e.g. run-manual in a terminal window.</summary>
    Outside,
}

public enum EStartMode
{
    Docker,
    Manual,
}

public sealed record PortStatus(int Port, bool Listening);

public sealed record ServiceStatus(string Name, EServiceState State, EServiceOrigin? Origin)
{
    /// <summary>Docker's own words ("Up 2 weeks (healthy)"), or who else holds the port.</summary>
    public string? Detail { get; init; }

    public string? Container { get; init; }
    public IReadOnlyList<PortStatus> Ports { get; init; } = [];

    /// <summary>The job that runs it or follows it.</summary>
    public string? JobId { get; init; }

    /// <summary>Names of the other projects that use the same container.</summary>
    public IReadOnlyList<string> SharedWith { get; init; } = [];
}

/// <param name="DockerError">Set when Docker does not answer; states then come from the ports alone.</param>
public sealed record ProjectStatus(string? DockerError, IReadOnlyList<ServiceStatus> Services);

/// <param name="Service">Only this one (and what it needs); null = the whole project.</param>
/// <param name="Args">Values for the args of the run script, by name; the ones left out get their default.</param>
/// <param name="OwnTerminal">Open the launcher's terminal windows, as when the script is run by hand.</param>
public sealed record StartRequest(EStartMode Mode, string? Service = null, Dictionary<string, string>? Args = null, bool OwnTerminal = false);

public sealed record StopRequest(string? Service = null, Dictionary<string, string>? Args = null);
