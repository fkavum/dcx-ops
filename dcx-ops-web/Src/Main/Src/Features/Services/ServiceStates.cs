using System.Text.RegularExpressions;
using Main.Core.Config;

namespace Main.Features.Services;

public sealed record ContainerInfo(string Name, string State, string Status, IReadOnlySet<int> PublishedPorts);

/// <summary>What the app itself runs for a service.</summary>
public sealed record ServiceJob(string JobId, EServiceRuntime? RunsIn);

/// <summary>Works out the state of a service from what Docker, the ports and the app's own jobs say.</summary>
public static partial class ServiceStates
{
    public const string DockerPsFormat = "{{.Names}}\t{{.State}}\t{{.Status}}\t{{.Ports}}";

    /// <summary>Output of docker ps -a with <see cref="DockerPsFormat"/>.</summary>
    public static Dictionary<string, ContainerInfo> ParseDockerPs(string text)
    {
        var containers = new Dictionary<string, ContainerInfo>();
        foreach (string[] columns in text.Split('\n').Select(line => line.TrimEnd('\r').Split('\t')).Where(columns => columns.Length == 4))
        {
            var ports = new HashSet<int>();
            foreach (Match match in PublishedPort().Matches(columns[3]))
            {
                int from = int.Parse(match.Groups[1].Value);
                int to = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : from;
                ports.UnionWith(Enumerable.Range(from, to - from + 1));
            }

            containers[columns[0]] = new ContainerInfo(columns[0], columns[1], columns[2], ports);
        }

        return containers;
    }

    public static ServiceStatus Get(
        ServiceConfig service, IReadOnlyDictionary<string, ContainerInfo> containers, IReadOnlySet<int> listening, ServiceJob? job)
    {
        ServiceEnvironmentConfig here = service.Local;
        ContainerInfo? container = string.IsNullOrEmpty(here.Container) ? null : containers.GetValueOrDefault(here.Container);
        var status = new ServiceStatus(service.Name, EServiceState.Stopped, null)
        {
            Container = string.IsNullOrEmpty(here.Container) ? null : here.Container,
            Detail = container?.Status,
            Ports = here.Ports.Select(port => new PortStatus(port, listening.Contains(port))).ToList(),
            JobId = job?.JobId,
        };

        switch (container?.State)
        {
            case "running":
                return status with { State = EServiceState.Running, Origin = EServiceOrigin.Docker };
            case "restarting":
                return status with { State = EServiceState.Starting, Origin = EServiceOrigin.Docker };
        }

        List<int> taken = here.Ports.Where(listening.Contains).ToList();
        ContainerInfo? other = containers.Values.FirstOrDefault(item => item.State == "running" && taken.Any(item.PublishedPorts.Contains));
        if (other != null)
        {
            return status with { Detail = $"port in use by container {other.Name}" };
        }

        if (taken.Count > 0)
        {
            return job?.RunsIn == EServiceRuntime.Process
                ? status with { State = EServiceState.Running, Origin = EServiceOrigin.Process, Detail = null }
                : status with { State = EServiceState.Running, Origin = EServiceOrigin.Outside, Detail = "started outside DCX Ops" };
        }

        if (job == null)
        {
            return status;
        }

        // Without a container and a port there is nothing to wait for: it runs as long as its process does.
        return container == null && here.Ports.Count == 0 && string.IsNullOrEmpty(here.Container) && job.RunsIn == EServiceRuntime.Process
            ? status with { State = EServiceState.Running, Origin = EServiceOrigin.Process }
            : status with { State = EServiceState.Starting, Detail = null };
    }

    // 0.0.0.0:9001-9002->9001-9002/tcp
    [GeneratedRegex(@":(\d+)(?:-(\d+))?->")]
    private static partial Regex PublishedPort();
}
