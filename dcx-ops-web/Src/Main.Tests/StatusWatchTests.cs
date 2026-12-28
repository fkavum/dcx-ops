using System.Net;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Scheduling;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Notifications;
using Main.Features.Notifications.Status;
using Main.Features.S3;
using Main.Features.Ssh;
using Main.Features.Ssh.Contracts;
using Main.Features.Status;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Main.Tests;

/// <summary>From the results of the status checks to messages, with a clock that is moved by hand.</summary>
public sealed class StatusWatchTests : IDisposable
{
    private const string Api = "endpoint/shop/prod/api", Web = "endpoint/shop/prod/web", Local = "endpoint/shop/local/dev", Host = "host/box", Db = "mysql/shop-db", Worker = "service/shop/worker", Blog = "endpoint/blog/prod/site";

    private const string Config = """
        {
          // stays
          "notifications": { "channels": [
            { "name": "Phone", "type": "telegram", "botToken": "123456789:made-up-token-for-the-tests-0123456", "chatId": "42" },
            { "name": "Team", "type": "discord", "webhookUrl": "https://discord.com/api/webhooks/1234567890/made-up-webhook-token" } ] },
          "hosts": [ { "name": "box", "address": "box.example.com", "user": "me", "notify": { "enabled": true } } ],
          "mysqlTargets": [ { "name": "shop-db", "host": "box", "mode": "container", "container": "db", "notify": { "enabled": true } } ],
          "s3": { "endpoint": "https://s3.example.com", "bucket": "dumps" },
          "projects": [
            { "id": "shop", "name": "Shop", "databases": ["shop-db"],
              "environments": [
                { "name": "local", "endpoints": [ { "name": "dev", "url": "http://localhost:8080", "notify": { "enabled": true } } ] },
                { "name": "prod", "kind": "production", "host": "box", "endpoints": [
                  { "name": "api", "url": "https://api.example.com", "notify": { "enabled": true } },
                  { "name": "web", "url": "https://www.example.com", "notify": { "enabled": true } } ] } ],
              "services": [ { "name": "worker", "notify": { "enabled": true }, "later": 1 } ] },
            { "id": "blog", "name": "Blog", "environments": [ { "name": "prod", "endpoints": [ { "name": "site", "url": "https://blog.example.com", "notify": { "enabled": true } } ] } ] } ]
        }
        """;

    private readonly TestApp _app = new();
    private readonly TestClock _clock = new("2026-06-01 12:00");
    private readonly FakeNetwork _network = new();
    private readonly Dictionary<string, StatusItem> _items;
    private readonly NotificationMutes _mutes;
    private BackgroundScheduler _scheduler;
    private NotificationLog _log;
    private Notifier _notifier;
    private StatusMonitor _monitor;
    private StatusWatch _watch;

    public StatusWatchTests()
    {
        _app.WriteConfig(Config);
        _ = _app.Store.Config; // the projects get their files
        _items = new[]
        {
            Endpoint("shop", "prod", "api"), Endpoint("shop", "prod", "web"), Endpoint("shop", "local", "dev"), Endpoint("blog", "prod", "site"),
            new StatusItem(Host, EStatusGroup.Host, "box", "ssh me@box.example.com:22") { Projects = ["shop"], Host = "box" },
            new StatusItem(Db, EStatusGroup.Database, "shop-db", "SELECT 1") { Projects = ["shop"], Host = "box", RunsIn = "prod" },
            new StatusItem(Worker, EStatusGroup.Service, "worker", "container worker-1") { Projects = ["shop"], RunsIn = "local" },
            new StatusItem("docker", EStatusGroup.Tool, "Docker", ""),
        }.ToDictionary(item => item.Id);
        _mutes = new NotificationMutes(_app.Paths, _app.Config, _clock);
        Start();
    }

    public void Dispose()
    {
        _watch.StopAsync(default).GetAwaiter().GetResult();
        _notifier.StopAsync(default).GetAwaiter().GetResult();
        _monitor.StopAsync(default).GetAwaiter().GetResult();
        _app.Dispose();
    }

    // ---- down, reminders, back ----

    [Fact]
    public async Task Down_IsToldAfterTheSecondFailure_ThenReminders_ThenBack_EachOnce()
    {
        await RoundAsync();
        await RoundAsync((Api, Off("Answers 502, expected 2xx.")));
        Assert.Empty(Sent);

        await RoundAsync((Api, Off("Answers 502, expected 2xx.")));
        NotificationEntry down = Assert.Single(Sent);
        Assert.Equal((ENotificationSeverity.Problem, "api of Shop prod is down", "shop", "prod", "api", "/projects/shop/status"), (down.Severity, down.Title, down.Project, down.Environment, down.Item, down.Page));
        Assert.Equal(["Answers 502, expected 2xx.", "Since 12:05, 2 failed checks.", "Checked with: GET https://api.example.com"], down.Lines);
        Assert.Equal([Api], down.StatusItems);
        Assert.Equal(2, down.Deliveries.Count);

        await RoundsAsync(71, (Api, Off("Answers 503, expected 2xx."))); // 5 h 55 min
        Assert.Single(Sent);
        await RoundAsync((Api, Off("Answers 503, expected 2xx.")));
        Assert.Equal("api of Shop prod is still down, for 6 hours and 5 minutes", Assert.Single(Sent.Skip(1)).Title);
        await RoundsAsync(72, (Api, Off("Answers 503, expected 2xx.")));
        Assert.Equal(3, Sent.Count);

        await RoundsAsync(3);
        NotificationEntry back = Assert.Single(Sent.Skip(3));
        Assert.Equal((ENotificationSeverity.Recovered, "api of Shop prod is back after 12 hours and 10 minutes"), (back.Severity, back.Title));
        Assert.Contains("It was down from Mon 1 Jun, 12:05 to 00:15.", back.Lines);

        // The next outage is another one.
        await RoundsAsync(2, (Api, Off("x")));
        Assert.Equal(5, Sent.Count);
    }

    [Fact]
    public async Task TheRules_AreSettings()
    {
        NewSettings().SaveRules(new StatusRulesConfig { Failures = 3, ReminderHours = 0, CertificateDays = [3, 30, 3] });
        Assert.Contains("// stays", File.ReadAllText(_app.Paths.ConfigFile));
        Assert.Equal([30, 3], _app.Store.Config.Notifications!.Status.CertificateDays);
        Assert.Equal(2, _app.Store.Config.Notifications.Channels.Count);
        await RoundAsync();
        await RoundsAsync(2, (Api, Off("x")));
        Assert.Empty(Sent);
        await RoundsAsync(200, (Api, Off("x")));
        Assert.Single(Sent); // no reminder

        foreach (StatusRulesConfig wrong in new[] { new StatusRulesConfig { Failures = 0 }, new StatusRulesConfig { ReminderHours = -1 }, new StatusRulesConfig { CertificateDays = [-2] } })
        {
            Assert.Equal(400, Assert.Throws<ApiException>(() => NewSettings().SaveRules(wrong)).Status);
        }
    }

    [Fact]
    public async Task Flapping_WithinTheWindow_IsSilent_AndChecksInQuickSuccession_AreOne()
    {
        await RoundAsync();
        for (int i = 0; i < 5; i++)
        {
            await RoundAsync((Api, Off("x")));
            await RoundAsync();
        }

        Assert.Empty(Sent);
        // An open page and the button check every few seconds.
        for (int i = 0; i < 3; i++)
        {
            await RoundAsync(TimeSpan.FromSeconds(12), (Api, Off("x")));
        }

        Assert.Empty(Sent);
        await RoundAsync(TimeSpan.FromSeconds(30), (Api, Off("x")));
        Assert.Single(Sent);
    }

    [Fact]
    public async Task TheFirstCheckEver_IsSilent_UntilItHasWorkedOnce()
    {
        await RoundsAsync(5, (Api, Off("x")), (Host, Off("x", EProblem.HostOffline)), (Db, Off("x", EProblem.HostOffline)));
        Assert.Empty(Sent);
        Assert.True(StateOf(Api).NeverWorked);
        await RoundAsync();
        Assert.Empty(Sent); // nor that it is back
        await RoundsAsync(2, (Api, Off("x")));
        Assert.Single(Sent);

        // Another target under the same name.
        _items[Web] = _items[Web] with { Target = "GET https://new.example.com" };
        await RoundsAsync(4, (Api, Off("x")), (Web, Off("x")));
        Assert.Single(Sent);
    }

    [Fact]
    public async Task SwitchedOn_WhileItIsDown_IsTold_AndSwitchedOff_ItIsForgotten()
    {
        var settings = new StatusNotifySettings(_app.Config);
        settings.Save(new StatusNotifyRequest([Api], false));
        await RoundsAsync(4, (Api, Off("x")));
        Assert.Empty(Sent);
        settings.Save(new StatusNotifyRequest([Api], true));
        await RoundAsync((Api, Off("x")));
        Assert.Equal("api of Shop prod is down", Assert.Single(Sent).Title);

        settings.Save(new StatusNotifyRequest([Api], false));
        await RoundAsync((Api, Off("x")));
        Assert.Null(StateOf(Api).DownSince);
        settings.Save(new StatusNotifyRequest([Api], true));
        await RoundAsync();
        Assert.Single(Sent);
    }

    [Theory]
    [InlineData(EStatusState.NotConfigured, null, false, false)]
    [InlineData(EStatusState.Degraded, EProblem.SshNotSetUp, false, false)]
    [InlineData(EStatusState.Degraded, EProblem.HostNotTrusted, false, false)]
    [InlineData(EStatusState.Degraded, null, false, true)] // a job of the app is starting it
    [InlineData(EStatusState.Degraded, null, true, false)] // only its certificate ends soon
    [InlineData(EStatusState.Degraded, EProblem.KeyRefused, false, false, true)]
    [InlineData(EStatusState.Degraded, null, false, false, true)] // another status code than expected
    public async Task WhatIsOnlyNotSetUp_IsNoProblem(EStatusState state, EProblem? problem, bool isWarning, bool isStarting, bool told = false)
    {
        await RoundAsync();
        await RoundsAsync(4, (Host, new StatusResult(state, "x") { Problem = problem, IsWarning = isWarning, IsStarting = isStarting }));
        Assert.Equal(told ? ["Host box has a problem"] : [], Sent.Select(entry => entry.Title));
    }

    // ---- several at once ----

    [Fact]
    public async Task AHostThatIsDown_TakesEverythingOnItWithIt()
    {
        await RoundAsync();
        (string, StatusResult)[] down =
        [
            (Host, Off("box.example.com took too long to answer.", EProblem.HostOffline)), (Db, Off("Host \"box\": box.example.com took too long to answer.", EProblem.HostOffline)),
            (Api, Off("No answer within 6 seconds.")),
        ];
        await RoundsAsync(2, down);
        NotificationEntry one = Assert.Single(Sent);
        Assert.Equal("Host box is down, which affects api of Shop prod, Database shop-db", one.Title);
        Assert.Equal(["box.example.com took too long to answer.", "Affected:", "- api of Shop prod", "- Database shop-db", "Since 12:05, 2 failed checks."], one.Lines);
        Assert.Equal(3, one.StatusItems.Count);

        // What follows later is known already; one that failed for the same reason, too.
        await RoundsAsync(3, [..down, (Web, Off("No answer within 6 seconds."))]);
        Assert.Single(Sent);
        Assert.NotNull(StateOf(Web).DownSince);

        // The host is back, one thing on it is not.
        await RoundAsync((Api, Off("Connection refused")));
        NotificationEntry back = Assert.Single(Sent.Skip(1));
        Assert.StartsWith("Host box is back after 25 minutes, with ", back.Title);
        Assert.Equal(["Still down:", "- api of Shop prod"], back.Lines.TakeLast(2));
        await RoundAsync((Api, Off("Connection refused")));
        Assert.Equal("api of Shop prod is down", Assert.Single(Sent.Skip(2)).Title);
        await RoundAsync();
        Assert.StartsWith("api of Shop prod is back", Assert.Single(Sent.Skip(3)).Title);
    }

    [Fact]
    public async Task AHostWithoutNotify_IsStillTheReason_AndDockerIsOne()
    {
        new StatusNotifySettings(_app.Config).Save(new StatusNotifyRequest([Host], false));
        await RoundAsync();
        await RoundsAsync(2, (Host, Off("no answer", EProblem.HostOffline)), (Db, Off("Host \"box\": no answer", EProblem.HostOffline)), (Api, Off("no answer")));
        Assert.Equal("Host box is down, which affects api of Shop prod, Database shop-db", Assert.Single(Sent).Title);

        await RoundAsync();
        Assert.Equal("Host box is back after 10 minutes, with api of Shop prod, Database shop-db", Sent[^1].Title);
        await RoundsAsync(2, ("docker", Off("Docker does not answer.")), (Worker, Off("Its container cannot run", EProblem.Docker)));
        Assert.Equal("Docker on this PC is down, which affects worker of Shop on this PC", Sent[^1].Title);
    }

    [Fact]
    public async Task OfOneProject_ItIsOneMessage_AndOtherProjectsHaveTheirOwn()
    {
        await RoundAsync();
        await RoundsAsync(2, (Api, Off("HTTP 502")), (Worker, Off("Stopped.")), (Blog, Off("HTTP 500")));
        Assert.Equal(["2 things of Shop are down: api (prod), worker (this PC)", "site of Blog prod is down"], Sent.Select(entry => entry.Title).Order());
        NotificationEntry shop = Sent.Single(entry => entry.Project == "shop");
        Assert.Equal(["- api (prod): HTTP 502", "- worker (this PC): Stopped."], shop.Lines.Take(2));
        await RoundAsync();
        Assert.Contains("2 things of Shop are back after 10 minutes: api (prod), worker (this PC)", Sent.Select(entry => entry.Title));
    }

    [Fact]
    public async Task OtherChannels_AreAnotherMessage()
    {
        new StatusNotifySettings(_app.Config).Save(new StatusNotifyRequest([Web], Notify: new NotifyConfig { Enabled = true, Channels = ["Team"] }));
        await RoundAsync();
        await RoundsAsync(2, (Api, Off("x")), (Web, Off("x")));
        Assert.Equal(2, Sent.Count);
        Assert.Equal(["Team"], Sent.Single(entry => entry.Item == "web").Deliveries.Select(delivery => delivery.Channel));
    }

    // ---- this PC ----

    [Fact]
    public async Task ThisPcWithoutNetwork_TellsNothing_AlsoAfterwards()
    {
        await RoundAsync();
        await RoundsAsync(2, (Blog, Off("HTTP 500"))); // really down, and told
        Assert.Single(Sent);

        (string, StatusResult)[] all = [(Api, Off("?")), (Web, Off("?")), (Blog, Off("?")), (Host, Off("?", EProblem.HostOffline)), (Db, Off("?", EProblem.HostOffline))];
        await RoundAsync([..all[..2], (Blog, Off("HTTP 500"))]); // it went away in the middle of a round, which still counted
        _network.IsOnline = false;
        await RoundsAsync(100, all);
        Assert.Single(Sent);
        Assert.NotNull(_watch.Get().OfflineSince);

        // What is on this PC is told as ever.
        await RoundsAsync(2, [..all, (Worker, Off("Stopped."))]);
        Assert.Equal("worker of Shop on this PC is down", Assert.Single(Sent.Skip(1)).Title);

        _network.IsOnline = true;
        await RoundAsync((Blog, Off("HTTP 500")), (Worker, Off("Stopped.")));
        Assert.Null(_watch.Get().OfflineSince);
        Assert.Equal(2, Sent.Count); // no burst, and no reminder at once
        await RoundAsync((Blog, Off("HTTP 500")), (Worker, Off("Stopped.")));
        Assert.Equal("site of Blog prod is still down, for 8 hours and 50 minutes", Sent[^1].Title);
    }

    [Fact]
    public async Task AfterSleep_CountingBeginsAnew()
    {
        await RoundAsync();
        await RoundAsync((Api, Off("x"))); // the first failure; then it sleeps
        _clock.Now = _clock.Now.AddHours(8);
        // A check that hung through the sleep ends before the scheduler has noticed it.
        await RoundAsync(TimeSpan.Zero, (Api, Off("No answer")), (Web, Off("No answer")));
        _scheduler.Tick();
        Assert.Equal(_clock.Now, _scheduler.WokeAt);
        await RoundAsync(TimeSpan.FromSeconds(10), (Api, Off("No answer")), (Web, Off("No answer")));
        await RoundAsync(TimeSpan.FromSeconds(60), (Api, Off("HTTP 502")), (Web, Off("HTTP 502")));
        Assert.Empty(Sent);

        await RoundAsync((Api, Off("HTTP 502")));
        Assert.Contains("Since 20:06, 2 failed checks.", Assert.Single(Sent).Lines); // not since yesterday
    }

    [Fact]
    public async Task DownBeforeSleep_IsBackOnce_AndSaysThatNobodyLooked()
    {
        await RoundAsync();
        await RoundsAsync(2, (Api, Off("x")));
        _clock.Now = _clock.Now.AddHours(8);
        _scheduler.Tick();
        await RoundAsync((Api, Off("x"))); // the reminder is due, but one failure after sleep is no proof
        Assert.Single(Sent);
        _clock.Now = _clock.Now.AddHours(3);
        _scheduler.Tick();
        await RoundAsync();
        Assert.Contains(Sent[1].Lines, line => line.StartsWith("Nothing was checked between 20:15 and now"));
        Assert.Equal(2, Sent.Count);
    }

    // ---- restarts ----

    [Fact]
    public async Task ARestart_ForgetsNothing_AndRepeatsNothing()
    {
        await RoundAsync();
        await RoundAsync((Api, Off("x")));
        Restart();
        await RoundAsync((Api, Off("x")));
        NotificationEntry down = Assert.Single(Sent); // the second one

        Restart();
        await RoundsAsync(3, (Api, Off("x")));
        Assert.Single(Sent);

        // The app ended before it could write down that it was told.
        string file = _app.PathOf("data/notifications/status.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"toldAt\": \"", "\"was\": \""));
        Restart();
        await RoundAsync((Api, Off("x")));
        Assert.Equal(down.Id, Assert.Single(Sent).Id);
        Assert.Equal(1, Sent[0].Repeats);

        Restart();
        await RoundAsync();
        Assert.StartsWith("api of Shop prod is back after ", Assert.Single(Sent.Skip(1)).Title);
    }

    [Fact]
    public async Task OffForALongTime_TheFailureBefore_DoesNotCount()
    {
        await RoundAsync();
        await RoundAsync((Api, Off("x")));
        _clock.Now = _clock.Now.AddHours(8);
        Restart();
        await RoundAsync((Api, Off("x")));
        Assert.Empty(Sent);
        await RoundAsync((Api, Off("x")));
        Assert.Single(Sent);
    }

    [Fact]
    public async Task AnInstanceWithoutBackgroundTasks_TellsNothing()
    {
        Restart(off: true);
        await RoundAsync();
        await RoundsAsync(3, (Api, Off("x")));
        Assert.Empty(Sent);
    }

    // ---- certificates ----

    [Fact]
    public async Task ACertificate_IsToldOnceForEachLimit_AndARenewedOneBeginsAnew()
    {
        DateTime ends = _clock.Now.AddDays(15.9);
        await RoundAsync((Api, Cert()));
        for (int day = 0; day < 16; day++)
        {
            _clock.Now = _clock.Now.AddDays(1);
            Restart(); // nothing depends on what is only in memory
            await RoundsAsync(3, (Api, Cert()));
        }

        Assert.Equal(["in 14 days", "in 7 days", "in 1 day"], Sent.Select(entry => entry.Title.Replace("The certificate of api (Shop prod) ends ", "")));
        Assert.All(Sent, entry => Assert.Equal((ENotificationSeverity.Problem, Api), (entry.Severity, entry.StatusItems.Single())));

        // It ended: that is down.
        await RoundsAsync(2, (Api, Off("The certificate ended on 2026-06-17.")));
        Assert.Equal("api of Shop prod is down", Sent[^1].Title);
        ends = _clock.Now.AddDays(90);
        await RoundsAsync(3, (Api, Cert()));
        Assert.Equal(5, Sent.Count); // only that it is back

        // Found late: once, not for each limit.
        ends = _clock.Now.AddDays(5.5);
        await RoundsAsync(3, (Api, Cert()));
        Assert.EndsWith("ends in 5 days", Assert.Single(Sent.Skip(5)).Title);

        StatusResult Cert() => new(EStatusState.Online, "ok") { CertificateEnds = ends, CertificateDays = NetworkProbe.DaysLeft(ends, _clock.Now) };
    }

    [Fact]
    public async Task ACertificate_HasASwitchOfItsOwn()
    {
        var settings = new StatusNotifySettings(_app.Config);
        settings.Save(new StatusNotifyRequest([Api], Notify: new NotifyConfig(), Part: ENotifyPart.Certificate));
        settings.Save(new StatusNotifyRequest([Web], Notify: null));
        settings.Save(new StatusNotifyRequest([Web], Notify: new NotifyConfig { Enabled = true, Channels = ["Team"] }, Part: ENotifyPart.Certificate));
        StatusResult soon = new(EStatusState.Degraded, "The certificate ends in 5 days.") { CertificateEnds = _clock.Now.AddDays(5.5), CertificateDays = 5, IsWarning = true };
        await RoundsAsync(4, (Api, soon), (Web, soon), (Blog, soon));
        Assert.Equal(["The certificate of site (Blog prod) ends in 5 days", "The certificate of web (Shop prod) ends in 5 days"], Sent.Select(entry => entry.Title).Order());
        Assert.Equal(["Team"], Sent.Single(entry => entry.Item == "web").Deliveries.Select(delivery => delivery.Channel));
    }

    // ---- mutes ----

    [Fact]
    public async Task Muted_AtEachLevel_ItIsOnlyInTheList_AndToldWhenTheMuteEnds()
    {
        await RoundAsync();
        _mutes.Set(new MuteRequest(null, true, 20, Api));
        Assert.Equal(404, Assert.Throws<ApiException>(() => _mutes.Set(new MuteRequest(null, true, 20, "host/nobody"))).Status);
        await RoundsAsync(3, (Api, Off("x")), (Web, Off("x")));
        Assert.Equal((null, 2), (Sent.Single(entry => entry.Item == "web").Muted, Sent.Single(entry => entry.Item == "web").Deliveries.Count));
        NotificationEntry muted = Sent.Single(entry => entry.Item == "api");
        Assert.Equal((EMuted.Item, 0, 0), (muted.Muted!.Value, muted.Deliveries.Count, muted.Repeats));
        await RoundAsync((Api, Off("x")), (Web, Off("x"))); // the maintenance is over, but it is not back
        Assert.Equal((3, "api", null), (Sent.Count, Sent[^1].Item, Sent[^1].Muted));

        _mutes.Set(new MuteRequest("blog", true));
        await RoundsAsync(2, (Blog, Off("x")));
        Assert.Equal((EMuted.Project, "blog"), (Sent[^1].Muted, Sent[^1].Project));
        await RoundAsync();
        Assert.Equal((EMuted.Project, ENotificationSeverity.Recovered), (Sent[^1].Muted, Sent[^1].Severity));

        int before = Sent.Count;
        _mutes.Set(new MuteRequest(null, true));
        await RoundsAsync(2, (Api, Off("x")));
        Assert.Equal((before + 1, EMuted.All), (Sent.Count, Sent[^1].Muted));
        _mutes.Set(new MuteRequest(null, false));
        await RoundAsync();
        Assert.Equal(before + 1, Sent.Count); // nobody was told, so nobody hears that it is back
        Assert.Equal(["shop"], new[] { "shop", "blog" }.Except(_mutes.Get().Projects.Keys)); // each mute is on its own
    }

    [Fact]
    public async Task WithoutAChannel_ItIsInTheListOnce_AndToldWhenThereIsOne()
    {
        string withChannels = File.ReadAllText(_app.Paths.ConfigFile);
        await RoundAsync();
        _app.WriteConfig(withChannels.Replace("\"channels\": [", "\"none\": ["));
        await RoundsAsync(5, (Api, Off("x")));
        Assert.Equal(("No notification channel is set up.", 0), (Assert.Single(Sent).Note, Sent[0].Repeats));
        _app.WriteConfig(withChannels);
        await RoundAsync((Api, Off("x")));
        Assert.Equal(2, Sent[^1].Deliveries.Count);
    }

    // ---- the switches ----

    [Fact]
    public void TheSwitch_IsSavedWhereTheItemIs_ForOneOrMany()
    {
        var settings = new StatusNotifySettings(_app.Config);
        string[] all = [..StatusNotifySettings.Read(_app.Store.Config).Keys];
        Assert.Equal([Local, Api, Web, Worker, Blog, Host, Db, "s3"], all);
        settings.Save(new StatusNotifyRequest([Api, Host], Notify: new NotifyConfig { Enabled = true, Channels = ["Phone"] }));
        settings.Save(new StatusNotifyRequest(all, false));
        AppConfig config = _app.Store.Config;
        Assert.All(StatusNotifySettings.Read(config).Values, place => Assert.False(place.IsOn));
        Assert.Equal((false, "Phone"), (config.FindHost("box")!.Notify!.Enabled, config.FindHost("box")!.Notify!.Channels!.Single())); // remembered
        Assert.Null(config.S3!.Notify);
        settings.Save(new StatusNotifyRequest(all, true));
        config = _app.Store.Config;
        Assert.All(StatusNotifySettings.Read(config).Values, place => Assert.True(place.IsOn));
        Assert.Equal(["Phone"], config.FindProject("shop")!.FindEnvironment("prod")!.Endpoints[0].Notify!.Channels);
        Assert.Contains("// stays", File.ReadAllText(_app.Paths.ConfigFile));
        Assert.Contains("\"later\": 1", File.ReadAllText(_app.ProjectPath("shop")));

        Assert.Equal(404, Assert.Throws<ApiException>(() => settings.Save(new StatusNotifyRequest([Api, "tool/git"], true))).Status);
        Assert.Equal(400, Assert.Throws<ApiException>(() => settings.Save(new StatusNotifyRequest([Api], Notify: new NotifyConfig { Enabled = true, Channels = ["Nobody"] }))).Status);
    }

    [Fact]
    public void TheForms_KeepIt_ChangeIt_AndSwitchItOff()
    {
        var s3 = new S3Settings(_app.Config, new S3Storage(_app.Config));
        s3.Save(new S3Form("", null, "dumps", null, null, null, Notify: new NotifyConfig { Enabled = true }));
        s3.Save(new S3Form("", null, "other", null, null, null));
        Assert.True(_app.Store.Config.S3!.Notify!.Enabled);
        s3.Save(new S3Form("", null, "other", null, null, null, Notify: new NotifyConfig()));
        Assert.Null(_app.Store.Config.S3!.Notify);

        var form = System.Text.Json.Nodes.JsonNode.Parse("""{ "notify": { "enabled": true, "channels": ["Team"] }, "certificateNotify": { "enabled": false } }""")!.AsObject();
        _app.NewEditor().Update("shop", ["environments", "prod", "endpoints", "api"], form, false);
        EndpointConfig api = _app.Store.Config.FindProject("shop")!.FindEnvironment("prod")!.Endpoints[0];
        Assert.Equal((true, "Team", false), (api.Notify!.Enabled, api.Notify.Channels!.Single(), api.CertificateNotify!.Enabled));
        form = System.Text.Json.Nodes.JsonNode.Parse("""{ "notify": { "channels": null } }""")!.AsObject();
        _app.NewEditor().Update("shop", ["environments", "prod", "endpoints", "api"], form, false);
        Assert.Null(_app.Store.Config.FindProject("shop")!.FindEnvironment("prod")!.Endpoints[0].Notify!.Channels);
    }

    [Fact]
    public async Task ARun_TellsWhenItEnds_ButNotWhenItIsCancelled()
    {
        var notices = new JobEndNotices(_app.Jobs, _notifier);
        JobInfo good = Start("sleep 0.3"), bad = Start("sleep 0.3; exit 3"), quiet = Start("sleep 0.3"), cancelled = Start("sleep 20");
        foreach (JobInfo job in new[] { good, bad, quiet, cancelled })
        {
            Assert.True(notices.Set(job.Id, true).Enabled);
        }

        notices.Set(quiet.Id, false);
        Assert.Equal((true, false), (notices.Get(good.Id).Enabled, notices.Get(quiet.Id).Enabled));
        await _app.Jobs.CancelAsync(cancelled.Id);
        await TestApp.WaitUntilAsync(() => Sent.Count == 2 && _app.Jobs.Get(quiet.Id)!.State.IsFinished());
        Assert.Equal([ENotificationSeverity.Problem, ENotificationSeverity.Info], Sent.Select(entry => entry.Severity).Order());
        Assert.Contains("It ended with exit code 3.", Sent.Single(entry => entry.Severity == ENotificationSeverity.Problem).Lines);
        Assert.Matches("^sleep 0.3 is done after ", Sent.Single(entry => entry.Severity == ENotificationSeverity.Info).Title);
        Assert.Equal(409, Assert.Throws<ApiException>(() => notices.Set(good.Id, true)).Status);
        Assert.False(notices.Get(good.Id).Enabled);

        JobInfo Start(string script) => _app.Jobs.Start(new JobRequest("script", script) { Pipeline = TestApp.Bash(script) });
    }

    // ---- helpers ----

    /// <summary>Oldest first.</summary>
    private List<NotificationEntry> Sent => _log.List().Reverse().ToList();

    private StatusNotifyItem StateOf(string id) => _watch.Get().Items.Single(item => item.Id == id);

    private static StatusItem Endpoint(string project, string environment, string name) =>
        new(StatusItem.EndpointId(project, environment, name), EStatusGroup.Endpoint, name, $"GET https://{name}.example.com") { Projects = [project], Environment = environment, RunsIn = environment };

    private static StatusResult Off(string reason, EProblem? problem = null) => new(EStatusState.Offline, reason) { Problem = problem };

    /// <summary>5 minutes later everything is checked; what is not named works.</summary>
    private Task RoundAsync(params (string Id, StatusResult Result)[] results) => RoundAsync(TimeSpan.FromMinutes(5), results);

    private async Task RoundsAsync(int count, params (string Id, StatusResult Result)[] results)
    {
        for (int i = 0; i < count; i++)
        {
            await RoundAsync(results);
        }
    }

    private async Task RoundAsync(TimeSpan later, params (string Id, StatusResult Result)[] results)
    {
        if (_first)
        {
            (_first, later) = (false, TimeSpan.Zero);
        }

        // The ticks of the scheduler: it takes a jump for sleep.
        for (DateTime end = _clock.Now + later; _clock.Now < end;)
        {
            _clock.Now = _clock.Now.AddSeconds(Math.Min(30, (end - _clock.Now).TotalSeconds));
            _scheduler.Tick();
        }

        foreach (StatusItem item in _items.Values)
        {
            StatusResult result = results.FirstOrDefault(result => result.Id == item.Id).Result ?? new StatusResult(EStatusState.Online, "Works.");
            _monitor.Observe(item, result with { CheckedAt = _clock.Now });
        }

        _monitor.Settle();
        await _watch.WaitAsync();
    }

    private bool _first = true;

    private void Restart(bool off = false)
    {
        _watch.StopAsync(default).GetAwaiter().GetResult();
        _notifier.StopAsync(default).GetAwaiter().GetResult();
        _monitor.StopAsync(default).GetAwaiter().GetResult();
        Start(off);
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_scheduler), nameof(_log), nameof(_notifier), nameof(_monitor), nameof(_watch))]
    private void Start(bool off = false)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["DCX_OPS_BACKGROUND"] = off ? "off" : null }).Build();
        _scheduler = new BackgroundScheduler([], _app.Paths, configuration, _clock, NullLogger<BackgroundScheduler>.Instance);
        _scheduler.Tick();
        _log = new NotificationLog(_app.Paths, NullLogger<NotificationLog>.Instance);
        _notifier = new Notifier(_app.Config, new ChannelSender(new HttpClient(new Accepting())), _log, _mutes, _clock, configuration, NullLogger<Notifier>.Instance, (_, _) => Task.CompletedTask);
        _monitor = new StatusMonitor(() => _items.Values, _app.Paths, NullLogger<StatusMonitor>.Instance);
        _watch = new StatusWatch(_monitor, _app.Config, _notifier, _mutes, _scheduler, _network, _app.Paths, _clock, NullLogger<StatusWatch>.Instance);
    }

    private NotificationSettings NewSettings() => new(_app.Config, _notifier);

    private sealed class FakeNetwork : IConnectivity
    {
        public bool IsOnline { get; set; } = true;
        public Task<bool> IsOnlineAsync(CancellationToken cancellationToken) => Task.FromResult(IsOnline);
    }

    /// <summary>Every provider says yes.</summary>
    private sealed class Accepting : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{ "ok": true }""") });
    }
}
