using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Scheduling;
using Main.Core.Streams;
using Main.Features.Logs;
using Main.Features.Logs.Alerts;
using Main.Features.Notifications;
using Main.Features.Ssh;
using Main.Features.Status;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Main.Tests;

/// <summary>A PC where nothing was checked yet, unless a test says so.</summary>
public sealed class NoStatus : IStatusMonitor
{
    public StatusCondition? Host { get; set; }
    public List<Action<StatusCondition>> Listeners { get; } = [];

    public IReadOnlyList<StatusCondition> GetStates() => Host == null ? [] : [Host];
    public StatusCondition? Find(string itemId) => Host?.Item.Id == itemId ? Host : null;
    public IDisposable OnChange(Action<StatusChange> handler) => new CancellationTokenSource();
    public IDisposable OnSettled(Action<IReadOnlyList<StatusCondition>> handler) => new CancellationTokenSource();

    public IDisposable OnCheck(Action<StatusCondition> handler)
    {
        Listeners.Add(handler);
        return new CancellationTokenSource();
    }

    public static StatusCondition Condition(EStatusState state, DateTime at, EProblem? problem = null) =>
        new(new StatusItem("host/box", EStatusGroup.Host, "box", "ssh me@box.example.com:22") { Host = "box" }, state, "said the check", problem, at, at, 1, null);
}

public sealed class LogAlertTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly TestClock _clock = new("2026-06-01 12:00");
    private readonly Sent _sent = new();
    private readonly List<IDisposable> _open = [];

    public void Dispose()
    {
        _open.ForEach(item => item.Dispose());
        _app.Dispose();
    }

    /// <summary>Takes the messages instead of sending them.</summary>
    private sealed class Sent : INotifier
    {
        public List<NotificationEvent> Events { get; } = [];
        public EMuted? Muted { get; set; }
        public string Secret { get; init; } = "s3cret-word";

        public NotificationEntry Notify(NotificationEvent notification)
        {
            lock (Events)
            {
                if (Muted == null)
                {
                    Events.Add(notification);
                }

                return new NotificationEntry(Events.Count.ToString(), DateTime.UtcNow, notification.Severity, notification.Title)
                {
                    Muted = Muted, Deliveries = Muted != null ? [] : [new NotificationDelivery("Phone", EChannelType.Telegram, EDeliveryState.Queued)],
                };
            }
        }

        public string Mask(string text) => text.Replace(Secret, "***");
        public string TextOf(int index) => string.Join('\n', Events[index].Lines);
    }

    // ---- patterns ----

    [Theory]
    [InlineData("error", false, false, "An ERROR here", 3)]
    [InlineData("error", false, true, "An ERROR here", null)]
    [InlineData("a.c", false, false, "abc", null)]
    [InlineData("a.c", true, false, "xABC", 1)]
    [InlineData(@"\s5\d\d\s", true, false, "GET / 502 12", 5)]
    [InlineData(@"(?<!no )error", true, false, "no error", null)]
    [InlineData(@"(?<!no )error", true, false, "an error", 3)]
    public void Pattern_FindsTextOrExpression(string text, bool regex, bool matchCase, string line, int? index)
    {
        Assert.Null(LogPattern.FindProblem(text, regex, matchCase));
        Assert.Equal(index, new LogPattern(text, regex, matchCase).Find(line)?.Index);
    }

    [Theory]
    [InlineData("(", "not a regular expression")]
    [InlineData("a*", "matches every line")]
    [InlineData(@"(?=a)(a+)+$", "very long")]
    [InlineData(@"(\w+\s?)+(?!x)$", "very long")]
    [InlineData(@"(.)(.*)*\1z", "very long")]
    public void Pattern_ThatCannotBeUsed_IsRefused(string text, string problem) => Assert.Contains(problem, LogPattern.FindProblem(text, true, false));

    [Fact]
    public void Pattern_ThatWouldExplode_IsQuickHere_OrStopsInTime()
    {
        // A classic trap, which the engine without going back takes in its stride.
        Assert.Null(LogPattern.FindProblem("(a+)+$", true, false));
        var watch = Stopwatch.StartNew();
        Assert.Null(new LogPattern("(a+)+$", true, false).Find(new string('a', 16_000) + "!"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.Elapsed}");

        // One that needs the other engine ends with an exception instead of never.
        watch.Restart();
        Assert.Throws<RegexMatchTimeoutException>(() => new LogPattern("(?=a)(a+)+$", true, false).Find(new string('a', 5000) + "!"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.Elapsed}");
    }

    // ---- lines ----

    [Theory]
    [InlineData("\u001b[31mred\u001b[0m \u001b[1;38;5;200mERR\u001b[mOR", "red ERROR")]
    [InlineData("\u001b]0;title\aafter \u001b]8;;http://a.example\u001b\\link", "after link")]
    [InlineData("10%\r20%\rdone\t!", "10% 20% done\t!")]
    [InlineData("a\u0000\u0001b\u007f\ufffdc", "abc")]
    [InlineData("cut \u001b[3", "cut ")]
    [InlineData("plain äöü 漢字", "plain äöü 漢字")]
    public void Clean_LeavesWhatOneReads(string raw, string expected) => Assert.Equal(expected, LogText.Clean(raw));

    [Fact]
    public void LineReader_KeepsTheBeginningOfAnEndlessLine_AndGoesOn()
    {
        List<string> lines = [];
        var reader = new LineReader(lines.Add);
        byte[] block = Encoding.UTF8.GetBytes(new string('x', 1024 * 1024));
        for (int i = 0; i < 20; i++)
        {
            reader.Write(block);
        }

        reader.Write("\r\nnext\n"u8);
        reader.Write([0xff, 0xfe, (byte)'a', (byte)'\n', (byte)'r', (byte)'e']);
        reader.Write("st"u8);
        Assert.Equal([16 * 1024, 4, 3], lines.Select(line => line.Length));
        reader.Flush();
        Assert.Equal("rest", lines[^1]);
    }

    [Fact]
    public void LineMerger_NeverPutsOneOutputIntoALineOfTheOther()
    {
        var output = new MemoryOutputWriter();
        var merger = new LineMerger(output);
        IOutputWriter a = merger.NewWriter(), b = merger.NewWriter();
        a.Write("one\ntw"u8);
        b.Write("err\n"u8);
        a.Write("o\n"u8);
        Assert.Equal("one\nerr\ntwo\n", output.ToString());
    }

    [Fact]
    public void RemoteLineFilter_TakesOutWhatTheCommandSays_WhereverItIsCut()
    {
        const string sent = "\u001es 2026-06-01T12:00:00Z\nline 1\n\u001eh\nlong \u001eh\nline\nown \u001e sign\n";
        for (int size = 1; size < sent.Length; size++)
        {
            string? clock = null;
            var output = new MemoryOutputWriter();
            var filter = new RemoteLineFilter(output, time => clock = time);
            foreach (byte[] piece in Encoding.UTF8.GetBytes(sent).Chunk(size))
            {
                filter.Write(piece);
            }

            Assert.Equal("line 1\nlong line\nown \u001e sign\n", output.ToString());
            Assert.Equal("2026-06-01T12:00:00Z", clock);
        }
    }

    // ---- when there is a message ----

    [Fact]
    public void Counter_Threshold_Window_Silence_AndOneSummary()
    {
        var counter = new AlertCounter(3, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10));
        DateTime start = _clock.Now;
        DateTime At(double minutes) => start.AddMinutes(minutes);

        Assert.Equal(EHit.Counted, counter.Add(At(0)).Kind);
        Assert.Equal(EHit.Counted, counter.Add(At(1)).Kind);
        Assert.Equal(2, counter.Add(At(5.5)).Count); // the first is out of the window
        Hit alert = counter.Add(At(5.9));
        Assert.Equal((EHit.Alert, 3, At(1)), (alert.Kind, alert.Count, alert.Since));

        for (int i = 0; i < 40; i++)
        {
            Assert.Equal(EHit.Held, counter.Add(At(6)).Kind);
        }

        Assert.Null(counter.FindDue(At(15.8)));
        Hit due = counter.FindDue(At(15.9))!.Value;
        Assert.Equal((40, At(6)), (due.Count, due.Since));

        // The summary begins the next silence; what was not enough for a message is forgotten at its end.
        Assert.Equal(EHit.Held, counter.Add(At(16)).Kind);
        Assert.Null(counter.FindDue(At(26)));
        Assert.Equal(EHit.Counted, counter.Add(At(26)).Kind);
    }

    [Fact]
    public void Burst_IsOneMessageWithContext_AndOneSummary()
    {
        (SourceMatcher matcher, AlertStore store) = NewMatcher(new LogAlertConfig { Name = "Errors", Pattern = "error", Ignore = "harmless", Notify = new NotifyConfig { Enabled = true, Channels = ["Phone"] } });
        for (int i = 1; i <= 5; i++)
        {
            matcher.Add("", $"info {i}");
        }

        matcher.Add("", "a harmless error");
        matcher.Add("", "\u001b[31mError\u001b[0m 1, password is s3cret-word");
        Assert.Empty(_sent.Events); // waits for the lines after it
        for (int i = 2; i <= 200; i++)
        {
            matcher.Add("", $"error {i}");
        }

        NotificationEvent message = Assert.Single(_sent.Events);
        Assert.Equal("Errors: web of Shop (prod)", message.Title);
        Assert.Equal("  info 4\n  info 5\n  a harmless error\n▶ Error 1, password is ***\n  error 2\n  error 3\n  error 4\n\nAt 12:00:00.", _sent.TextOf(0));
        Assert.Equal(("shop", "prod", "web / docker", ENotificationSeverity.Problem), (message.Project, message.Environment, message.Item, message.Severity));
        Assert.Equal(["Phone"], message.Channels);

        Pass(TimeSpan.FromMinutes(9.9), matcher);
        Assert.Single(_sent.Events);
        Pass(TimeSpan.FromMinutes(0.2), matcher);
        Pass(TimeSpan.FromMinutes(30), matcher);
        Assert.Equal(2, _sent.Events.Count);
        Assert.EndsWith(", 199 more", _sent.Events[1].Title);
        Assert.Contains("error 200", _sent.TextOf(1));
        Assert.Equal(_sent.Events[0].DedupKey, _sent.Events[1].DedupKey);
        Assert.True(message.RepeatAfter < TimeSpan.FromMinutes(10));

        // Not all 200 are kept, and nothing secret.
        IReadOnlyList<AlertMatch> kept = store.GetMatches("shop", "Errors");
        Assert.Equal((EMatchOutcome.Summary, 199), (kept[0].Outcome, kept[0].Count));
        Assert.Single(kept, match => match.Outcome == EMatchOutcome.Alerted);
        Assert.InRange(kept.Count, 10, 30);
        Assert.DoesNotContain(kept, match => match.Line.Contains("s3cret"));
    }

    [Fact]
    public void AMatchWithoutFurtherLines_IsSentAfterAMoment()
    {
        (SourceMatcher matcher, _) = NewMatcher(new LogAlertConfig { Name = "E", Pattern = "error", Notify = On });
        matcher.Add("", "error");
        matcher.Tick();
        Assert.Empty(_sent.Events);
        Pass(TimeSpan.FromSeconds(2), matcher);
        Assert.Single(_sent.Events);
    }

    [Fact]
    public void Muted_OrWithoutNotify_IsOnlyKept()
    {
        LogAlertConfig loud = new() { Name = "loud", Pattern = "error", Notify = On }, quiet = new() { Name = "quiet", Pattern = "error" };
        (SourceMatcher matcher, AlertStore store) = NewMatcher(loud, quiet);
        store.SetMute("shop", "loud", new AlertStore.RuleMute(_clock.Now.AddMinutes(30)));
        matcher.Add("", "error 1");
        Pass(TimeSpan.FromSeconds(3), matcher);
        Assert.Empty(_sent.Events);
        Assert.Equal(EMatchOutcome.Muted, Assert.Single(store.GetMatches("shop", "loud")).Outcome);
        Assert.Equal(EMatchOutcome.NotSent, Assert.Single(store.GetMatches("shop", "quiet")).Outcome);

        // The first one after the mute is told at once.
        Pass(TimeSpan.FromMinutes(30), matcher);
        matcher.Add("", "error 2");
        Pass(TimeSpan.FromSeconds(3), matcher);
        Assert.Contains("error 2", _sent.TextOf(0));

        _sent.Muted = EMuted.Project;
        Pass(TimeSpan.FromMinutes(11), matcher);
        matcher.Add("", "error 3");
        Pass(TimeSpan.FromSeconds(3), matcher);
        Assert.Equal(EMatchOutcome.Muted, store.GetMatches("shop", "loud")[0].Outcome);
    }

    [Fact]
    public void ASlowExpression_IsSwitchedOff_AndHoldsUpNothing()
    {
        // Refused in a form; a file edited by hand never gets here either, so this is the last defence.
        (SourceMatcher matcher, _) = NewMatcher(new LogAlertConfig { Name = "slow", Pattern = "(?=a)(a+)+$", Regex = true, Notify = On }, new LogAlertConfig { Name = "good", Pattern = "end", Notify = On });
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 100; i++)
        {
            matcher.Add("", new string('a', 5000) + "!");
        }

        matcher.Add("", "the end");
        Pass(TimeSpan.FromSeconds(3), matcher);
        Assert.Equal(["slow"], matcher.GetSuspended());
        Assert.StartsWith("good:", Assert.Single(_sent.Events).Title);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    [Fact]
    public void AChangedRule_BeginsAgain_AnotherOneGoesOn()
    {
        LogAlertConfig a = new() { Name = "a", Pattern = "x", Count = 2, Notify = On }, b = new() { Name = "b", Pattern = "x", Count = 2, Notify = On };
        (SourceMatcher matcher, _) = NewMatcher(a, b);
        matcher.Add("", "x");
        matcher.SetRules([new LogAlertConfig { Name = "a", Pattern = "x", Count = 2, Severity = ELogAlertSeverity.Info, Notify = On }, new LogAlertConfig { Name = "b", Pattern = "x", Count = 2, MatchCase = true, Notify = On }]);
        matcher.Add("", "x");
        Pass(TimeSpan.FromSeconds(3), matcher);
        NotificationEvent only = Assert.Single(_sent.Events);
        Assert.StartsWith("a:", only.Title);
        Assert.Equal(ENotificationSeverity.Info, only.Severity);
    }

    [Fact]
    public void Matches_AreCapped_AndMessagesStayLonger_AlsoAfterARestart()
    {
        AlertStore store = NewStore();
        for (int i = 0; i < 1000; i++)
        {
            store.Add("shop", "r", new AlertMatch(_clock.Now.AddSeconds(i), "web", "prod", "docker", null, $"line {i}", i % 100 == 0 ? EMatchOutcome.Alerted : EMatchOutcome.Held, 1));
        }

        IReadOnlyList<AlertMatch> kept = store.GetMatches("shop", "r");
        Assert.Equal(AlertStore.MaxQuiet + 10, kept.Count);
        Assert.Equal(10, kept.Count(match => match.Outcome == EMatchOutcome.Alerted));
        Assert.Equal("line 999", kept[0].Line);
        store.Rename("shop", "r", "new");
        store.Dispose();
        Assert.Equal(AlertStore.MaxQuiet + 10, NewStore().GetMatches("shop", "new").Count);
    }

    // ---- watching ----

    [Fact]
    public async Task Watcher_OneFollowerForSeveralRules_StartsAndStopsWithThem_AndDoesNotRepeatAfterARestart()
    {
        string log = _app.PathOf("web.log");
        File.WriteAllText(log, "error from before\n");
        WriteProject("""{ "name": "a", "pattern": "error", "notify": { "enabled": true } }, { "name": "b", "pattern": "error|fatal", "regex": true, "service": "web" }""");
        LogWatcher watcher = NewWatcher(out AlertStore store);
        await watcher.StartAsync(default);
        await ConnectedAsync(watcher);
        (SourceWatcher only, SourceMatcher matcher) = Assert.Single(watcher.GetWatched());
        Assert.Equal(["a", "b"], matcher.GetRules());
        await Task.Delay(700);

        File.AppendAllText(log, "error now\n");
        await TestApp.WaitUntilAsync(() => store.GetMatches("shop", "b").Count == 1);
        Assert.Equal(1, only.LineCount);
        Assert.DoesNotContain(store.GetMatches("shop", "b"), match => match.Line.Contains("before"));

        // The next day's file, from its first line.
        string next = _app.PathOf("web-2.log");
        File.WriteAllText(next, "fatal in the new file\n");
        await TestApp.WaitUntilAsync(() => store.GetMatches("shop", "b").Count == 2);
        Assert.Equal(1, only.Starts);

        // While the app is off a line comes. It is seen afterwards, and the others not again.
        await watcher.StopAsync(default);
        File.AppendAllText(log, "error while it was off\n");
        LogWatcher second = NewWatcher(out AlertStore storeAfter);
        await second.StartAsync(default);
        await TestApp.WaitUntilAsync(() => storeAfter.GetMatches("shop", "b").Count == 3);
        await Task.Delay(700);
        Assert.Equal(["error while it was off", "fatal in the new file", "error now"], storeAfter.GetMatches("shop", "b").Select(match => match.Line));
        Assert.Equal(1, second.GetWatched()[0].Watcher.LineCount);

        // A new name keeps what is known; without rules nothing is followed.
        WriteProject("""{ "name": "a", "pattern": "error", "enabled": false }, { "name": "c", "pattern": "error|fatal", "regex": true, "service": "web" }""");
        await TestApp.WaitUntilAsync(() => storeAfter.GetMatches("shop", "c").Count == 3);
        storeAfter.Paused = true;
        await TestApp.WaitUntilAsync(() => second.GetWatched().Count == 0);

        // What happens in a pause is no news after it.
        File.AppendAllText(log, "error in the pause\n");
        storeAfter.Paused = false;
        await ConnectedAsync(second);
        await Task.Delay(1000);
        Assert.Equal(3, storeAfter.GetMatches("shop", "c").Count);
        await second.StopAsync(default);
    }

    [Fact]
    public async Task Containers_GoOnAfterTheLastLine_WhenTheyWereRestarted()
    {
        // A docker that shows a file, as "docker logs -f -t --since" would, and ends when the container does.
        string docker = FakeProgram("docker", """
            echo "$*" >> "$DIR/calls"
            while [ $# -gt 1 ]; do [ "$1" = --since ] && since=$2; [ "$1" = --tail ] && tail=$2; shift; done
            [ -f "$DIR/up" ] || { echo "Error response from daemon: No such container: $1" >&2; exit 1; }
            n=0; while [ -f "$DIR/up" ]; do
              total=$(wc -l < "$DIR/lines"); while [ $n -lt $total ]; do n=$((n + 1)); line=$(sed -n ${n}p "$DIR/lines"); [ "${line%% *}" \< "$since" ] || echo "$line"; done; sleep 0.1
            done
            """);
        string lines = _app.PathOf("lines"), up = _app.PathOf("up");
        int second = 0;
        File.WriteAllText(lines, "2020-01-01T00:00:00.000000001Z error long ago\n");
        WriteProject("""{ "name": "a", "pattern": "error" }""", source: """{ "name": "docker" }""", tools: $$"""{ "docker": "{{docker}}" }""");
        LogWatcher watcher = NewWatcher(out AlertStore store);
        await watcher.StartAsync(default);
        await TestApp.WaitUntilAsync(() => watcher.GetWatched().Any(item => item.Watcher.Status.State == EWatchState.Waiting));
        Assert.Contains("No such container", watcher.GetWatched()[0].Watcher.Status.Reason);

        File.WriteAllText(up, "");
        await ConnectedAsync(watcher);
        File.AppendAllText(lines, Stamped("error 1") + Stamped("error 2"));
        await TestApp.WaitUntilAsync(() => store.GetMatches("shop", "a").Count == 2);

        File.Delete(up);
        await TestApp.WaitUntilAsync(() => watcher.GetWatched()[0].Watcher.Status.State == EWatchState.Waiting);
        Assert.Contains("not running", watcher.GetWatched()[0].Watcher.Status.Reason);
        File.AppendAllText(lines, Stamped("error 3 while nobody looked"));
        File.WriteAllText(up, "");
        await TestApp.WaitUntilAsync(() => store.GetMatches("shop", "a").Count == 3);
        await Task.Delay(500);
        Assert.Equal(["error 3 while nobody looked", "error 2", "error 1"], store.GetMatches("shop", "a").Select(match => match.Line));
        await watcher.StopAsync(default);

        string Stamped(string text) => $"{DateTime.UtcNow.AddSeconds(++second):yyyy-MM-ddTHH:mm:ss.fffffff}00Z {text}\n";
    }

    [Fact]
    public async Task RemoteLogs_ShareOneLogin_AndGoOnWhereTheyWereWhenItBreaks()
    {
        FakeSsh();
        string log = _app.PathOf("far.log"), other = _app.PathOf("other.log");
        File.WriteAllText(log, "error from before\n");
        File.WriteAllText(other, "");
        WriteProject("""{ "name": "a", "pattern": "error" }""", source: $$"""{ "name": "one", "type": "file", "path": "{{log}}" }, { "name": "two", "type": "file", "path": "{{other}}" }""", remote: true);
        LogWatcher watcher = NewWatcher(out AlertStore store);
        await watcher.StartAsync(default);
        await ConnectedAsync(watcher);
        Assert.Equal(2, watcher.GetWatched().Count);
        Assert.Equal(1, Logins());
        File.AppendAllText(log, "error 1\n");
        File.AppendAllText(other, "error 2\n");
        await TestApp.WaitUntilAsync(() => store.GetMatches("shop", "a").Count == 2);

        // The connection breaks for all of them, and something is written meanwhile.
        File.WriteAllText(_app.PathOf("break"), "");
        await TestApp.WaitUntilAsync(() => watcher.GetWatched().All(item => item.Watcher.Status.State is EWatchState.Waiting));
        File.AppendAllText(log, "error 3\n");
        await Task.Delay(1200);
        File.Delete(_app.PathOf("break"));
        watcher.TryNow();
        await TestApp.WaitUntilAsync(() => store.GetMatches("shop", "a").Count == 3);
        await Task.Delay(1200);
        Assert.Equal(["error 1", "error 2", "error 3"], store.GetMatches("shop", "a").Select(match => match.Line).Order());
        await watcher.StopAsync(default);
    }

    [Fact]
    public async Task ARefusedLogin_IsNotRepeated_UntilACheckFindsTheHost()
    {
        FakeSsh();
        File.WriteAllText(_app.PathOf("refuse"), "");
        WriteProject("""{ "name": "a", "pattern": "error" }""", source: $$"""{ "name": "one", "type": "file", "path": "{{_app.PathOf("far.log")}}" }""", remote: true);
        LogWatcher watcher = NewWatcher(out _, _clock);
        await watcher.StartAsync(default);
        await TestApp.WaitUntilAsync(() => watcher.GetWatched().Any(item => item.Watcher.Status.State == EWatchState.Failed));
        WatchStatus status = watcher.GetWatched()[0].Watcher.Status;
        Assert.Contains("does not have the app's public key", status.Reason);
        Assert.Equal(_clock.Now.AddHours(1), status.NextTry);
        await Task.Delay(3000);
        Assert.Equal(1, Logins());

        File.Delete(_app.PathOf("refuse"));
        _status.Listeners.ForEach(tell => tell(NoStatus.Condition(EStatusState.Online, _clock.Now)));
        await ConnectedAsync(watcher);
        Assert.Equal(2, Logins());
        await watcher.StopAsync(default);
    }

    [Fact]
    public void Retry_WaitsLonger_AndBelievesTheStatusChecks()
    {
        var retry = new LinkRetry();
        DateTime now = _clock.Now;
        int tries = 0;
        for (DateTime end = now.AddHours(1); now < end; now = now.AddSeconds(1))
        {
            if (retry.FindReasonToWait(now, null) == null)
            {
                tries++;
                retry.Failed(now, EProblem.HostOffline);
            }
        }

        Assert.InRange(tries, 14, 18); // 5, 15, 30 s, 1, 2 min, then every 5

        // Known to be offline: not even that.
        var other = new LinkRetry();
        Assert.Equal("said the check", other.FindReasonToWait(now, NoStatus.Condition(EStatusState.Offline, now.AddMinutes(-5))));
        Assert.Null(other.FindReasonToWait(now, NoStatus.Condition(EStatusState.Offline, now.AddMinutes(-11))));
        Assert.Equal("said the check", other.FindReasonToWait(now, NoStatus.Condition(EStatusState.Degraded, now.AddMinutes(-50), EProblem.KeyRefused)));
        Assert.Null(other.FindReasonToWait(now, NoStatus.Condition(EStatusState.Online, now)));
        other.TryNow();
        Assert.Null(other.FindReasonToWait(now, NoStatus.Condition(EStatusState.Offline, now)));
    }

    // ---- reading back, and trying a rule ----

    [Fact]
    public async Task History_GoesBackThroughAFile_ThenThroughThoseOfOtherDays()
    {
        File.WriteAllText(_app.PathOf("w-2026-05-30.log"), "a1\na2\n");
        File.WriteAllText(_app.PathOf("w-2026-05-31.log"), "b1\nb2\nb3");
        string today = _app.PathOf($"w-{DateTime.Now:yyyy-MM-dd}.log");
        File.WriteAllText(today, "c1\nc2\nc3\nc4\n");
        File.SetLastWriteTimeUtc(_app.PathOf("w-2026-05-30.log"), DateTime.UtcNow.AddDays(-2));
        File.SetLastWriteTimeUtc(_app.PathOf("w-2026-05-31.log"), DateTime.UtcNow.AddDays(-1));
        FakeSsh();
        foreach (bool remote in new[] { false, true })
        {
            WriteProject("", source: $$"""{ "name": "one", "type": "file", "path": "{{_app.PathOf("w-%DATE:yyyy-MM-dd%.log")}}" }""", remote: remote);
            LogPlace place = LogPlace.All(_app.Store.Config.Projects[0]).Single();
            LogHistory history = NewHistory();
            List<string> read = [];
            LogCursor? cursor = null;
            LogPart part;
            int steps = 0;
            do
            {
                part = await history.ReadAsync(place, cursor, 2, default);
                read.InsertRange(0, part.Lines);
                cursor = new LogCursor(File: part.File, Offset: part.Offset);
            }
            while (!part.AtStart && ++steps < 20);

            Assert.Equal(["a1", "a2", "b1", "b2", "b3", "c1", "c2", "c3", "c4"], read);
        }
    }

    [Fact]
    public async Task Tester_SaysWhatMatches_AndWhetherThereWouldBeAMessage()
    {
        File.WriteAllText(_app.PathOf("web.log"), "ok\n\u001b[31mError\u001b[0m 1\nerror 2 (harmless)\nerror 3\n");
        WriteProject("");
        var tester = new RuleTester(_app.Config, NewHistory());

        TriedRule pasted = await TryAsync("""{ "pattern": "error", "ignore": "harmless" }""", ["Error 1", "fine", "a harmless error"]);
        Assert.Equal((1, 1, 1), (pasted.Matches, pasted.Ignored, pasted.Alerts));
        Assert.Equal((true, 0, 5), (pasted.Lines[0].Matches, pasted.Lines[0].Start, pasted.Lines[0].Length));

        TriedRule real = await TryAsync("""{ "pattern": "error \\d", "regex": true, "count": 3 }""", null);
        Assert.Equal((4, 3), (real.Lines.Count, real.Matches));
        Assert.Null(real.Alerts); // no times in there
        Assert.Equal(0, (await TryAsync("""{ "pattern": "error", "count": 9 }""", null)).Alerts);

        ApiException refused = await Assert.ThrowsAsync<ApiException>(() => TryAsync("""{ "pattern": "(", "regex": true }""", []));
        Assert.Equal("pattern", Assert.Single(refused.Fields!).Field);

        Task<TriedRule> TryAsync(string rule, IReadOnlyList<string>? lines) =>
            tester.TryAsync(new TryRuleRequest("shop", (JsonObject)JsonNode.Parse(rule)!, lines, "web", "local", "file"), default);
    }

    // ---- the config ----

    [Fact]
    public void Rules_AreChecked_FollowNames_AndHoldWhatTheyNeed()
    {
        WriteProject("""{ "name": "one", "service": "web", "environment": "local", "source": "file", "pattern": "x", "later": 1 }""");
        var editor = _app.NewEditor();
        Assert.Equal(["pattern"], Refused("""{ "pattern": "(", "regex": true }"""));
        Assert.Equal([null], Refused("""{ "service": null }""")); // not about what was sent
        Assert.Equal(["service"], Refused("""{ "service": "nobody", "source": null }"""));
        Assert.Equal(["cooldownMinutes", "count"], Refused("""{ "count": 0, "cooldownMinutes": 99999 }"""));

        editor.Update("shop", ["services", "web", "environments", "local", "logSources", "file"], Json("""{ "name": "main" }"""), false);
        editor.Update("shop", ["services", "web"], Json("""{ "name": "www" }"""), false);
        LogAlertConfig rule = _app.Store.Config.Projects[0].LogAlerts[0];
        Assert.Equal(("www", "main", true, 1, 10), (rule.Service, rule.Source, rule.Enabled, rule.Count, rule.CooldownMinutes));
        Assert.Contains("later", File.ReadAllText(_app.ProjectPath("shop")));

        Assert.Equal(["logAlerts/one"], Assert.Throws<ApiException>(() => editor.Remove("shop", ["services", "www", "environments", "local", "logSources", "main"], false)).UsedBy);
        Assert.Contains("logAlerts/one", Assert.Throws<ApiException>(() => editor.Remove("shop", ["services", "www"], false)).UsedBy!);
        editor.Remove("shop", ["logAlerts", "one"], false);
        Assert.Empty(_app.Store.Config.Projects[0].LogAlerts);

        IEnumerable<string?> Refused(string form) => Assert.Throws<ApiException>(() => editor.Update("shop", ["logAlerts", "one"], Json(form), true)).Fields!.Select(field => field.Field).Order();
        static JsonObject Json(string text) => (JsonObject)JsonNode.Parse(text)!;
    }

    [Fact]
    public async Task Api_PausesMutesAndLists_AndTheSchedulerKnowsTheSwitch()
    {
        WriteProject("""{ "name": "ab? c", "pattern": "x" }""");
        using WebApplicationFactory<Program> factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            foreach ((string key, string? value) in _app.Settings)
            {
                builder.UseSetting(key, value);
            }
        });
        HttpClient client = factory.CreateClient();
        JsonNode muted = await SendAsync("mute", """{ "project": "shop", "rule": "ab? c", "muted": true, "minutes": 5 }""");
        Assert.NotNull(muted["rules"]![0]!["muted"]!["until"]);
        Assert.True((bool)muted["isOff"]!); // as the tests want it
        Assert.True((bool)(await SendAsync("paused", """{ "paused": true }"""))["paused"]!);
        JsonNode tasks = JsonNode.Parse(await client.GetStringAsync("/api/background"))!["tasks"]!;
        Assert.False((bool)tasks.AsArray().Single(task => (string?)task!["id"] == "log-alerts")!["enabled"]!);
        Assert.Equal("[]", await client.GetStringAsync("/api/logs/alerts/matches?project=shop&rule=ab%3F%20c"));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await client.PutAsync("/api/logs/alerts/mute", Json("""{ "project": "shop", "rule": "no", "muted": true }"""))).StatusCode);

        async Task<JsonNode> SendAsync(string path, string body) => JsonNode.Parse(await (await client.PutAsync($"/api/logs/alerts/{path}", Json(body))).Content.ReadAsStringAsync())!;
        static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");
    }

    // ---- help ----

    private static NotifyConfig On => new() { Enabled = true };
    private readonly NoStatus _status = new();

    private (SourceMatcher, AlertStore) NewMatcher(params LogAlertConfig[] rules)
    {
        AlertStore store = NewStore();
        var source = new LogSourceConfig { Name = "docker" };
        var service = new ServiceConfig { Name = "web", Environments = [new ServiceEnvironmentConfig { Environment = "prod", Container = "web-1", LogSources = [source] }] };
        var environment = new EnvironmentConfig { Name = "prod" };
        var matcher = new SourceMatcher(new LogPlace(new ProjectConfig { Id = "shop", Name = "Shop", Environments = [environment], Services = [service] }, service, environment, source), _sent, store, _clock);
        matcher.SetRules(rules);
        return (matcher, store);
    }

    private void Pass(TimeSpan time, SourceMatcher matcher)
    {
        _clock.Now += time;
        matcher.Tick();
    }

    private AlertStore NewStore()
    {
        var store = new AlertStore(_app.Paths, NullLogger<AlertStore>.Instance);
        _open.Add(store);
        return store;
    }

    private HostLinks NewLinks(TimeProvider? time = null)
    {
        var links = new HostLinks(_app.Config, new SshCommandBuilder(_app.Config), _app.Runner, _status, time ?? TimeProvider.System, NullLogger<HostLinks>.Instance);
        _open.Add(links);
        return links;
    }

    private LogHistory NewHistory() => new(_app.Config, _app.Tools, new SshCommandBuilder(_app.Config), _app.Runner, NewLinks());

    private LogWatcher NewWatcher(out AlertStore store, TimeProvider? time = null) => new(_app.Config, _app.Tools, new SshCommandBuilder(_app.Config), _app.Runner, NewLinks(time), _sent, store = NewStore(), _status,
        new ConfigurationBuilder().Build(), time ?? TimeProvider.System, NullLogger<LogWatcher>.Instance) { Shorten = _ => TimeSpan.FromMilliseconds(200) };

    private static Task ConnectedAsync(LogWatcher watcher) => TestApp.WaitUntilAsync(() => watcher.GetWatched() is { Count: > 0 } all && all.All(item => item.Watcher.Status.State == EWatchState.Connected));

    private void WriteProject(string rules, string? source = null, bool remote = false, string tools = "{}")
    {
        source ??= $$"""{ "name": "file", "type": "file", "path": "{{_app.PathOf("web*.log")}}" }""";
        if (!File.Exists(_app.Paths.ConfigFile) || !File.ReadAllText(_app.Paths.ConfigFile).Contains("\"ssh\": \"" + _app.Root))
        {
            _app.WriteConfig($$"""{ "projectsRoot": "{{_app.Root}}", "ssh": { "dir": "{{_app.FakeSshDir()}}" }, "hosts": [ { "name": "box", "address": "box.example.com", "user": "me" } ], "tools": {{tools}}, "projects": [ { "id": "shop" } ] }""");
        }

        string environment = remote ? "far" : "local";
        _app.WriteProject("shop", $$"""
            { "id": "shop", "name": "Shop", "environments": [ { "name": "local", "kind": "local" }, { "name": "far", "host": "box" } ],
              "services": [ { "name": "web", "environments": [ { "environment": "{{environment}}", "container": "web-1", "logSources": [ {{source}} ] } ] } ],
              "logAlerts": [ {{rules}} ] }
            """);
    }

    private string FakeProgram(string name, string script)
    {
        string path = _app.PathOf($"fake-{name}");
        File.WriteAllText(path, $"#!/usr/bin/env bash\nDIR='{_app.Root}'\n{script}\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    /// <summary>An ssh that runs the command here. The file "break" ends every connection, "refuse" refuses the login.</summary>
    private void FakeSsh()
    {
        string path = FakeProgram("ssh", """
            case "$*" in *ControlMaster=yes*) echo login >> "$DIR/logins" ;; esac
            [ -f "$DIR/refuse" ] && { echo "me@box.example.com: Permission denied (publickey)." >&2; exit 255; }
            [ -f "$DIR/break" ] && { echo "ssh: connect to host box.example.com port 22: Connection refused" >&2; exit 255; }
            bash -c "${@: -1}" & child=$!
            while kill -0 $child 2>/dev/null; do [ -f "$DIR/break" ] && { pkill -P $child; kill $child; exit 255; }; sleep 0.1; done
            wait $child
            """);
        _app.WriteConfig($$"""{ "projectsRoot": "{{_app.Root}}", "tools": { "ssh": "{{path}}" }, "ssh": { "dir": "{{_app.FakeSshDir()}}" }, "hosts": [ { "name": "box", "address": "box.example.com", "user": "me" } ], "projects": [ { "id": "shop" } ] }""");
    }

    private int Logins() => File.Exists(_app.PathOf("logins")) ? File.ReadAllLines(_app.PathOf("logins")).Length : 0;
}
