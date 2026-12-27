using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Logs;

/// <summary>Names from the config; the commands are built here.</summary>
public sealed record OpenLogRequest(string Project, string Service, string Source, int Lines = 200);

public sealed class LogService(IConfigStore config, ITailService tails, IToolResolver tools, ISshCommandBuilder ssh)
{
    private const int MaxLines = 50_000;

    public TailInfo Open(OpenLogRequest request)
    {
        ProjectConfig project = config.Config.FindProject(request.Project) ?? throw ApiException.NotFound($"No project {request.Project}");
        ServiceConfig service = project.Services.FirstOrDefault(item => item.Name == request.Service)
                                ?? throw ApiException.NotFound($"{project.Name} has no service {request.Service}");
        LogSourceConfig source = service.LogSources.FirstOrDefault(item => item.Name == request.Source)
                                 ?? throw ApiException.NotFound($"{project.Name} {service.Name} has no log source {request.Source}");
        return tails.Start(BuildTail(project, service, source, Math.Clamp(request.Lines, 0, MaxLines)));
    }

    internal TailRequest BuildTail(ProjectConfig project, ServiceConfig service, LogSourceConfig source, int lines)
    {
        string? target = source.Type == ELogSourceType.Docker ? source.Container : source.Path;
        if (string.IsNullOrWhiteSpace(target))
        {
            throw ApiException.BadRequest(
                $"Log source {source.Name} of {project.Name} {service.Name} has no {(source.Type == ELogSourceType.Docker ? "container" : "path")} in the config.");
        }

        var request = new TailRequest($"{project.Name} {service.Name} · {source.Name}", project.Id);
        ConfigPaths paths = ConfigPaths.For(config.Config, project, source.Host);
        if (paths.IsRemote)
        {
            return request with
            {
                Pipeline = ssh.BuildCommand(source.Host, LogCommands.Remote(source, paths, lines)),
                CommandLine = $"on {source.Host}: {(source.Type == ELogSourceType.Docker ? $"docker logs -f --tail {lines} {target}" : $"tail -n {lines} -F {paths.Resolve(target)}")}",
            };
        }

        if (source.Type == ELogSourceType.Docker)
        {
            tools.Require("docker");
            return request with { Pipeline = LogCommands.LocalDocker(target, lines) };
        }

        Func<string> pattern = () => LogCommands.LocalPattern(target, paths, DateTime.Now);
        return request with
        {
            Body = new FileFollower(pattern, lines).RunAsync,
            CommandLine = $"follow {pattern()} (last {lines} lines)",
        };
    }
}
