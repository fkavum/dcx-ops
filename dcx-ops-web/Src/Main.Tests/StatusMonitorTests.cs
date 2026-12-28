using Main.Core.Config;
using Main.Core.Scheduling;
using Main.Features.Status;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Main.Tests;

/// <summary>The checks in the background, and what other features hear about them.</summary>
public sealed class StatusMonitorTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly List<StatusChange> _changes = [];
    private readonly List<StatusCondition> _checks = [];
    private string _target = "GET /";
    private StatusResult _result = new(EStatusState.Online, "ok") { CertificateDays = 60 };

    public void Dispose() => _app.Dispose();

    private StatusItem Item => new("endpoint/shop/prod/api", EStatusGroup.Endpoint, "api", _target) { Projects = ["shop"], Environment = "prod", RunsIn = "prod" };

    [Fact]
    public async Task ADownAndAnUp_AreOneChangeEach()
    {
        StatusMonitor monitor = NewMonitor();
        using var board = NewBoard(monitor);
        await RoundsAsync(board, 2);
        StatusChange first = Assert.Single(_changes);
        Assert.Equal((null, EStatusState.Online, 60), (first.Previous, first.State, first.CertificateDays));

        _result = new StatusResult(EStatusState.Offline, "HTTP 502");
        await RoundsAsync(board, 3);
        StatusChange down = Assert.Single(_changes.Skip(1));
        Assert.Equal(("endpoint/shop/prod/api", "shop", "prod", EStatusGroup.Endpoint), (down.ItemId, down.Project, down.Environment, down.Kind));
        Assert.Equal((EStatusState.Online, EStatusState.Offline, "HTTP 502", 1), (down.Previous, down.State, down.Reason, down.Failures));
        Assert.Equal(first.At, down.PreviousSince);
        StatusCondition state = Assert.Single(monitor.GetStates());
        Assert.Equal((EStatusState.Offline, 3, down.At), (state.State, state.Failures, state.Since));

        _result = new StatusResult(EStatusState.Online, "ok") { CertificateDays = 59 };
        await RoundsAsync(board, 2);
        StatusChange up = Assert.Single(_changes.Skip(2));
        Assert.Equal((EStatusState.Offline, EStatusState.Online, 3, 0), (up.Previous, up.State, up.PreviousFailures, up.Failures));
        Assert.Equal(59, monitor.Find("endpoint/shop/prod/api")!.CertificateDays);
        Assert.Equal(7, _checks.Count); // every check, changed or not
        Assert.Equal([0, 0, 1, 2, 3, 0, 0], _checks.Select(check => check.Failures));
    }

    [Fact]
    public async Task ARound_IsOneCall_AfterAllItsChecks()
    {
        List<IReadOnlyList<StatusCondition>> rounds = [];
        var items = Enumerable.Range(1, 5).Select(i => new StatusItem($"host/{i}", EStatusGroup.Host, $"{i}", "")).ToList();
        var monitor = new StatusMonitor(() => items, _app.Paths, NullLogger<StatusMonitor>.Instance);
        using IDisposable subscription = monitor.OnSettled(rounds.Add);
        using var board = new StatusBoard(() => items.Select((item, i) => StatusCheck.For(item, async token =>
        {
            await Task.Delay(i * 10, token);
            return new StatusResult(i == 0 ? EStatusState.Unknown : EStatusState.Offline, "x");
        })).ToList(), monitor: monitor);
        await RoundsAsync(board, 2);
        Assert.Equal([4, 4], rounds.Select(round => round.Count)); // what could not tell is not in it
        Assert.All(rounds[1], state => Assert.Equal(2, state.Failures));
    }

    [Fact]
    public async Task ACheckThatCannotTell_ChangesNothing()
    {
        StatusMonitor monitor = NewMonitor();
        using var board = NewBoard(monitor);
        await RoundsAsync(board, 1);
        _result = new StatusResult(EStatusState.Unknown, "?");
        await RoundsAsync(board, 2);
        _result = new StatusResult(EStatusState.Online, "ok");
        await RoundsAsync(board, 1);
        Assert.Single(_changes);
    }

    [Fact]
    public async Task AfterARestart_ItGoesOnWhereItWas_AndAnotherTargetBeginsAnew()
    {
        StatusMonitor before = NewMonitor();
        using (var board = NewBoard(before))
        {
            await RoundsAsync(board, 1);
            await before.StopAsync(default);
        }

        _result = new StatusResult(EStatusState.Offline, "gone");
        StatusMonitor after = NewMonitor();
        using var next = NewBoard(after);
        Assert.Equal(EStatusState.Online, after.Find("endpoint/shop/prod/api")!.State);
        await RoundsAsync(next, 1);
        Assert.Equal(EStatusState.Online, _changes[^1].Previous); // it went down while the app was off

        _target = "GET /health";
        Assert.Empty(after.GetStates());
        await RoundsAsync(next, 1);
        Assert.Equal((null, 1), (_changes[^1].Previous, _changes[^1].Failures));
        await after.StopAsync(default);
    }

    [Fact]
    public async Task AListener_ThatFails_HurtsNobody_AndOneThatLeftHearsNothing()
    {
        StatusMonitor monitor = NewMonitor();
        int heard = 0;
        monitor.OnChange(_ => throw new InvalidOperationException("oops"));
        IDisposable leaving = monitor.OnChange(_ => heard++);
        monitor.OnChange(_ => heard += 10);
        leaving.Dispose();
        using var board = NewBoard(monitor);
        await RoundsAsync(board, 1);
        Assert.Equal(10, heard);
        Assert.Equal(EStatusState.Online, board.GetAll()[0].Result!.State);
    }

    [Fact]
    public async Task ARound_LeavesOutWhatHasAPause_AndAPageAsksOnlyForThisPcAndWhatIsNew()
    {
        int refused = 0, local = 0;
        List<StatusCheck> checks =
        [
            StatusCheck.For(new StatusItem("host/a", EStatusGroup.Host, "a", ""), _ => { refused++; return Task.FromResult(new StatusResult(EStatusState.Degraded, "refused") { AutomaticPause = TimeSpan.FromHours(1), CheckedAt = DateTime.UtcNow.AddMinutes(-10) }); }),
            StatusCheck.For(new StatusItem("docker", EStatusGroup.Tool, "Docker", ""), _ => { local++; return Task.FromResult(new StatusResult(EStatusState.Online, "") { CheckedAt = DateTime.UtcNow.AddMinutes(-10) }); }, isLocal: true),
        ];
        using var board = new StatusBoard(() => checks);
        Assert.Equal("1 online, 1 degraded", await board.RunRoundAsync(default));
        await board.RunRoundAsync(default);
        Assert.Equal((1, 2), (refused, local));

        int added = 0;
        checks.Add(StatusCheck.For(new StatusItem("host/b", EStatusGroup.Host, "b", ""), _ => { added++; return Task.FromResult(new StatusResult(EStatusState.Online, "") { CheckedAt = DateTime.UtcNow.AddMinutes(-10) }); }));
        for (int i = 0; i < 2; i++)
        {
            board.Check(new CheckRequest(MaxAgeSeconds: 0, FromPage: true));
            await board.WaitAsync();
        }

        Assert.Equal((1, 4, 1), (refused, local, added)); // what is new is looked at once
    }

    [Fact]
    public async Task Rounds_AreConfigured_Paused_AndRunByTheScheduler()
    {
        _app.WriteConfig("""{ "statusChecks": { "later": 1 }, "ssh": {} }""");
        var clock = new TestClock("2026-06-01 12:00");
        StatusMonitor monitor = NewMonitor();
        using var board = NewBoard(monitor);
        var scheduler = new BackgroundScheduler([new StatusRoundsTask(_app.Config, board)], _app.Paths, new ConfigurationBuilder().Build(), clock, NullLogger<BackgroundScheduler>.Instance);
        var rounds = new StatusRoundsService(_app.Config, scheduler);
        Assert.Equal("Every 5 minutes", rounds.Get().ScheduleText);

        await PassAsync(0); // at the start, without waiting
        Assert.Equal("1 online", rounds.Get().LastRound!.Message);
        Assert.Equal(clock.Now.AddMinutes(5), rounds.Get().NextRound);

        rounds.Set(new RoundsRequest(ScheduleConfig.EveryMinutes(1)));
        Assert.Contains("\"later\": 1", File.ReadAllText(_app.Paths.ConfigFile));
        DateTime last = rounds.Get().LastRound!.StartedAt;
        await PassAsync(1);
        await PassAsync(1);
        Assert.Equal(last.AddMinutes(2), rounds.Get().LastRound!.StartedAt);

        Assert.True(rounds.Set(new RoundsRequest(Paused: true)).Paused);
        await PassAsync(1);
        Assert.Equal((last.AddMinutes(2), null), (rounds.Get().LastRound!.StartedAt, rounds.Get().NextRound));
        rounds.Set(new RoundsRequest(Paused: false));
        await PassAsync(0);
        Assert.Equal(clock.Now, rounds.Get().LastRound!.StartedAt); // at once

        async Task PassAsync(int minutes)
        {
            clock.Now = clock.Now.AddMinutes(minutes);
            scheduler.Tick();
            await scheduler.WaitAsync();
        }
    }

    private StatusMonitor NewMonitor()
    {
        var monitor = new StatusMonitor(() => [Item], _app.Paths, NullLogger<StatusMonitor>.Instance);
        monitor.OnChange(_changes.Add);
        monitor.OnCheck(_checks.Add);
        return monitor;
    }

    private StatusBoard NewBoard(StatusMonitor monitor) => new(() => [StatusCheck.For(Item, _ => Task.FromResult(_result with { CheckedAt = DateTime.UtcNow }))], monitor: monitor);

    private static async Task RoundsAsync(StatusBoard board, int count)
    {
        for (int i = 0; i < count; i++)
        {
            board.Check(new CheckRequest());
            await board.WaitAsync();
        }
    }
}
