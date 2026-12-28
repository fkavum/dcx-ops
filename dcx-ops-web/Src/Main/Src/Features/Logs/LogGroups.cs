using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Logs;

// Twin: dcx-ops-client/src/features/logs/api.ts

public sealed record LogGroupSource(string Service, string Source);

/// <summary>The log sources of a project in one environment.</summary>
/// <param name="Name">Of the environment.</param>
/// <param name="Color">As configured; null: by the kind.</param>
/// <param name="Host">The host the logs are read from; null for this PC, and for an environment without a host.</param>
/// <param name="IsThisPc">False with a host of null: no host is known.</param>
/// <param name="Problem">Why none of its logs can be opened with the present setup. Whether the host answers is the Status feature's business.</param>
public sealed record LogGroup(
    string Name, EEnvironmentKind Kind, string? Color, bool Deployed, string? Host, bool IsThisPc, string? Problem, IReadOnlyList<LogGroupSource> Sources);

public sealed record ProjectLogGroups(string Project, IReadOnlyList<LogGroup> Groups);

public sealed class LogGroups(IConfigStore configStore, ISshCommandBuilder ssh)
{
    /// <summary>One group for each environment, in the order of the config; also for one without logs, so that one sees what is missing.</summary>
    public IReadOnlyList<ProjectLogGroups> GetAll()
    {
        AppConfig config = configStore.Config;
        return config.Projects.Select(project => new ProjectLogGroups(project.Id, project.Environments.Select(environment => GetGroup(config, project, environment)).ToList())).ToList();
    }

    private LogGroup GetGroup(AppConfig config, ProjectConfig project, EnvironmentConfig environment)
    {
        List<LogGroupSource> sources = project.Services
            .SelectMany(service => (service.In(environment.Name)?.LogSources ?? []).Select(source => new LogGroupSource(service.Name, source.Name))).ToList();
        bool isKnown = environment.IsLocal || !string.IsNullOrEmpty(environment.Host);
        string? host = isKnown ? config.HostOf(environment) : null;
        string? problem = host != null ? FindProblem(host) : isKnown || sources.Count == 0 ? null : "This environment has no host yet, so its logs cannot be read.";
        return new LogGroup(environment.Name, environment.Kind, environment.Color, environment.Deployed, host, isKnown && host == null, problem, sources);
    }

    /// <summary>What opening a log would answer.</summary>
    private string? FindProblem(string host)
    {
        try
        {
            ssh.BuildCommand(host, "true");
            return null;
        }
        catch (ApiException e)
        {
            return e.Message;
        }
    }
}
