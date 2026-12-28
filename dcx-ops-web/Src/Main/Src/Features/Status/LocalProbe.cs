using System.Diagnostics;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Services;
using Main.Features.Ssh;

namespace Main.Features.Status;

/// <summary>This PC: Docker, the programs the app needs, and the projects' services as the Services feature sees them.</summary>
public sealed class LocalProbe(IConfigStore configStore, IToolResolver tools, IEnumerable<ToolDefinition> definitions, IProcessRunner runner, ServiceManager services)
{
    /// <summary>Last registration wins, as in the resolver.</summary>
    public IReadOnlyList<ToolDefinition> Tools { get; } = definitions.GroupBy(tool => tool.Name).Select(group => group.Last()).ToList();

    public async Task<StatusResult> CheckDockerAsync(CancellationToken cancellationToken)
    {
        if (tools.Find("docker") == null)
        {
            return new StatusResult(EStatusState.NotConfigured, "Docker is not installed.");
        }

        var watch = Stopwatch.StartNew();
        CapturedResult result = await runner.CaptureAsync(
            new ProcessSpec("docker", "version", "--format", "{{.Server.Version}}"), TimeSpan.FromSeconds(6), cancellationToken);
        return result.Succeeded
            ? new StatusResult(EStatusState.Online, $"Running, version {result.StdOut.Trim()}.", watch.ElapsedMilliseconds)
            : new StatusResult(EStatusState.Offline, result.TimedOut ? "Docker does not answer." : SshFailure.LastLine(result.StdErr) ?? "Docker is not running.");
    }

    public async Task<IReadOnlyList<StatusResult>> CheckToolsAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, ToolInfo> found = (await tools.DescribeAllAsync(cancellationToken)).ToDictionary(tool => tool.Name);
        bool needsMysql = configStore.Config.MysqlTargets.Any(target => target.Mode == EMysqlMode.Direct && configStore.Config.IsLocalHost(target.Host));
        return Tools.Select(tool => Classify(found[tool.Name], needsMysql)).ToList();
    }

    public async Task<IReadOnlyList<StatusResult>> CheckServicesAsync(ProjectConfig project, CancellationToken cancellationToken)
    {
        ProjectStatus status = await services.GetStatusAsync(project.Id, cancellationToken);
        return status.Services.Select(service => Classify(service, status.DockerError)).ToList();
    }

    public static StatusResult Classify(ToolInfo tool, bool needsMysql) => tool switch
    {
        { Found: true } => new StatusResult(EStatusState.Online, tool.Version ?? tool.Path ?? "Found."),
        { Name: "mysql" or "mysqldump" } when !needsMysql => new StatusResult(EStatusState.NotConfigured, "Not installed. No database in the config needs it."),
        _ => new StatusResult(EStatusState.Offline, $"Not found. {tool.InstallHint}"),
    };

    public static StatusResult Classify(ServiceStatus service, string? dockerError)
    {
        List<int> closed = service.Ports.Where(port => !port.Listening).Select(port => port.Port).ToList();
        return service.State switch
        {
            // With a detail it is Docker that starts it again and again.
            EServiceState.Starting => new StatusResult(EStatusState.Degraded, $"Starting. {service.Detail}".Trim()) { IsStarting = service.Detail == null },
            EServiceState.Stopped when service.Container != null && dockerError != null => new StatusResult(EStatusState.Offline, $"Its container cannot run: {dockerError}") { Problem = EProblem.Docker },
            EServiceState.Stopped when service.Container == null && service.Ports.Count == 0 =>
                new StatusResult(EStatusState.NotConfigured, "Not started here. It has neither a container nor a port, so one started elsewhere cannot be seen."),
            EServiceState.Stopped => new StatusResult(EStatusState.Offline, service.Detail == null ? "Stopped." : $"Stopped ({service.Detail})."),
            _ when service.Detail?.Contains("(unhealthy)") == true => new StatusResult(EStatusState.Degraded, $"In Docker: {service.Detail}."),
            _ when closed.Count > 0 => new StatusResult(EStatusState.Degraded, $"Running, but nothing listens on port {string.Join(", ", closed)}."),
            _ => new StatusResult(EStatusState.Online, service.Origin switch
            {
                EServiceOrigin.Docker => $"In Docker: {service.Detail}.",
                EServiceOrigin.Process => "Run by DCX Ops.",
                _ => "Started outside DCX Ops.",
            }),
        };
    }
}
