using Main.Core.Config;
using Main.Features.Mysql;
using Main.Features.S3;

namespace Main.Features.Status;

/// <summary>Everything in the config that can be checked, in the order it is shown.</summary>
public sealed class StatusCatalog(IConfigStore configStore, SshProbe ssh, MysqlProbe mysql, LocalProbe local, MysqlInspector inspector)
{
    public IReadOnlyList<StatusCheck> GetChecks()
    {
        AppConfig config = configStore.Config;
        return
        [
            ..config.Projects.SelectMany(GetEndpoints),
            ..config.Hosts.Where(host => host.Kind != EHostKind.Local).Select(host => GetHost(config, host)),
            ..config.MysqlTargets.Select(target => GetDatabase(config, target)),
            StatusCheck.For(
                new StatusItem(StatusItem.S3Id, EStatusGroup.Storage, "S3", config.S3 == null ? "" : $"{config.S3.Endpoint} · bucket {config.S3.Bucket}")
                {
                    // It keeps the dumps, so it belongs to whoever has a database.
                    Projects = config.S3 == null ? [] : config.Projects.Where(project => project.Databases.Count > 0).Select(project => project.Id).ToList(),
                },
                cancellationToken => S3Probe.CheckAsync(config.S3, cancellationToken)),
            ..config.Projects.Where(project => project.Services.Count > 0).Select(GetServices),
            StatusCheck.For(new StatusItem("docker", EStatusGroup.Tool, "Docker", "the daemon on this PC"), local.CheckDockerAsync, isLocal: true),
            new StatusCheck(
                local.Tools.Select(tool => new StatusItem($"tool/{tool.Name}", EStatusGroup.Tool, tool.Name, tool.Purpose)).ToList(),
                local.CheckToolsAsync, IsLocal: true),
        ];
    }

    private static IEnumerable<StatusCheck> GetEndpoints(ProjectConfig project) =>
        from environment in project.Environments
        from endpoint in environment.Endpoints
        select StatusCheck.For(
            new StatusItem(StatusItem.EndpointId(project.Id, environment.Name, endpoint.Name), EStatusGroup.Endpoint, endpoint.Name, NetworkProbe.Describe(endpoint))
            {
                Projects = [project.Id],
                Environment = environment.Name,
                RunsIn = environment.Name,
            },
            cancellationToken => environment.Deployed
                ? NetworkProbe.CheckAsync(endpoint, cancellationToken)
                : Task.FromResult(new StatusResult(EStatusState.NotConfigured, "Not deployed yet, says the config (\"deployed\": false).")));

    private StatusCheck GetHost(AppConfig config, HostConfig host) => StatusCheck.For(
        new StatusItem(StatusItem.HostId(host.Name), EStatusGroup.Host, host.Name, $"ssh {host.User}@{host.Address}:{host.Port}")
        {
            Projects = config.Projects.Where(project => Uses(config, project, host.Name)).Select(project => project.Id).ToList(),
            Host = host.Name,
        },
        cancellationToken => ssh.CheckAsync(host, cancellationToken));

    private StatusCheck GetDatabase(AppConfig config, MysqlTargetConfig target)
    {
        bool isLocal = config.IsLocalHost(target.Host);
        List<ProjectConfig> projects = config.Projects.Where(project => project.Databases.Contains(target.Name)).ToList();
        string place = target.Mode == EMysqlMode.Container ? $"container {target.Container}" : $"{target.Address}:{target.Port}";
        return StatusCheck.For(
            new StatusItem(StatusItem.DatabaseId(target.Name), EStatusGroup.Database, target.Name, $"SELECT 1 · {place} on {(isLocal ? "this PC" : target.Host)}")
            {
                Projects = projects.Select(project => project.Id).ToList(),
                Host = isLocal ? null : target.Host,
                RunsIn = inspector.EnvironmentOf(target),
                ServiceProject = !isLocal || target.Mode != EMysqlMode.Container ? null
                    : projects.Concat(config.Projects).FirstOrDefault(project => project.Services.Any(service => service.Local.Container == target.Container))?.Id,
            },
            cancellationToken => mysql.CheckAsync(target, cancellationToken));
    }

    private StatusCheck GetServices(ProjectConfig project) => new(
        project.Services.Select(service => new StatusItem(StatusItem.ServiceId(project.Id, service.Name), EStatusGroup.Service, service.Name, DescribeService(service))
        {
            Projects = [project.Id],
            RunsIn = EnvironmentConfig.LocalName,
        }).ToList(),
        cancellationToken => local.CheckServicesAsync(project, cancellationToken), IsLocal: true);

    private static string DescribeService(ServiceConfig service)
    {
        ServiceEnvironmentConfig here = service.Local;
        string ports = here.Ports.Count == 0 ? "" : $"port {string.Join(", ", here.Ports)}";
        return string.Join(" · ", new[] { string.IsNullOrEmpty(here.Container) ? "" : $"container {here.Container}", ports }.Where(part => part.Length > 0));
    }

    /// <summary>With a log, a script or a database there. That an environment names it is not enough: its endpoints are reached without the host.</summary>
    private static bool Uses(AppConfig config, ProjectConfig project, string host)
    {
        HashSet<string> environments = project.Environments.Where(environment => !environment.IsLocal && environment.Host == host).Select(environment => environment.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return project.Services.Any(service => service.Environments.Any(item => item.LogSources.Count > 0 && environments.Contains(item.Environment)))
               || project.Scripts.Any(script => script.Host == host || (script.Environment != null && environments.Contains(script.Environment)))
               || project.Databases.Any(name => config.FindMysqlTarget(name)?.Host == host);
    }
}
