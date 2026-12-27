using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;

namespace Main.Features.Ssh;

/// <summary>What ssh's own error output means, for somebody who does not know ssh.</summary>
public sealed record SshFailure(EProblem Problem, string Message)
{
    /// <summary>Texts that only ssh itself writes.</summary>
    private static readonly string[] Signs =
        ["REMOTE HOST IDENTIFICATION HAS CHANGED", "Host key verification failed", "Permission denied (", "connect to host", "Could not resolve hostname"];

    public static bool IsIn(string output) => Signs.Any(output.Contains);

    public static SshFailure Explain(string output, bool timedOut, HostConfig host)
    {
        bool git = host.Kind == EHostKind.Git;
        return 0 switch
        {
            _ when timedOut => new(EProblem.HostOffline, $"{host.Address} took too long to answer."),
            _ when output.Contains("REMOTE HOST IDENTIFICATION HAS CHANGED") =>
                new(EProblem.HostKeyChanged, "The server answers with another identity than the one you trusted, so the app did not log in. Find out why before you trust the new one."),
            _ when output.Contains("Host key verification failed") =>
                new(EProblem.HostNotTrusted, "The server answers, but it is not trusted yet: the app does not log in before you have confirmed once that it is the right server."),
            _ when output.Contains("Permission denied") => new(EProblem.KeyRefused, git
                ? "The git server answers, but your account there does not have the app's public key yet. Paste the key on its website."
                : "The server is reachable, but it does not have the app's public key yet, so it refused the login. \"Install key\" puts it there."),
            _ when output.Contains($"Could not resolve hostname {host.Alias.ToLowerInvariant()}:") && !host.Alias.Equals(host.Address, StringComparison.OrdinalIgnoreCase) =>
                new(EProblem.SshNotSetUp, "The app's ssh does not know this host yet."),
            _ when output.Contains("Could not resolve hostname") => new(EProblem.HostOffline, $"The name {host.Address} is not known. Check the address, and the network."),
            _ when output.Contains("connect to host") => new(EProblem.HostOffline, $"{host.Address} does not answer on port {host.Port}: {LastLine(output)!.Split(": ")[^1]}."),
            _ => new(EProblem.SshFailed, $"The server answers, but the login failed: {LastLine(output) ?? "ssh gave no reason."}"),
        };
    }

    public static string? LastLine(string text) => text.Split('\n').Select(line => line.Trim()).LastOrDefault(line => line.Length > 0);

    /// <summary>ssh gives up on a silent host after a few seconds instead of the 10 of the app's ssh config. The first value counts for ssh.</summary>
    public static ProcessSpec Quick(ProcessSpec spec) => spec.Program == "ssh" ? spec with { Args = ["-o", "ConnectTimeout=4", ..spec.Args] } : spec;
}
