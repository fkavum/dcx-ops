using System.Diagnostics;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Ssh;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Status;

/// <summary>A login with the app's own ssh, which is only read; without one, a look at the port.</summary>
public sealed class SshProbe(IConfigStore configStore, ISshCommandBuilder commands, IProcessRunner runner)
{
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Checks that start together are one: every database behind a host asks for it.</summary>
    private static readonly TimeSpan SharedFor = TimeSpan.FromSeconds(1);

    private readonly Dictionary<string, Task<StatusResult>> _checks = [];

    /// <summary>One login, however many ask at the same time: a server may block an address that is refused again and again.</summary>
    public Task<StatusResult> CheckAsync(HostConfig host, CancellationToken cancellationToken)
    {
        string key = string.Join('|', host.Name, host.Kind, host.Alias, host.Address, host.Port, host.User, host.Key);
        lock (_checks)
        {
            if (!_checks.TryGetValue(key, out Task<StatusResult>? check)
                || (check.IsCompleted && (!check.IsCompletedSuccessfully || check.Result.CheckedAt + SharedFor < DateTime.UtcNow)))
            {
                // Not with the token of the one who happens to be first; it has time limits of its own.
                _checks[key] = check = RunAsync(host);
            }

            return check.WaitAsync(cancellationToken);
        }
    }

    /// <summary>Exit code 255 is ssh's own failure: the host was not reached, or did not let the app in.</summary>
    public static StatusResult Classify(CapturedResult result, HostConfig host, long latencyMs)
    {
        // A git server has no shell: it greets and closes, GitHub with exit code 1.
        bool git = host.Kind == EHostKind.Git;
        if (!result.TimedOut && (git ? result.ExitCode is >= 0 and not 255 : result.ExitCode == 0))
        {
            return new StatusResult(EStatusState.Online, git ? "Accepts the app's key." : "Login works.", latencyMs);
        }

        SshFailure failure = SshFailure.Explain(result.StdErr, result.TimedOut, host);
        return new StatusResult(failure.Problem == EProblem.HostOffline ? EStatusState.Offline : EStatusState.Degraded, failure.Message)
        {
            Problem = failure.Problem,
            // Only the user can change the answer, and a server may block an address that is refused often (fail2ban, PerSourcePenalties).
            AutomaticPause = failure.Problem == EProblem.KeyRefused ? TimeSpan.FromHours(1) : null,
        };
    }

    private async Task<StatusResult> RunAsync(HostConfig host)
    {
        if (SshHosts.FindProblem(configStore.Config, host) is { } problem)
        {
            return new StatusResult(EStatusState.NotConfigured, $"Not usable: {problem}.") { Problem = EProblem.HostConfig };
        }

        ProcessSpec login;
        try
        {
            login = SshFailure.Quick(host.Kind == EHostKind.Git ? GreetGitServer(host) : commands.BuildCommand(host.Name, "true"));
        }
        catch (ApiException)
        {
            SshHome home = SshHome.Of(configStore.Config);
            string missing = home.KeyOf(host) is { } key && !File.Exists(home.KeyFile(key)) ? $"its key \"{key}\" does not exist." : "its own ssh is not set up yet.";
            StatusResult port = await NetworkProbe.CheckTcpAsync(host.Address!, host.Port, NetworkProbe.ConnectTimeout, CancellationToken.None);
            return port.State == EStatusState.Online
                ? port with { State = EStatusState.Degraded, Message = $"The server answers, but the app cannot log in there yet: {missing}", Problem = EProblem.SshNotSetUp }
                : port with { Message = $"{host.Address} does not answer on port {host.Port}: {port.Message}", Problem = EProblem.HostOffline };
        }

        // The login alone, without a look at the port first: a server may punish connections that never log in.
        var watch = Stopwatch.StartNew();
        CapturedResult result = await runner.CaptureAsync(login, LoginTimeout);
        return Classify(result, host, watch.ElapsedMilliseconds);
    }

    private ProcessSpec GreetGitServer(HostConfig host)
    {
        SshHome home = SshHome.Of(configStore.Config);
        // Without its key ssh would try nothing, and the server's "Permission denied" would look like a key it does not accept.
        return File.Exists(home.ConfigFile) && home.KeyOf(host) is { } key && File.Exists(home.KeyFile(key))
            ? new ProcessSpec("ssh", "-F", home.ConfigFile, "-o", "BatchMode=yes", "-T", host.Alias)
            : throw ApiException.Conflict("The app's own ssh is not set up yet: General / Hosts / SSH.");
    }
}
