using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.RemoteSessions;
using Main.Features.Scripts;
using Main.Features.Ssh.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Main.Tests;

public sealed class RemoteSessionTests : IDisposable
{
    private static readonly Dictionary<string, string> NoEnv = [];

    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public void Names_AreReadableAndSafe()
    {
        var now = new DateTime(2026, 1, 2, 3, 4, 5);
        Assert.Equal("my-app-big-build-20260102-030405", RemoteSessionService.NewName("my-app", "Big_Build", now));
        Assert.Equal("general-x-20260102-030405", RemoteSessionService.NewName(null, "x", now));
        Assert.Matches(SessionScripts.SessionNamePattern(), RemoteSessionService.NewName("p", new string('a', 200), now));

        foreach (string name in new[] { "", "../x", "a b", "a;b", "-X" })
        {
            Assert.Throws<ArgumentException>(() => SessionScripts.Stop(name));
        }
    }

    [Fact]
    public void StartScript_IsExact()
    {
        var command = new ScriptCommand("~/my builds", "bash", ["./b.sh", "a 'b' $c", "__NAME__"], new Dictionary<string, string> { ["T"] = "x'y" });
        string[] lines = SessionScripts.Start("p-s-1", command, """{"title":"it's"}""").Split('\n');

        Assert.Contains("""run="$HOME/.dcx-ops/runs/"p-s-1""", lines);
        Assert.Contains("""printf '%s\n' '{"title":"it'\''s"}' > "$run/info" """.TrimEnd(), lines);
        Assert.Contains("""screen -c "$run/screenrc" -dmS p-s-1 "${SHELL:-/bin/bash}" -lic 'exec bash "$DCX_OPS_RUN/run.sh"' < /dev/null > "$run/start.log" 2>&1 \""", lines);
        // run.sh is one quoted value, so every ' of the already quoted command is quoted once more.
        Assert.Contains("""cd ~/'\''my builds'\'' || finish 1""", lines);
        Assert.Contains("""bash '\''./b.sh'\'' '\''a '\''\'\'''\''b'\''\'\'''\'' $c'\'' '\''__NAME__'\''""", lines);
        Assert.Throws<ArgumentException>(() => SessionScripts.Start("a", command with { Env = new Dictionary<string, string> { ["A B"] = "" } }, "{}"));
    }

    [Fact]
    public void List_CombinesScreensAndRunFolders()
    {
        string Info(string title) => $$"""{"project":"p","script":"s","title":"{{title}}","commandLine":"x","startedAt":"2026-01-02T03:04:05Z"}""";
        string output = $"""
            Welcome to the host
            @run not-ours
            @list
            @screen There are screens on:
            @screen {'\t'}91379.p-s-1	(Detached)
            @screen {'\t'}200.by-hand	(01/02/26 03:04:05)	(Attached)
            @screen {'\t'}201.p-s-3	(Dead ???)
            @screen {'\t'}202.my.name	(Multi, detached)
            @screen 3 Sockets in /tmp/uscreens.
            @run p-s-1
            @info {Info("running")}
            @size 120
            @run p-s-2
            @info {Info("ok")}
            @size 5
            @exit 0
            @run p-s-3
            @info {Info("lost")}
            @run p-s-4
            @info {Info("stopped")}
            @stopped
            @run p-s-5
            @info {Info("failed")}
            @exit 65
            @run broken
            @info nonsense
            """;

        SessionList list = SessionListParser.Parse(output, id => $"attach {id}");

        Assert.Equal(
            [("running", ERunState.Running, null), ("ok", ERunState.Succeeded, 0), ("lost", ERunState.Interrupted, null),
                ("stopped", ERunState.Cancelled, null), ("failed", ERunState.Failed, (int?)65)],
            list.Sessions.Select(session => (session.Label.Title, session.State, session.ExitCode)));
        Assert.Equal(120, list.Sessions[0].LogBytes);
        Assert.Equal("attach p-s-1", list.Sessions[0].AttachCommand);
        Assert.Equal([("by-hand", true, "attach 200.by-hand"), ("my.name", false, "attach 202.my.name")],
            list.Others.Select(other => (other.Name, other.Attached, other.AttachCommand)));

        Assert.False(SessionListParser.Parse("@list\n@no-screen\n", id => id).ScreenInstalled);
    }

    /// <summary>The real thing on this PC, with its own home folder.</summary>
    [Fact]
    public async Task Session_Runs_IsFound_IsFollowed_AndStops()
    {
        if (_app.Tools.Find("screen") == null)
        {
            return;
        }

        // The space is on purpose.
        string home = Directory.CreateDirectory(_app.PathOf("a home")).FullName;
        await File.WriteAllTextAsync(Path.Combine(home, "b.sh"), "printf '<%s>' \"$@\"; echo \" $T\"; test -t 0 && echo tty; sleep 1; echo end; exit 7\n");
        await File.WriteAllTextAsync(Path.Combine(home, "long.sh"), "trap '' HUP; (trap '' HUP; sleep 987) & echo waiting; wait\n");
        RemoteSessionService sessions = Service(_app.Jobs);

        // The folder is absolute: screen sets HOME from the user database, so "~" would be the real home folder.
        var command = new ScriptCommand(home, "bash", ["./b.sh", "a 'b' $HOME", "`x`", ""], new Dictionary<string, string> { ["T"] = "it's" });
        (JobInfo job, string name) = await sessions.StartAsync(null, "b", "p", "B", command);
        Assert.True(job.State == ERunState.Succeeded, _app.OutputOf(job.Id));

        (ERunState state, int? exitCode, string output) = await FollowAsync(name);
        Assert.Contains("<a 'b' $HOME><`x`><> it's", output);
        Assert.Contains("tty", output);
        Assert.Contains("end", output);
        Assert.EndsWith("[exit code 7]", output.TrimEnd());
        Assert.Equal((ERunState.Failed, 7), (state, exitCode));
        Assert.False(File.Exists(Path.Combine(home, ".dcx-ops", "runs", name, "env")));

        (job, string second) = await sessions.StartAsync(null, "long", "p", "Long", new ScriptCommand(home, "bash", ["./long.sh"], NoEnv));
        Assert.True(job.State == ERunState.Succeeded, _app.OutputOf(job.Id));

        // As after a restart of the app: nothing but the host knows.
        sessions = Service(_app.NewJobService());
        SessionList list = await sessions.ListAsync(null, default);
        Assert.Equal([second, name], list.Sessions.Select(session => session.Name));
        Assert.Equal([ERunState.Running, ERunState.Failed], list.Sessions.Select(session => session.State));
        await Assert.ThrowsAsync<ApiException>(() => sessions.RemoveAsync(null, [second]));

        await sessions.StopAsync(null, second);
        list = await sessions.ListAsync(null, default);
        Assert.Equal(ERunState.Cancelled, list.Sessions[0].State);
        CapturedResult left = await _app.Runner.CaptureAsync(TestApp.Bash("ps -A -o args= | grep '[s]leep 987'"), TimeSpan.FromSeconds(5));
        Assert.Equal("", left.StdOut);
        Assert.Contains("[stopped]", (await FollowAsync(second)).Output);

        await sessions.RemoveAsync(null, [name, second]);
        Assert.Empty((await sessions.ListAsync(null, default)).Sessions);

        async Task<(ERunState, int?, string Output)> FollowAsync(string session)
        {
            var output = new MemoryOutputWriter();
            int code = await _app.Runner.RunAsync(sessions.BashOn(null, SessionScripts.Follow(session, 0)), output, default);
            return (code == 0 ? ERunState.Succeeded : ERunState.Failed, code, output.ToString());
        }

        RemoteSessionService Service(IJobService jobs) =>
            new(new OtherHome(home), _app.Runner, new TailService(_app.Runner), jobs, _app.Config, new RunNotices(_app.Paths, NullLogger<RunNotices>.Instance));
    }

    internal sealed class OtherHome(string home) : ISshCommandBuilder
    {
        public bool IsLocal(string? hostName) => true;

        public ProcessSpec BuildCommand(string? hostName, string shellCommand) => new("bash", "-c", shellCommand)
        {
            Env = new Dictionary<string, string?> { ["HOME"] = home, ["SHELL"] = "/bin/bash" },
        };
    }
}
