using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Scheduling;
using Main.Features.Logs;
using Main.Features.Notifications;
using Main.Features.RemoteSessions;
using Main.Features.Scripts;
using Main.Features.Ssh;
using Main.Features.Status;
using Main.Core.Streams;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Main.Tests;

/// <summary>"Notify me when it ends" of runs in screen. The host is a folder here, behind an ssh and a screen that are made up.</summary>
public sealed class RunWatcherTests : IDisposable
{
    private const string Password = "made-up-pass-77";

    private readonly TestApp _app = new();
    private readonly TestClock _clock = new("2026-06-01 12:00");
    private readonly Recorder _sent;
    private readonly List<HostLinks> _links = [];

    public RunWatcherTests()
    {
        _sent = new Recorder(_app.Config);
        Directory.CreateDirectory(_app.PathOf("bin"));
        Directory.CreateDirectory(_app.PathOf("home/.dcx-ops/runs"));
        File.WriteAllText(_app.PathOf("screens"), "");
        Program("bin/screen", """cat "$DIR/screens"; exit 1""");
        Program("fake-ssh", """
            case "$*" in *ControlMaster=yes*) echo login >> "$DIR/logins" ;; *) echo ask >> "$DIR/asked" ;; esac
            [ -f "$DIR/refuse" ] && { echo "me@box.example.com: Permission denied (publickey)." >&2; exit 255; }
            [ -f "$DIR/offline" ] && { echo "ssh: connect to host box.example.com port 22: Connection refused" >&2; exit 255; }
            export HOME="$DIR/home" PATH="$DIR/bin:$PATH"
            exec bash -c "${@: -1}"
            """);
        _app.WriteConfig($$"""
            { "projectsRoot": "{{_app.Root}}", "tools": { "ssh": "{{_app.PathOf("fake-ssh")}}" }, "ssh": { "dir": "{{_app.FakeSshDir()}}" },
              "hosts": [ { "name": "box", "address": "box.example.com", "user": "me" } ],
              "mysqlTargets": [ { "name": "shop-db", "password": "{{Password}}" } ], "projects": [ { "id": "shop" } ] }
            """);
    }

    public void Dispose()
    {
        foreach (HostLinks links in _links)
        {
            links.EndAsync().GetAwaiter().GetResult();
            links.Dispose();
        }

        _app.Dispose();
    }

    [Fact]
    public async Task ARunThatEnds_IsToldOnce_WithItsResultAndTheEndOfItsLog()
    {
        RunNotices notices = NewNotices();
        RunWatcher watcher = NewWatcher(notices);
        Assert.Empty(watcher.GetTasks());

        Running("build", "compiling\n");
        notices.Set(Wanted("build"));
        BackgroundTask task = Assert.Single(watcher.GetTasks());
        Assert.True(task is { RunAtStart: true, Enabled: true });
        Assert.Equal("1 still runs", await task.Run(default));
        Assert.Equal("1 still runs", await task.Run(default));
        Assert.Empty(_sent.Events);

        Ended("build", 0, "compiling\r\n\u001b[32m10%\r100%\u001b[0m\r\none\r\ntwo\r\n\r\n[exit code 0]\r\n", took: 125);
        Assert.Equal("All have ended", await task.Run(default));
        Assert.Equal("All have ended", await watcher.RunAsync(default));
        NotificationEvent told = Assert.Single(_sent.Events);
        Assert.Equal((ENotificationSeverity.Info, "Build on box is done after 2m 05s", "shop"), (told.Severity, told.Title, told.Project));
        Assert.Equal(["The end of its log:", "100%", "one", "two"], told.Lines);
        Assert.Equal("/general/remote-runs/box/build", told.Page);
        Assert.Empty(watcher.GetTasks());
        Assert.Empty(NewNotices().List());

        // One connection, however often it was asked.
        Assert.Equal((1, 3), (Count("logins"), Count("asked")));
    }

    [Fact]
    public async Task AFailure_HasItsExitCode_AndNoSecretsInItsLastLines()
    {
        RunNotices notices = NewNotices();
        string cut = $"{Password}{new string('x', 20_000)}\n"; // only its end is read, and that says nothing about what it was
        Ended("bad", 65, cut + string.Concat(Enumerable.Range(1, 9).Select(i => $"line {i}\n")) + $"login with {Password}\nTOKEN=abc123\n{new string('y', 900)}\n\n[exit code 65]\n", took: 61);
        Ended("good", 0, "fine\n");
        notices.Set(Wanted("bad", ENotifyEnd.OnFailure));
        notices.Set(Wanted("good", ENotifyEnd.OnFailure));
        await NewWatcher(notices).RunAsync(default);

        NotificationEvent told = Assert.Single(_sent.Events);
        Assert.Equal((ENotificationSeverity.Problem, "Build on box failed after 1m 01s"), (told.Severity, told.Title));
        Assert.Equal(["It ended with exit code 65.", "The end of its log:", "line 5", "line 6", "line 7", "line 8", "line 9", "login with ********", "TOKEN=********"], told.Lines.SkipLast(1));
        Assert.InRange(told.Lines[^1].Length, 300, 302);
        Assert.Empty(notices.List());
    }

    [Fact]
    public async Task ARunThatEndedWhileTheAppWasOff_IsToldAtTheNextStart_WithTheTime()
    {
        Running("build");
        RunNotices before = NewNotices();
        before.Set(Wanted("build"));
        await NewWatcher(before).RunAsync(default);

        Ended("build", 3, "no space left\n", took: 60, ago: 7200);
        await NewWatcher(NewNotices()).RunAsync(default);
        await NewWatcher(NewNotices()).RunAsync(default);

        NotificationEvent told = Assert.Single(_sent.Events);
        Assert.Matches("^That was on Mon 1 Jun, (10:00|09:59), 2h 00m ago: DCX Ops was not running then, or could not ask.$", told.Lines[1]);
    }

    [Fact]
    public async Task WhoeverStopsARun_KnowsThatItEnded()
    {
        RunNotices notices = NewNotices();
        RunWatcher watcher = NewWatcher(notices);
        Ended("stopped", 143);
        File.WriteAllText(FileOf("stopped", "stopped"), "");
        Ended("interrupted", 130);
        Ended("by-itself", 130);
        foreach (string run in new[] { "stopped", "interrupted", "by-itself" })
        {
            notices.Set(Wanted(run));
        }

        notices.Change("box", "interrupted", run => run with { Interrupted = true });
        await watcher.RunAsync(default);

        Assert.Equal("/general/remote-runs/box/by-itself", Assert.Single(_sent.Events).Page);
        Assert.Empty(notices.List());
    }

    [Fact]
    public async Task AFolderThatIsGone_IsToldOnce_AfterASecondLook()
    {
        RunNotices notices = NewNotices();
        RunWatcher watcher = NewWatcher(notices);
        notices.Set(Wanted("gone"));
        Running("killed", "working\n");
        notices.Set(Wanted("killed"));
        File.WriteAllText(_app.PathOf("screens"), "\t123.killed-too\t(Detached)\n\t124.killed\t(Dead ???)\n");

        await watcher.RunAsync(default);
        Assert.Empty(_sent.Events);
        await watcher.RunAsync(default);
        await watcher.RunAsync(default);

        Assert.Equal(2, _sent.Events.Count);
        NotificationEvent gone = _sent.Events.Single(told => told.Page!.EndsWith("/gone")), killed = _sent.Events.Single(told => told.Page!.EndsWith("/killed"));
        Assert.Equal("Build on box is watched no more", gone.Title);
        Assert.Contains("not on the host any more", gone.Lines[0]);
        Assert.StartsWith("Build on box broke off after ", killed.Title);
        Assert.Equal("working", killed.Lines[^1]);
        Assert.Empty(notices.List());

        // One that is there again at the second look goes on.
        notices.Set(Wanted("back"));
        await watcher.RunAsync(default);
        Running("back");
        await watcher.RunAsync(default);
        Directory.Delete(FileOf("back", ""), recursive: true);
        await watcher.RunAsync(default);
        Assert.Equal(2, _sent.Events.Count);
        Assert.True(Assert.Single(notices.List()).WasLost);
    }

    [Fact]
    public async Task AHostThatIsOff_IsNotHammered_AndTheEndIsToldWhenItIsBack()
    {
        RunNotices notices = NewNotices();
        RunWatcher watcher = NewWatcher(notices);
        File.WriteAllText(_app.PathOf("offline"), "");
        Ended("build", 1);
        notices.Set(Wanted("build"));

        for (int i = 0; i < 5; i++)
        {
            Assert.Contains("box: box.example.com does not answer", await watcher.RunAsync(default));
        }

        Assert.Equal((1, 0), (Count("logins"), Count("asked"))); // the clock stands still, so it is not time for another try
        Assert.Equal(_clock.Now, Assert.Single(notices.List()).UnreachableSince);

        File.Delete(_app.PathOf("offline"));
        _clock.Now = _clock.Now.AddSeconds(6);
        await TestApp.WaitUntilAsync(() => Count("logins") == 2);
        await watcher.RunAsync(default);
        await watcher.RunAsync(default);
        Assert.Single(_sent.Events);
    }

    [Fact]
    public async Task ARefusedLogin_IsTriedAgainAfterAnHour_AndGivenUpAfterAWeek()
    {
        RunNotices notices = NewNotices();
        RunWatcher watcher = NewWatcher(notices);
        File.WriteAllText(_app.PathOf("refuse"), "");
        notices.Set(Wanted("build"));
        await watcher.RunAsync(default);
        _clock.Now = _clock.Now.AddMinutes(50);
        await watcher.RunAsync(default);
        await Task.Delay(2500); // the connection looks at the clock every 2 seconds
        Assert.Equal(1, Count("logins"));
        _clock.Now = _clock.Now.AddMinutes(11);
        await TestApp.WaitUntilAsync(() => Count("logins") == 2);

        _clock.Now = _clock.Now.AddDays(8);
        // An app that has just been started gives the host a chance first.
        await NewWatcher(notices).RunAsync(default);
        Assert.Empty(_sent.Events);
        await watcher.RunAsync(default);
        Assert.Contains("could not be asked for 7 days", Assert.Single(_sent.Events).Lines[0]);
        Assert.Empty(notices.List());
    }

    /// <summary>The run was started a moment ago, so the login works, whatever the last check found before that.</summary>
    [Fact]
    public async Task AnOldStatusCheck_DoesNotKeepItFromANewRun()
    {
        RunNotices notices = NewNotices();
        var status = new NoStatus { Host = NoStatus.Condition(EStatusState.Degraded, _clock.Now, EProblem.KeyRefused) };
        RunWatcher watcher = NewWatcher(notices, status);
        Ended("build", 0);
        notices.Set(Wanted("build"));
        await watcher.RunAsync(default);
        Assert.Single(_sent.Events);

        // Not known to work: the check is believed.
        Running("later");
        NewNotices().Set(Wanted("later"));
        Assert.Contains("said the check", await NewWatcher(NewNotices(), status).RunAsync(default));
        Assert.Equal(1, Count("logins"));
    }

    [Fact]
    public async Task ARunThatWaitsForInput_IsToldOnce()
    {
        RunNotices notices = NewNotices();
        RunWatcher watcher = NewWatcher(notices);
        Running("ask", "ready\nPassword for the keychain: ", quiet: 70);
        Running("busy", "ready\nPassword for the keychain: ", quiet: 5);
        Running("slow", "ready\nCompiling 12 of 40 [30%]", quiet: 600);
        Running("quiet", "Go on? [y/N] ", quiet: 600);
        foreach (string run in new[] { "ask", "busy", "slow" })
        {
            notices.Set(Wanted(run));
        }

        notices.Set(Wanted("quiet", ENotifyEnd.OnFailure));
        await watcher.RunAsync(default);
        await watcher.RunAsync(default);
        await NewWatcher(NewNotices()).RunAsync(default);

        NotificationEvent told = Assert.Single(_sent.Events);
        Assert.Equal("Build on box seems to wait for input", told.Title);
        Assert.Equal("Password for the keychain:", told.Lines[1]);
        Assert.Equal(4, notices.List().Count);

        // That it ends is another message.
        Ended("ask", 0);
        await watcher.RunAsync(default);
        Assert.Equal(2, _sent.Events.Count);
        Assert.NotEqual(_sent.Events[0].DedupKey, _sent.Events[1].DedupKey);
    }

    [Theory]
    [InlineData("Password:", true)]
    [InlineData("Overwrite? ", true)]
    [InlineData("Go on? [y/N] ", true)]
    [InlineData("Are you sure (yes/no)? ", true)]
    [InlineData("Continue (y/n)", true)]
    [InlineData("Building [####  ]", false)]
    [InlineData("Copying a -> b", false)]
    [InlineData("done:\n", false)]
    public void Questions_AreRecognized(string log, bool isQuestion) =>
        Assert.Equal(isQuestion, new RunCheck("x", ERunState.Running) { Tail = log, Quiet = TimeSpan.FromMinutes(2) }.Question != null);

    [Fact]
    public async Task TwoLooksAtTheSameTime_SendOneMessage()
    {
        RunNotices notices = NewNotices();
        RunWatcher watcher = NewWatcher(notices);
        Ended("build", 0);
        notices.Set(Wanted("build"));
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => watcher.RunAsync(default)));
        Assert.Single(_sent.Events);
    }

    [Fact]
    public async Task Paused_LetsGoOfTheConnection_AndKeepsTheList()
    {
        RunNotices notices = NewNotices();
        RunWatcher watcher = NewWatcher(notices);
        Running("build");
        notices.Set(Wanted("build"));
        BackgroundTask task = watcher.GetTasks().Single();
        await task.Run(default);
        Assert.True(_links[^1].Find("box")!.IsUp);

        task.SetEnabled!(false);
        Assert.False(watcher.GetTasks().Single().Enabled);
        await TestApp.WaitUntilAsync(() => !_links[^1].Find("box")!.IsUp);
        Assert.True(NewNotices().Paused);
        Assert.Single(NewNotices().List());
    }

    [Fact]
    public async Task AHostThatIsRenamed_IsFollowed_AndOneThatIsGoneIsTold()
    {
        RunNotices notices = NewNotices();
        notices.Set(Wanted("build"));
        notices.RenameHost("box", "crate");
        Assert.Equal("crate", Assert.Single(notices.List()).Host);
        await NewWatcher(notices).RunAsync(default);
        Assert.Contains("\"crate\" is not in the config any more", Assert.Single(_sent.Events).Lines[0]);
    }

    [Fact]
    public async Task ABrokenConfig_ChangesNothing()
    {
        RunNotices notices = NewNotices();
        notices.Set(Wanted("build"));
        _app.WriteConfig("{ nonsense");
        await NewWatcher(notices).RunAsync(default);
        Assert.Empty(_sent.Events);
        Assert.Single(notices.List());
    }

    [Fact]
    public void AHalfAnswer_IsNoAnswer()
    {
        Assert.Throws<FormatException>(() => RunCheck.ParseAll("@check\n@now 5\n@run a\n@gone\n"));
        Assert.Null(Assert.Single(RunCheck.ParseAll("Welcome\n@run no\n@check\n@now 5\n@run a\n@gone\n@done\n")).State);
    }

    /// <summary>The switch of the page: only while it runs.</summary>
    [Fact]
    public async Task TheSwitch_AsksTheHost_AndShowsInTheList()
    {
        RunNotices notices = NewNotices();
        var sessions = new RemoteSessionService(new SshCommandBuilder(_app.Config), _app.Runner, new TailService(_app.Runner), _app.Jobs, _app.Config, notices);
        Running("live");
        Ended("over", 0);

        await sessions.SetNotifyAsync("box", "live", ENotifyEnd.On, default);
        Assert.Equal(new WatchedRun("box", "live", ENotifyEnd.On, "Build", "shop"), Assert.Single(notices.List()));
        notices.Change("box", "live", run => run with { ToldWaiting = true });
        await sessions.SetNotifyAsync("box", "live", ENotifyEnd.OnFailure, default);
        Assert.True(Assert.Single(notices.List()) is { Notify: ENotifyEnd.OnFailure, ToldWaiting: true });
        Assert.Equal([("live", ENotifyEnd.OnFailure), ("over", ENotifyEnd.Off)], (await sessions.ListAsync("box", default)).Sessions.Select(session => (session.Name, session.Notify)).Order());

        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => sessions.SetNotifyAsync("box", "over", ENotifyEnd.On, default))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiException>(() => sessions.SetNotifyAsync("box", "nothing", ENotifyEnd.On, default))).Status);
        await sessions.SetNotifyAsync("box", "live", ENotifyEnd.Off, default);
        Assert.Empty(notices.List());

        // Whoever removes a run, or stops it, does not want to hear about it.
        notices.Set(Wanted("over"));
        await sessions.RemoveAsync("box", ["over"]);
        Assert.Empty(notices.List());
    }

    // ---- helpers

    private static WatchedRun Wanted(string session, ENotifyEnd notify = ENotifyEnd.On) => new("box", session, notify, "Build", "shop");

    private RunNotices NewNotices() => new(_app.Paths, NullLogger<RunNotices>.Instance);

    private RunWatcher NewWatcher(RunNotices notices, IStatusMonitor? status = null)
    {
        var ssh = new SshCommandBuilder(_app.Config);
        var links = new HostLinks(_app.Config, ssh, _app.Runner, status ?? new NoStatus(), _clock, NullLogger<HostLinks>.Instance);
        _links.Add(links);
        return new RunWatcher(notices, _app.Config, ssh, _app.Runner, links, _sent, new ConfigurationBuilder().Build(), _clock) { ConnectTime = TimeSpan.FromSeconds(1.5) };
    }

    private int Count(string file) => File.Exists(_app.PathOf(file)) ? File.ReadAllLines(_app.PathOf(file)).Length : 0;
    private string FileOf(string session, string name) => _app.PathOf($"home/.dcx-ops/runs/{session}/{name}");

    private void Running(string session, string log = "", int quiet = 0)
    {
        Directory.CreateDirectory(FileOf(session, ""));
        File.WriteAllText(FileOf(session, "info"), """{"project":"shop","script":"build","title":"Build","commandLine":"x","startedAt":"2026-01-02T03:04:05Z"}""");
        File.WriteAllText(FileOf(session, "output.log"), log);
        File.SetLastWriteTimeUtc(FileOf(session, "output.log"), DateTime.UtcNow.AddSeconds(-quiet));
        File.AppendAllText(_app.PathOf("screens"), $"\t123.{session}\t(Detached)\n");
    }

    private void Ended(string session, int exitCode, string log = "", int took = 5, int ago = 0)
    {
        Running(session, log);
        DateTime end = DateTime.UtcNow.AddSeconds(-ago);
        File.WriteAllText(FileOf(session, "exit"), $"{exitCode}\n");
        File.SetLastWriteTimeUtc(FileOf(session, "info"), end.AddSeconds(-took));
        File.SetLastWriteTimeUtc(FileOf(session, "exit"), end);
        File.WriteAllLines(_app.PathOf("screens"), File.ReadAllLines(_app.PathOf("screens")).Where(line => !Regex.IsMatch(line, $@"\.{session}\t")));
    }

    private void Program(string name, string script)
    {
        string path = _app.PathOf(name);
        File.WriteAllText(path, $"#!/usr/bin/env bash\nDIR='{_app.Root}'\n{script}\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private sealed class Recorder(IConfigStore config) : INotifier
    {
        private readonly List<NotificationEvent> _events = [];

        public IReadOnlyList<NotificationEvent> Events
        {
            get
            {
                lock (_events)
                {
                    return _events.ToList();
                }
            }
        }

        public NotificationEntry Notify(NotificationEvent notification)
        {
            lock (_events)
            {
                _events.Add(notification);
            }

            return new NotificationEntry("1", DateTime.UtcNow, notification.Severity, notification.Title);
        }

        public string Mask(string text) => SecretText.Mask(config.Config, text);
    }
}
