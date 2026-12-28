using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.Logs;

/// <summary>A log source with everything it hangs on in the config.</summary>
public sealed record LogPlace(ProjectConfig Project, ServiceConfig Service, EnvironmentConfig Environment, LogSourceConfig Source)
{
    public string Key => string.Join('/', Project.Id, Service.Name, Environment.Name, Source.Name);

    public string? Container => string.IsNullOrWhiteSpace(Source.Container) ? Service.In(Environment.Name)?.Container : Source.Container;

    /// <summary>The container, or the path as it is in the config.</summary>
    /// <exception cref="ApiException">It is not in the config, or cannot be used.</exception>
    public string Target => TargetOf(Source, Container);

    /// <param name="container">Of the source, or of its service there.</param>
    public static string TargetOf(LogSourceConfig source, string? container)
    {
        string? target = source.Type == ELogSourceType.Docker ? container : source.Path;
        if (string.IsNullOrWhiteSpace(target))
        {
            throw ApiException.BadRequest($"The log source {source.Name} has no {(source.Type == ELogSourceType.Docker ? "container" : "path")} in the config.");
        }

        return source.Type == ELogSourceType.File && LogPath.FindProblem(target) is { } problem ? throw ApiException.BadRequest(problem) : target.Trim();
    }

    /// <exception cref="ApiException">404 when one of the names is not there.</exception>
    public static LogPlace Find(AppConfig config, string projectId, string serviceName, string? environmentName, string sourceName)
    {
        ProjectConfig project = config.FindProject(projectId) ?? throw ApiException.NotFound($"No project {projectId}");
        ServiceConfig service = project.FindService(serviceName) ?? throw ApiException.NotFound($"{project.Name} has no service {serviceName}");
        EnvironmentConfig environment = FindEnvironment(project, environmentName);
        LogSourceConfig source = service.In(environment.Name)?.LogSources.FirstOrDefault(item => item.Name == sourceName)
                                 ?? throw ApiException.NotFound($"{project.Name} {service.Name} has no log source {sourceName} in {environment.Name}");
        return new LogPlace(project, service, environment, source);
    }

    public static EnvironmentConfig FindEnvironment(ProjectConfig project, string? name) =>
        project.FindEnvironment(string.IsNullOrEmpty(name) ? EnvironmentConfig.LocalName : name) ?? throw ApiException.NotFound($"{project.Name} has no environment {name}");

    public static IEnumerable<LogPlace> All(ProjectConfig project) =>
        from service in project.Services
        from item in service.Environments
        let environment = project.FindEnvironment(item.Environment)
        where environment != null
        from source in item.LogSources
        select new LogPlace(project, service, environment, source);
}
