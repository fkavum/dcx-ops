using System.Text.Json.Nodes;

namespace Main.Features.Services;

// Twin: dcx-ops-client/src/features/services/api.ts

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

    /// <summary>Run by a job of the app: ends with the app.</summary>
    Process,

    /// <summary>A process the app did not start, e.g. in a terminal window.</summary>
    Outside,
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

    /// <summary>Ids of the modes it can be started in by itself.</summary>
    public IReadOnlyList<string> Modes { get; init; } = [];

    /// <summary>It can be stopped by itself although it was started outside the app.</summary>
    public bool CanStopOutside { get; init; }
}

/// <param name="DockerError">Set when Docker does not answer; states then come from the ports alone.</param>
public sealed record ProjectStatus(string? DockerError, IReadOnlyList<ServiceStatus> Services);

/// <param name="Mode">Id of a mode of the project.</param>
/// <param name="Service">Only this one (and what it needs); null = the whole project.</param>
/// <param name="Args">Values for the arguments of the mode's script, by name; the ones left out get their default.</param>
/// <param name="OwnTerminal">Let the script open its terminal windows, as when it is run by hand.</param>
public sealed record StartRequest(string Mode, string? Service = null, Dictionary<string, string>? Args = null, bool OwnTerminal = false);

public sealed record StopRequest(string? Service = null, Dictionary<string, string>? Args = null);

/// <summary>What start or stop would run.</summary>
/// <param name="Stop">Otherwise start.</param>
/// <param name="Project">Fields of the project that are not saved, over the stored ones: {"stop": …}.</param>
/// <param name="Services">The same by the name of a service: {"web": {"start": […]}}.</param>
/// <param name="Modes">The same by the id of a mode.</param>
public sealed record PreviewRequest(
    bool Stop = false, string? Mode = null, string? Service = null, Dictionary<string, string>? Args = null, bool OwnTerminal = false,
    JsonObject? Project = null, Dictionary<string, JsonObject>? Services = null, Dictionary<string, JsonObject>? Modes = null);

/// <param name="Service">Null for what concerns the whole project.</param>
/// <param name="Note">What a command line cannot say.</param>
public sealed record PreviewStep(string? Service, string CommandLine, string WorkingDirectory, string? Note = null);

/// <param name="Problem">Why it cannot run like this; there are no steps then.</param>
public sealed record ServicePreview(IReadOnlyList<PreviewStep> Steps, string? Problem);
