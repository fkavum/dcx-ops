using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Scripts;
using Main.Features.Ssh.Contracts;

namespace Main.Features.RemoteSessions;

/// <summary>Scripts in detached screen sessions, on a host or on this PC. The host is asked every time; here is only whose end shall be told.</summary>
public sealed partial class RemoteSessionService(
    ISshCommandBuilder ssh, IProcessRunner runner, ITailService tails, IJobService jobs, IConfigStore configStore, RunNotices notices)
{
    public const string StartJobKind = "remote-start";

    /// <summary>What a pane shows of a long log at first.</summary>
    private const long TailBytes = 256 * 1024;

    /// <summary>A terminal of macOS takes 1024 bytes in a line.</summary>
    private const int MaxInputBytes = 1000;

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _inputs = new();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotInNamePattern();

    /// <summary>
    /// Starts the script in a new session. The returned job only covers the start; it has ended when this returns.
    /// </summary>
    public async Task<(JobInfo Job, string Session)> StartAsync(string? host, string scriptId, string? project, string title, ScriptCommand command, ENotifyEnd notify = ENotifyEnd.Off)
    {
        RequireUnix(host);
        string session = NewName(project, scriptId, DateTime.Now);
        var label = new SessionLabel(project, scriptId, title, $"cd {command.WorkingDirectory} && {command.Display}", DateTime.UtcNow);
        JobInfo job = jobs.Start(new JobRequest(StartJobKind, $"Start {title} in screen on {HostLabel(host)}")
        {
            Project = project,
            Pipeline = BashOn(host, SessionScripts.Start(session, command, JsonSerializer.Serialize(label, AppJson.Options))),
            CommandLine = $"{HostLabel(host)}: screen -dmS {session}: {label.CommandLine}",
            Meta = new Dictionary<string, string> { ["host"] = host ?? "", ["session"] = session, ["script"] = scriptId },
        });
        job = await jobs.WaitAsync(job.Id);
        if (job.State == ERunState.Succeeded)
        {
            notices.Set(new WatchedRun(KeyOf(host), session, notify, title, project));
        }

        return (job, session);
    }

    public async Task<SessionList> ListAsync(string? host, CancellationToken cancellationToken)
    {
        RequireUnix(host);
        string output = await AskAsync(host, SessionScripts.List(), TimeSpan.FromSeconds(20), cancellationToken);
        SessionList list = SessionListParser.Parse(output, id => AttachCommand(host, id));
        return list with { Sessions = list.Sessions.Select(session => session with { Notify = notices.Get(KeyOf(host), session.Name) }).ToList() };
    }

    /// <summary>"Notify me when it ends", for a run that is going on.</summary>
    public async Task SetNotifyAsync(string? host, string session, ENotifyEnd notify, CancellationToken cancellationToken)
    {
        RequireUnix(host);
        CheckName(session);
        if (notify == ENotifyEnd.Off)
        {
            notices.Take(KeyOf(host), session);
            return;
        }

        RunCheck? run = RunCheck.ParseAll(await AskAsync(host, SessionScripts.Check([session]), TimeSpan.FromSeconds(20), cancellationToken)).FirstOrDefault();
        if (run?.State == null)
        {
            throw ApiException.NotFound("This run is no longer on the host.");
        }

        if (run.State.Value.IsFinished())
        {
            throw ApiException.Conflict("It has ended already.");
        }

        notices.Set(new WatchedRun(KeyOf(host), session, notify, run.Label?.Title ?? session, run.Label?.Project));
    }

    /// <param name="fromStart">The whole log instead of its last part.</param>
    public TailInfo Follow(string? host, string session, bool fromStart)
    {
        CheckName(session);
        return tails.Start(new TailRequest($"{session} on {HostLabel(host)}")
        {
            Pipeline = BashOn(host, SessionScripts.Follow(session, fromStart ? 0 : TailBytes)),
            CommandLine = $"{HostLabel(host)}: ~/.dcx-ops/runs/{session}/output.log",
        });
    }

    public async Task StopAsync(string? host, string session)
    {
        CheckName(session);
        await AskAsync(host, SessionScripts.Stop(session), TimeSpan.FromSeconds(30), CancellationToken.None);
        notices.Take(KeyOf(host), session); // whoever stops it knows
    }

    /// <summary>Types into the terminal of a run. What is sent is kept nowhere, and is in no message.</summary>
    public async Task SendInputAsync(SessionInputRequest request)
    {
        RequireUnix(request.Host);
        CheckName(request.Session);
        byte[] keys = request.Key switch
        {
            ESessionKey.Enter => "\r"u8.ToArray(),
            ESessionKey.CtrlC => [3],
            ESessionKey.CtrlD => [4],
            _ => Encoding.UTF8.GetBytes(CheckInput(request.Text ?? "") + (request.Enter ? "\r" : "")),
        };
        if (keys.Length == 0)
        {
            throw ApiException.BadRequest("There is nothing to send.");
        }

        // One after the other, as screen keeps the keys in one place.
        SemaphoreSlim queue = _inputs.GetOrAdd($"{request.Host}/{request.Session}", _ => new SemaphoreSlim(1, 1));
        await queue.WaitAsync();
        try
        {
            string script = SessionScripts.Input(request.Session, keys, request.Hidden && request.Key == null);
            await AskAsync(request.Host, script, TimeSpan.FromSeconds(30), CancellationToken.None);
            if (request.Key == ESessionKey.CtrlC)
            {
                notices.Change(KeyOf(request.Host), request.Session, run => run with { Interrupted = true });
            }
        }
        finally
        {
            queue.Release();
        }
    }

    private static string CheckInput(string text)
    {
        if (text.Any(c => char.IsControl(c) && c != '\t'))
        {
            throw ApiException.BadRequest("Only one line of text can be sent, without control characters.");
        }

        return Encoding.UTF8.GetByteCount(text) <= MaxInputBytes ? text : throw ApiException.BadRequest($"At most {MaxInputBytes} characters: a terminal takes no longer line.");
    }

    /// <summary>Deletes the logs of runs that have ended.</summary>
    public async Task RemoveAsync(string? host, IReadOnlyList<string> sessions)
    {
        foreach (string session in sessions)
        {
            CheckName(session);
        }

        if (sessions.Count > 0)
        {
            await AskAsync(host, SessionScripts.Remove(sessions), TimeSpan.FromSeconds(30), CancellationToken.None);
            foreach (string session in sessions)
            {
                notices.Take(KeyOf(host), session);
            }
        }
    }

    /// <summary>A bash program on the host, sent through the input: nothing in it passes another shell.</summary>
    public ProcessSpec BashOn(string? host, string script) => ssh.BuildCommand(host, "exec bash -s") with { StdinText = script + "\n" };

    public string HostLabel(string? host) => ssh.IsLocal(host) ? "this PC" : host!;

    /// <summary>One name for all the ways to say "this PC".</summary>
    private string KeyOf(string? host) => ssh.IsLocal(host) ? "" : host!;

    /// <summary>Readable, unique to the second, and safe for a folder and for screen: project-script-timestamp.</summary>
    public static string NewName(string? project, string scriptId, DateTime now)
    {
        string name = NotInNamePattern().Replace($"{project ?? "general"}-{scriptId}".ToLowerInvariant(), "-").Trim('-');
        return $"{(name.Length > 60 ? name[..60].TrimEnd('-') : name)}-{now:yyyyMMdd-HHmmss}";
    }

    private string AttachCommand(string? host, string session) =>
        ssh.IsLocal(host) ? $"screen -r {session}" : $"dcx ssh {configStore.Config.FindHost(host)!.Alias} -t screen -r {session}";

    private async Task<string> AskAsync(string? host, string script, TimeSpan timeout, CancellationToken cancellationToken)
    {
        CapturedResult result = await runner.CaptureAsync(BashOn(host, script), timeout, cancellationToken);
        if (result.Succeeded)
        {
            return result.StdOut;
        }

        if (result.ExitCode == SessionScripts.WouldBeShown)
        {
            throw ApiException.Conflict(result.StdErr.Trim());
        }

        string reason = result.TimedOut ? $"no answer within {timeout.TotalSeconds:0} seconds" : result.StdErr.Trim();
        throw new ApiException(StatusCodes.Status502BadGateway, $"{HostLabel(host)}: {(reason.Length > 0 ? reason : $"exit code {result.ExitCode}")}");
    }

    private static void CheckName(string session)
    {
        if (!SessionScripts.SessionNamePattern().IsMatch(session))
        {
            throw ApiException.BadRequest($"Not a session of this app: {session}");
        }
    }

    private void RequireUnix(string? host)
    {
        if (OperatingSystem.IsWindows() && ssh.IsLocal(host))
        {
            throw ApiException.BadRequest("There is no \"screen\" on Windows. Use the runner \"process\" for scripts on this PC.");
        }
    }
}
