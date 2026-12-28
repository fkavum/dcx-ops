using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Logs;

/// <param name="Host">Name of a host; empty: this PC.</param>
public sealed record ContainersRequest(string? Host);

/// <param name="Status">Docker's own words: "Up 2 hours".</param>
public sealed record ContainerEntry(string Name, string Image, string Status);

/// <param name="Problem">Why there is no list; a form then goes on without one.</param>
public sealed record ContainerListing(string? Problem, IReadOnlyList<ContainerEntry> Containers);

/// <summary>What <c>docker ps -a</c> says on a host, to choose a container from instead of typing its name.</summary>
public sealed class ContainerList(IConfigStore configStore, IToolResolver tools, ISshCommandBuilder ssh, IProcessRunner runner)
{
    private const string Format = "{{.Names}}\t{{.Image}}\t{{.Status}}";

    public async Task<ContainerListing> GetAsync(string? host, CancellationToken cancellationToken)
    {
        AppConfig config = configStore.Config;
        bool isHere = config.IsLocalHost(host);
        if (!isHere && config.FindHost(host) == null)
        {
            throw ApiException.NotFound($"No host {host} in the config");
        }

        if (isHere && tools.Find("docker") == null)
        {
            return new ContainerListing("Docker is not installed on this PC.", []);
        }

        try
        {
            ProcessSpec command = isHere
                ? new ProcessSpec("docker", "ps", "-a", "--format", Format)
                : SshFailure.Quick(ssh.BuildCommand(host, $"docker ps -a --format {Shell.Quote(Format)}"));
            CapturedResult result = await runner.CaptureAsync(command, TimeSpan.FromSeconds(15), cancellationToken);
            return result.Succeeded ? new ContainerListing(null, Parse(result.StdOut))
                : new ContainerListing(
                    !isHere && (result.TimedOut || SshFailure.IsIn(result.StdErr)) ? SshFailure.Explain(result.StdErr, result.TimedOut, config.FindHost(host)!).Message
                    : result.TimedOut ? "Docker does not answer." : SshFailure.LastLine(result.StdErr) ?? $"docker ps ended with {result.ExitCode}.", []);
        }
        catch (ApiException e)
        {
            return new ContainerListing(e.Message, []);
        }
    }

    public static IReadOnlyList<ContainerEntry> Parse(string output) => output.Split('\n').Select(line => line.TrimEnd('\r').Split('\t')).Where(parts => parts.Length == 3)
        .Select(parts => new ContainerEntry(parts[0], parts[1], parts[2])).OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToList();
}
