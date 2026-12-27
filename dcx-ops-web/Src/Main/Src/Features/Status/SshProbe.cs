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
    private const string UnknownName = "Could not resolve hostname";
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromSeconds(10);

    public async Task<StatusResult> CheckAsync(HostConfig host, CancellationToken cancellationToken)
    {
        if (SshHosts.FindProblem(configStore.Config, host) is { } problem)
        {
            return new StatusResult(EStatusState.NotConfigured, $"Not usable: {problem}.");
        }

        ProcessSpec login;
        try
        {
            login = Quick(host.Kind == EHostKind.Git ? GreetGitServer(host) : commands.BuildCommand(host.Name, "true"));
        }
        catch (ApiException e)
        {
            StatusResult port = await CheckPortAsync(host, cancellationToken);
            return port.State == EStatusState.Online
                ? port with { State = EStatusState.Degraded, Message = $"Port {host.Port} is open, but the login was not tried. {e.Message}" }
                : port;
        }

        // The login alone, without a look at the port first: a server may punish connections that never log in.
        var watch = Stopwatch.StartNew();
        CapturedResult result = await runner.CaptureAsync(login, LoginTimeout, cancellationToken);
        StatusResult answer = Classify(result, host.Kind == EHostKind.Git, watch.ElapsedMilliseconds);
        return result.StdErr.Contains(UnknownName) && (await CheckPortAsync(host, cancellationToken)) is { State: EStatusState.Offline } noPort ? noPort : answer;
    }

    /// <summary>Exit code 255 is ssh's own failure: the host was not reached, or did not let the app in.</summary>
    public static StatusResult Classify(CapturedResult result, bool git, long latencyMs)
    {
        // A git server has no shell: it greets and closes, GitHub with exit code 1.
        if (!result.TimedOut && (git ? result.ExitCode is >= 0 and not 255 : result.ExitCode == 0))
        {
            return new StatusResult(EStatusState.Online, git ? "Accepts the app's key." : "Login works.", latencyMs);
        }

        if (result.StdErr.Contains("connect to host"))
        {
            return new StatusResult(EStatusState.Offline, LastLine(result.StdErr)!);
        }

        return new StatusResult(EStatusState.Degraded, $"It answers, but the login failed. {ExplainLogin(result)}") { AutomaticPause = PauseAfter(result) };
    }

    /// <summary>A server may block an address that is refused again and again (fail2ban, PerSourcePenalties), and only the user can change the answer.</summary>
    public static TimeSpan? PauseAfter(CapturedResult result) => result.StdErr.Contains("Permission denied") ? TimeSpan.FromHours(1) : null;

    public static string ExplainLogin(CapturedResult result)
    {
        string error = result.StdErr;
        return 0 switch
        {
            _ when result.TimedOut => "No answer in time.",
            _ when error.Contains("REMOTE HOST IDENTIFICATION HAS CHANGED") => "The host shows another key than the trusted one. Look at General / Hosts / SSH before trusting it.",
            _ when error.Contains("Host key verification failed") => "The host is not trusted yet: \"Trust host key\" on General / Hosts / SSH.",
            _ when error.Contains("Permission denied") => "It does not accept the app's key: install it from General / Hosts / SSH.",
            _ when error.Contains(UnknownName) => "The app's ssh config does not know this host yet: \"Update ssh config\" on General / Hosts / SSH.",
            _ => LastLine(error) ?? $"Exit code {result.ExitCode}.",
        };
    }

    /// <summary>ssh gives up on a silent host after a few seconds instead of the 10 of the app's ssh config. The first value counts for ssh.</summary>
    public static ProcessSpec Quick(ProcessSpec spec) => spec.Program == "ssh" ? spec with { Args = ["-o", "ConnectTimeout=4", ..spec.Args] } : spec;

    public static string? LastLine(string text) => text.Split('\n').Select(line => line.Trim()).LastOrDefault(line => line.Length > 0);

    private static async Task<StatusResult> CheckPortAsync(HostConfig host, CancellationToken cancellationToken)
    {
        StatusResult port = await NetworkProbe.CheckTcpAsync(host.Address!, host.Port, NetworkProbe.ConnectTimeout, cancellationToken);
        return port.State == EStatusState.Online ? port : port with { Message = $"Port {host.Port}: {port.Message}" };
    }

    private ProcessSpec GreetGitServer(HostConfig host)
    {
        SshHome home = SshHome.Of(configStore.Config);
        return File.Exists(home.ConfigFile)
            ? new ProcessSpec("ssh", "-F", home.ConfigFile, "-o", "BatchMode=yes", "-T", host.Alias)
            : throw ApiException.Conflict("The app's own ssh is not set up yet: General / Hosts / SSH.");
    }
}
