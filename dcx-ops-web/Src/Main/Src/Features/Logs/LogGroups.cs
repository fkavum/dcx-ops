using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Logs;

// Twin: dcx-ops-client/src/features/logs/api.ts

public sealed record LogGroupSource(string Service, string Source);

/// <summary>The log sources of a project that run in the same place.</summary>
/// <param name="Name">"local", or the name of the host or environment.</param>
/// <param name="Host">The host the logs are read from; null for this PC, and for an environment without a host.</param>
/// <param name="Problem">Why none of its logs can be opened with the present setup. Whether the host answers is the Status feature's business.</param>
public sealed record LogGroup(string Name, string? Host, string? Problem, IReadOnlyList<LogGroupSource> Sources);

public sealed record ProjectLogGroups(string Project, IReadOnlyList<LogGroup> Groups);

public sealed class LogGroups(IConfigStore configStore, ISshCommandBuilder ssh)
{
    public const string Local = "local";

    /// <summary>Listed also when a project has no log there yet, so that one sees what is missing.</summary>
    private static readonly string[] Usual = ["dev", "prod"];

    public IReadOnlyList<ProjectLogGroups> GetAll()
    {
        AppConfig config = configStore.Config;
        return config.Projects.Select(project => new ProjectLogGroups(project.Id, GetGroups(config, project))).ToList();
    }

    /// <summary>A source belongs to the host it is read from, and a host stands for the environment of the same name.</summary>
    public static string GroupOf(AppConfig config, LogSourceConfig source) => config.IsLocalHost(source.Host) ? Local : source.Host!;

    private List<LogGroup> GetGroups(AppConfig config, ProjectConfig project)
    {
        List<(string Group, LogGroupSource Source)> sources = project.Services
            .SelectMany(service => service.LogSources.Select(source => (GroupOf(config, source), new LogGroupSource(service.Name, source.Name))))
            .ToList();
        List<string> environments = project.Environments.Select(environment => environment.Name).ToList();
        IEnumerable<string> usual = Usual.Where(name => environments.Any(other => IsSame(name, other)) || FindRemote(config, name) != null);

        return new[] { Local }.Concat(usual).Concat(environments).Concat(sources.Select(source => source.Group))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name =>
            {
                List<LogGroupSource> own = sources.Where(source => IsSame(source.Group, name)).Select(source => source.Source).ToList();
                // A source may name a host that is not in the config: its group says so.
                string? host = IsSame(name, Local) ? null : FindRemote(config, name)?.Name ?? (own.Count > 0 ? name : null);
                return new LogGroup(name, host, host == null ? null : FindProblem(host), own);
            })
            .ToList();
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

    private static HostConfig? FindRemote(AppConfig config, string name) =>
        config.Hosts.FirstOrDefault(host => host.Kind == EHostKind.Remote && IsSame(host.Name, name));

    private static bool IsSame(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
