using System.Globalization;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Scheduling;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Main.Tests;

/// <summary>A clock that is set by hand.</summary>
public sealed class TestClock(string startUtc, string zone = "UTC") : TimeProvider
{
    public DateTime Now { get; set; } = Utc(startUtc);

    public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.FindSystemTimeZoneById(zone);
    public override DateTimeOffset GetUtcNow() => new(Now);

    public static DateTime Utc(string text) => DateTime.Parse(text, null, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
}

public sealed class SchedulerTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly TestClock _clock = new("2026-06-01 12:00");
    private readonly List<BackgroundTask> _tasks = [];

    public void Dispose() => _app.Dispose();

    // ---- the schedule ----

    [Theory]
    // Berlin is UTC+1 in winter and UTC+2 in summer; it changes on 2026-03-29 02:00 -> 03:00 and on 2026-10-25 03:00 -> 02:00.
    [InlineData("2026-06-01 00:00", "2026-06-01 01:30")]
    [InlineData("2026-06-01 01:30", "2026-06-02 01:30")]
    [InlineData("2026-01-10 12:00", "2026-01-11 02:30")]
    [InlineData("2026-03-28 12:00", "2026-03-29 01:30")]
    public void Daily_IsLocalTime(string after, string next) => Assert.Equal(TestClock.Utc(next), Next(ScheduleConfig.DailyAt("03:30"), after));

    [Fact]
    public void Daily_OnTheDaysTheClockChanges_RunsExactlyOnce()
    {
        ScheduleConfig night = ScheduleConfig.DailyAt("02:30");
        // 02:30 does not exist: the first minute after the gap, 03:00 summer time.
        Assert.Equal(TestClock.Utc("2026-03-29 01:00"), Next(night, "2026-03-28 12:00"));
        Assert.Equal(TestClock.Utc("2026-03-30 00:30"), Next(night, "2026-03-29 01:00"));
        // 02:30 comes twice: only the first one, in summer time.
        Assert.Equal(TestClock.Utc("2026-10-25 00:30"), Next(night, "2026-10-24 12:00"));
        Assert.Equal(TestClock.Utc("2026-10-26 01:30"), Next(night, "2026-10-25 00:30"));
    }

    [Fact]
    public void Weekly_AndInterval()
    {
        ScheduleConfig weekly = ScheduleConfig.WeeklyOn("09:00", DayOfWeek.Monday, DayOfWeek.Thursday);
        Assert.Equal(TestClock.Utc("2026-06-04 07:00"), Next(weekly, "2026-06-01 07:00")); // Monday 09:00 itself is over
        Assert.Equal(TestClock.Utc("2026-06-08 07:00"), Next(weekly, "2026-06-04 07:00"));
        Assert.Equal(TestClock.Utc("2026-06-08 07:00"), Next(ScheduleConfig.WeeklyOn("09:00", DayOfWeek.Monday), "2026-06-01 07:00"));
        Assert.Equal(TestClock.Utc("2026-06-01 13:00"), Next(ScheduleConfig.EveryHours(6), "2026-06-01 07:00"));
        Assert.Equal(TestClock.Utc("2026-06-01 07:05"), Next(ScheduleConfig.EveryMinutes(5), "2026-06-01 07:00"));
    }

    [Fact]
    public void Schedules_AreDescribed_Checked_AndReadFromTheConfig()
    {
        Assert.Equal("Every 5 minutes", ScheduleTimes.Describe(ScheduleConfig.EveryMinutes(5)));
        Assert.Equal("Every hour", ScheduleTimes.Describe(ScheduleConfig.EveryHours(1)));
        Assert.Equal("Every 1 hour and 30 minutes", ScheduleTimes.Describe(ScheduleConfig.EveryMinutes(90)));
        Assert.Equal("Daily at 03:30", ScheduleTimes.Describe(ScheduleConfig.DailyAt("3:30")));
        Assert.Equal("Every Monday, Friday and Sunday at 03:30", ScheduleTimes.Describe(ScheduleConfig.WeeklyOn("03:30", DayOfWeek.Sunday, DayOfWeek.Friday, DayOfWeek.Monday)));

        Assert.All(new[] { new ScheduleConfig(), ScheduleConfig.EveryMinutes(-5), ScheduleConfig.EveryHours(9000), ScheduleConfig.DailyAt("24:00"), ScheduleConfig.DailyAt(""), ScheduleConfig.WeeklyOn("03:30") }, schedule =>
        {
            Assert.NotNull(ScheduleTimes.FindProblem(schedule));
            Assert.Null(ScheduleTimes.Next(schedule, _clock.Now, TimeZoneInfo.Utc));
            Assert.Throws<ApiException>(() => ScheduleTimes.Clean(schedule));
        });

        const string json = """{"kind":"weekly","time":"03:30","days":["monday","friday"]}""";
        ScheduleConfig read = System.Text.Json.JsonSerializer.Deserialize<ScheduleConfig>(json, AppJson.Options)!;
        Assert.Equal(json, System.Text.Json.JsonSerializer.Serialize(ScheduleTimes.Clean(read), AppJson.Options));
    }

    private static DateTime? Next(ScheduleConfig schedule, string after) =>
        ScheduleTimes.Next(schedule, TestClock.Utc(after), TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"));

    // ---- the scheduler ----

    [Fact]
    public async Task Interval_RunsAgainAndAgain_AndSaysWhen()
    {
        int runs = 0;
        _tasks.Add(new BackgroundTask("a", "A", ScheduleConfig.EveryMinutes(10), _ => Task.FromResult<string?>($"run {++runs}")));
        BackgroundScheduler scheduler = Start();

        await PassAsync(scheduler, minutes: 0);
        Assert.Equal(0, runs); // a new one waits for its time
        Assert.Equal(_clock.Now.AddMinutes(10), scheduler.Get("a")!.NextRun);
        for (int minute = 0; minute < 30; minute++)
        {
            await PassAsync(scheduler, minutes: 1);
        }

        Assert.Equal(3, runs);
        BackgroundTaskInfo info = scheduler.Get("a")!;
        Assert.Equal((ETaskResult.Succeeded, "run 3"), (info.LastRun!.Result, info.LastRun.Message));
        Assert.Equal(_clock.Now.AddMinutes(10), info.NextRun);
        Assert.Null(info.RunningSince);
    }

    [Fact]
    public async Task MissedRuns_WhileTheAppWasOff_AreMadeUpForOnce()
    {
        int runs = 0;
        _tasks.Add(new BackgroundTask("nightly", "Nightly", ScheduleConfig.DailyAt("03:00"), _ => Task.FromResult<string?>($"{++runs}")));
        BackgroundScheduler first = Start();
        await PassAsync(first, minutes: 0);
        await first.StopAsync(default);

        _clock.Now = _clock.Now.AddDays(5);
        BackgroundScheduler second = Start();
        await PassAsync(second, minutes: 0);
        await PassAsync(second, minutes: 1);
        Assert.Equal(1, runs);
        Assert.Equal(TestClock.Utc("2026-06-07 03:00"), second.Get("nightly")!.NextRun);
        await second.StopAsync(default);

        // What it remembers comes from the file: nothing is due, and the last result is still known.
        BackgroundScheduler third = Start();
        await PassAsync(third, minutes: 1);
        Assert.Equal(1, runs);
        Assert.Equal("1", third.Get("nightly")!.LastRun!.Message);
    }

    [Fact]
    public async Task AfterSleeping_ItWaitsAMomentForTheNetwork_AndRunsOnce()
    {
        int runs = 0;
        _tasks.Add(new BackgroundTask("a", "A", ScheduleConfig.EveryMinutes(5), _ => Task.FromResult<string?>($"{++runs}")));
        BackgroundScheduler scheduler = Start();
        scheduler.Tick();

        _clock.Now = _clock.Now.AddHours(8);
        scheduler.Tick();
        await scheduler.WaitAsync();
        Assert.Equal(0, runs);

        for (int i = 0; i < 10; i++)
        {
            _clock.Now += BackgroundScheduler.WakeTime / 4;
            scheduler.Tick();
            await scheduler.WaitAsync();
        }

        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task ATask_DoesNotOverlapItself_NorHoldUpOthers()
    {
        int slow = 0, quick = 0;
        var gate = new TaskCompletionSource<string?>();
        _tasks.Add(new BackgroundTask("slow", "Slow", ScheduleConfig.EveryMinutes(1), _ => { slow++; return gate.Task; }));
        _tasks.Add(new BackgroundTask("quick", "Quick", ScheduleConfig.EveryMinutes(1), _ => { quick++; return Task.FromResult<string?>(null); }));
        BackgroundScheduler scheduler = Start();
        scheduler.Tick();
        for (int i = 1; i <= 3; i++)
        {
            Move(scheduler, 1);
            int wanted = i;
            await TestApp.WaitUntilAsync(() => quick == wanted && scheduler.Get("quick")!.RunningSince == null);
        }

        Assert.Equal(1, slow);
        Assert.NotNull(scheduler.Get("slow")!.RunningSince);
        Assert.Equal(409, Assert.Throws<ApiException>(() => scheduler.RunNow("slow")).Status);

        gate.SetResult("done");
        await scheduler.WaitAsync();
        Move(scheduler, 1);
        await scheduler.WaitAsync();
        Assert.Equal(2, slow);
    }

    [Fact]
    public async Task Failures_AndTimeouts_AreRecorded_AndEndNothing()
    {
        var hanging = new TaskCompletionSource<string?>();
        _tasks.Add(new BackgroundTask("fails", "Fails", ScheduleConfig.EveryMinutes(1), _ => throw new InvalidOperationException("no luck")));
        _tasks.Add(new BackgroundTask("obeys", "Obeys", ScheduleConfig.EveryMinutes(1), async token => { await Task.Delay(-1, token); return null; }) { Timeout = TimeSpan.FromMilliseconds(100) });
        _tasks.Add(new BackgroundTask("hangs", "Hangs", ScheduleConfig.EveryMinutes(1), _ => hanging.Task) { Timeout = TimeSpan.FromMilliseconds(100) });
        BackgroundScheduler scheduler = Start();
        scheduler.Tick();
        Move(scheduler, 1);
        await TestApp.WaitUntilAsync(() => scheduler.List().All(task => task.LastRun != null));

        Assert.Equal((ETaskResult.Failed, "no luck"), Of("fails"));
        Assert.Equal((ETaskResult.TimedOut, "Not finished within 0.1 seconds."), Of("obeys"));
        Assert.Equal(ETaskResult.TimedOut, Of("hangs").Result);
        Assert.Contains("does not stop", Of("hangs").Message);

        // The one that does not stop is still there, so it is not started a second time; the others are.
        await TestApp.WaitUntilAsync(() => scheduler.Get("obeys")!.RunningSince == null && scheduler.Get("fails")!.RunningSince == null);
        DateTime before = scheduler.Get("fails")!.LastRun!.StartedAt;
        Move(scheduler, 1);
        await TestApp.WaitUntilAsync(() => scheduler.Get("fails")!.LastRun!.StartedAt > before);
        Assert.NotNull(scheduler.Get("hangs")!.RunningSince);
        hanging.SetResult(null);
        await TestApp.WaitUntilAsync(() => scheduler.Get("hangs")!.RunningSince == null);

        (ETaskResult Result, string? Message) Of(string id) => (scheduler.Get(id)!.LastRun!.Result, scheduler.Get(id)!.LastRun!.Message);
    }

    [Fact]
    public async Task ARunThatTheEndOfTheAppInterrupts_RunsAtTheNextStart()
    {
        int runs = 0;
        _tasks.Add(new BackgroundTask("a", "A", ScheduleConfig.DailyAt("13:00"), async token =>
        {
            if (++runs == 1)
            {
                await Task.Delay(-1, token);
            }

            return "whole";
        }));
        BackgroundScheduler first = Start();
        first.Tick();
        _clock.Now = TestClock.Utc("2026-06-01 13:00");
        first.Tick(); // an hour without a look is a sleep
        _clock.Now += BackgroundScheduler.WakeTime;
        first.Tick();
        await TestApp.WaitUntilAsync(() => runs == 1);
        await first.StopAsync(default);
        await first.WaitAsync();
        Assert.Equal(ETaskResult.Interrupted, first.Get("a")!.LastRun!.Result);

        BackgroundScheduler second = Start();
        await PassAsync(second, minutes: 0);
        Assert.Equal((2, "whole"), (runs, second.Get("a")!.LastRun!.Message));
    }

    [Fact]
    public async Task SwitchedOff_NothingRuns_AndNothingIsMissed()
    {
        int plain = 0, atStart = 0;
        _tasks.Add(new BackgroundTask("plain", "Plain", ScheduleConfig.EveryMinutes(10), _ => Task.FromResult<string?>($"{++plain}")));
        _tasks.Add(new BackgroundTask("eager", "Eager", ScheduleConfig.EveryMinutes(10), _ => Task.FromResult<string?>($"{++atStart}")) { RunAtStart = true });
        BackgroundScheduler scheduler = Start();
        await PassAsync(scheduler, minutes: 0);
        Assert.Equal((0, 1), (plain, atStart));

        Assert.Null(scheduler.SetEnabled("plain", false).NextRun);
        scheduler.SetEnabled("eager", false);
        for (int i = 0; i < 30; i++)
        {
            await PassAsync(scheduler, minutes: 1);
        }

        Assert.Equal((0, 1), (plain, atStart));
        await scheduler.StopAsync(default);
        scheduler = Start(); // the switch is remembered
        await PassAsync(scheduler, minutes: 1);
        Assert.Equal((0, 1), (plain, atStart));

        scheduler.RunNow("plain"); // by hand it still can
        await scheduler.WaitAsync();
        Assert.Equal(1, plain);

        scheduler.SetEnabled("plain", true);
        scheduler.SetEnabled("eager", true);
        await PassAsync(scheduler, minutes: 0);
        Assert.Equal((1, 2), (plain, atStart)); // only the one that wants it runs at once
    }

    [Fact]
    public async Task TasksComeFromTheConfig_AChangedScheduleCountsFromNow()
    {
        int runs = 0;
        bool own = true;
        BackgroundTask task = new("a", "A", ScheduleConfig.DailyAt("14:00"), _ => Task.FromResult<string?>($"{++runs}")) { SetEnabled = on => own = on };
        BackgroundScheduler scheduler = Start(new Source(() => [task with { Enabled = own }]));
        await PassAsync(scheduler, minutes: 0);

        task = task with { Schedule = ScheduleConfig.DailyAt("11:00") }; // it is 12:00: that is over for today, not missed
        await PassAsync(scheduler, minutes: 1);
        Assert.Equal(0, runs);
        Assert.Equal(TestClock.Utc("2026-06-02 11:00"), scheduler.Get("a")!.NextRun);

        Assert.False(scheduler.SetEnabled("a", false).Enabled); // its own switch, not one of the scheduler
        Assert.False(own);
        Assert.Equal(404, Assert.Throws<ApiException>(() => scheduler.RunNow("b")).Status);
    }

    [Fact]
    public async Task ASourceThatFails_TakesNothingFromTheOthers()
    {
        int runs = 0;
        BackgroundScheduler scheduler = Start(new Source(() => throw new InvalidOperationException()),
            new Source(() => [new BackgroundTask("a", "A", ScheduleConfig.EveryMinutes(1), _ => Task.FromResult<string?>($"{++runs}"))]));
        await PassAsync(scheduler, minutes: 0);
        await PassAsync(scheduler, minutes: 1);
        Assert.Equal(1, runs);
    }

    private sealed class Source(Func<IEnumerable<BackgroundTask>> get) : IBackgroundTaskSource
    {
        public IEnumerable<BackgroundTask> GetTasks() => get();
    }

    /// <summary>Without its loop: only the test moves it on.</summary>
    private BackgroundScheduler Start(params IBackgroundTaskSource[] sources)
    {
        var scheduler = new BackgroundScheduler(sources.Length > 0 ? sources : [new Source(() => _tasks)], _app.Paths,
            new ConfigurationBuilder().Build(), _clock, NullLogger<BackgroundScheduler>.Instance) { StopTime = TimeSpan.FromMilliseconds(200) };
        scheduler.Load();
        return scheduler;
    }

    private void Move(BackgroundScheduler scheduler, int minutes)
    {
        _clock.Now = _clock.Now.AddMinutes(minutes);
        scheduler.Tick();
    }

    private async Task PassAsync(BackgroundScheduler scheduler, int minutes)
    {
        Move(scheduler, minutes);
        await scheduler.WaitAsync();
    }
}
