using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Notifications;
using Main.Features.S3;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Main.Tests;

/// <summary>Needs a bot of yours: DCX_OPS_TEST_TELEGRAM="token|chat id".</summary>
public sealed class TelegramFactAttribute : FactAttribute
{
    public static readonly string? Login = Environment.GetEnvironmentVariable("DCX_OPS_TEST_TELEGRAM");

    public TelegramFactAttribute() => Skip = Login?.Contains('|') == true ? null : "DCX_OPS_TEST_TELEGRAM is not set.";
}

public sealed class NotificationTests : IDisposable
{
    private const string Token = "123456789:made-up-token-for-the-tests-0123456";
    private const string Webhook = "https://discord.com/api/webhooks/1234567890/made-up-webhook-token";

    private const string Config = $$"""
        {
          // stays
          "notifications": { "channels": [
            { "name": "Phone", "type": "telegram", "botToken": "{{Token}}", "chatId": "42", "later": 1 },
            { "name": "Team", "type": "discord", "webhookUrl": "{{Webhook}}" },
            { "name": "Old", "type": "telegram", "enabled": false, "botToken": "{{Token}}", "chatId": "43" } ] },
          "projects": [ { "id": "shop", "name": "Shop", "environments": [ { "name": "prod", "endpoints": [
            { "name": "api", "url": "https://api.example.com", "notify": { "enabled": true, "channels": ["Phone"] } } ] } ] } ],
          "hosts": [ { "name": "box", "address": "box.example.com", "user": "me", "notify": { "enabled": true, "channels": ["Phone", "Team"] } } ]
        }
        """;

    private readonly TestApp _app = new();
    private readonly TestClock _clock = new("2026-06-01 12:00");
    private readonly FakeProviders _providers = new();
    private readonly List<TimeSpan> _waits = [];
    private readonly NotificationMutes _mutes;
    private readonly NotificationLog _log;
    private readonly Notifier _notifier;

    public NotificationTests()
    {
        _app.WriteConfig(Config);
        _mutes = new NotificationMutes(_app.Paths, _app.Config, _clock);
        _log = new NotificationLog(_app.Paths, NullLogger<NotificationLog>.Instance);
        _notifier = NewNotifier(_log);
    }

    public void Dispose()
    {
        _notifier.StopAsync(default).GetAwaiter().GetResult();
        _app.Dispose();
    }

    // ---- what a message looks like ----

    [Fact]
    public async Task Telegram_GetsEscapedHtml_AndDiscordEscapedMarkup()
    {
        NotificationEntry entry = _notifier.Notify(new NotificationEvent(ENotificationSeverity.Problem, "a < b & c_d *e* `f`")
        {
            Lines = ["<b>no tag</b>", "# no heading, https://api.example.com/some_path_x?a=1"], Project = "shop", Environment = "prod", Item = "api", Page = "/projects/shop/status",
        });
        await SentAsync(entry.Id);

        JsonNode telegram = _providers.Bodies("telegram").Single();
        Assert.Equal(("42", "HTML"), (telegram["chat_id"]!.ToString(), telegram["parse_mode"]!.ToString()));
        Assert.Equal("""
            <b>🔴 a &lt; b &amp; c_d *e* `f`</b>
            Shop · prod · api
            &lt;b&gt;no tag&lt;/b&gt;
            # no heading, https://api.example.com/some_path_x?a=1
            http://localhost:20700/projects/shop/status
            """.ReplaceLineEndings("\n"), telegram["text"]!.ToString());

        JsonNode discord = _providers.Bodies("discord").Single();
        JsonNode embed = discord["embeds"]![0]!;
        Assert.Equal(@"🔴 a \< b & c\_d \*e\* \`f\`", embed["title"]!.ToString());
        Assert.Equal("Shop · prod · api\n\\<b>no tag\\</b>\n\\# no heading, https://api.example.com/some_path_x?a=1", embed["description"]!.ToString());
        Assert.Equal("http://localhost:20700/projects/shop/status", embed["footer"]!["text"]!.ToString());
        Assert.Empty(discord["allowed_mentions"]!["parse"]!.AsArray());
    }

    [Fact]
    public void LongTexts_AreSplitAtLines_AndCutAtTheEnd_WithinTheLimitsOfTheProviders()
    {
        AppConfig config = _app.Store.Config;
        List<string> lines = Enumerable.Range(1, 2000).Select(i => $"line {i} <&_*").ToList();
        var entry = new NotificationEntry("x", _clock.Now, ENotificationSeverity.Info, MessageText.CleanTitle(new string('*', 1000))) { Lines = MessageText.CleanLines(lines), Page = "/general/status" };

        Assert.InRange(entry.Lines.Sum(line => line.Length + 1), 5000, MessageText.MaxText + 100);
        Assert.Matches(@"^… \d+ more lines left out$", entry.Lines[^1]);

        IReadOnlyList<MessagePart> telegram = MessageText.ForTelegram(entry, config, "http://localhost:20700"), discord = MessageText.ForDiscord(entry, config, "http://localhost:20700");
        Assert.Equal(2, telegram.Count);
        Assert.All(telegram, part => Assert.InRange(WebUtility.HtmlDecode(part.Title + part.Body + part.Footer).Length, 1, 4000));
        Assert.All(discord, part => Assert.True(part.Title.Length <= 256 && part.Body.Length <= 4096));
        Assert.Contains("(1/2)", telegram[0].Title);
        Assert.Equal([null, "http://localhost:20700/general/status"], telegram.Select(part => part.Footer));
        // Nothing is lost or cut within a line.
        Assert.Equal(entry.Lines, string.Join('\n', telegram.Select(part => WebUtility.HtmlDecode(part.Body))).Split('\n'));

        // One endless line, of signs that are two characters each.
        List<string> parts = MessageText.Split([string.Concat(Enumerable.Repeat("🔴", 50))], 33);
        Assert.All(parts, part => Assert.InRange(part.Length, 1, 33));
        Assert.All(parts, part => Assert.Equal(part, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(part))));
        Assert.Equal(100, parts.Sum(part => part.Length));
        Assert.Equal([""], MessageText.Split([], 10));
        Assert.Equal("a b", MessageText.CleanTitle("a\r\n\u0007 b"));
    }

    // ---- delivery ----

    [Fact]
    public async Task Failures_AreExplained_AndOnlyPassingOnesAreTriedAgain()
    {
        _providers.Telegram = count => count switch
        {
            1 => (429, """{"ok":false,"error_code":429,"description":"Too Many Requests: retry after 7","parameters":{"retry_after":7}}"""),
            2 => (502, "<html>bad gateway</html>"),
            _ => (200, """{"ok":true}"""),
        };
        _providers.Discord = _ => (404, """{"message":"Unknown Webhook","code":10015}""");
        NotificationEntry entry = await SentAsync(_notifier.Notify(new NotificationEvent(ENotificationSeverity.Info, "hello")).Id);

        NotificationDelivery phone = entry.Deliveries.Single(delivery => delivery.Channel == "Phone"), team = entry.Deliveries.Single(delivery => delivery.Channel == "Team");
        Assert.Equal((EDeliveryState.Sent, 3, null), (phone.State, phone.Attempts, phone.Error));
        Assert.Equal((EDeliveryState.Failed, 1), (team.State, team.Attempts));
        Assert.Contains("does not know this webhook (Unknown Webhook)", team.Error);
        lock (_waits)
        {
            Assert.Contains(TimeSpan.FromSeconds(7), _waits); // what Telegram asked for
            Assert.Contains(Notifier.Waits[1], _waits);
        }

        // Again, only where it failed.
        _providers.Discord = _ => (200, "{}");
        _notifier.Resend(entry.Id);
        entry = await SentAsync(entry.Id);
        Assert.All(entry.Deliveries, delivery => Assert.Equal(EDeliveryState.Sent, delivery.State));
        Assert.Equal(3, _providers.Bodies("telegram").Count);
        Assert.Equal(409, Assert.Throws<ApiException>(() => _notifier.Resend(entry.Id)).Status);
    }

    [Theory]
    [InlineData(429, """{"message":"You are being rate limited.","retry_after":1.5,"global":false}""", 1.5)]
    [InlineData(429, "", 5)]
    public async Task Discord_SaysHowLongToWait(int status, string body, double seconds)
    {
        _providers.Discord = _ => (status, body);
        SendResult result = await _providers.NewSender().SendAsync(_app.Store.Config.Notifications!.FindChannel("Team")!, new MessagePart("t", "", null), ENotificationSeverity.Info, default);
        Assert.Equal((true, TimeSpan.FromSeconds(seconds)), (result.MayRetry, result.RetryAfter));
    }

    [Theory]
    [InlineData(401, "Unauthorized", "does not know this bot token")]
    [InlineData(404, "Not Found", "does not know this bot token")]
    [InlineData(400, "Bad Request: chat not found", "write any message to it first")]
    [InlineData(403, "Forbidden: bot was blocked by the user", "press Start")]
    public async Task Telegram_Test_SaysWhatIsWrong(int status, string description, string expected)
    {
        _providers.Telegram = _ => (status, $$"""{"ok":false,"error_code":{{status}},"description":"{{description}}"}""");
        ChannelTestResult result = await NewSettings().TestAsync(new ChannelRequest("Phone", new ChannelForm("Phone", EChannelType.Telegram, false, SecretMask.Mask, "42")), default);
        Assert.False(result.Ok);
        Assert.Contains(expected, result.Message);
        Assert.Contains(description, result.Message);
        Assert.Equal(EDeliveryState.Failed, _log.List()[0].Deliveries[0].State);
    }

    [Fact]
    public async Task ADeadNetwork_IsGivenUpInTheEnd_WithoutTheTokenInAnyText()
    {
        _providers.Telegram = _ => throw new HttpRequestException("x", new IOException("no route"));
        NotificationEntry entry = await SentAsync(_notifier.Notify(new NotificationEvent(ENotificationSeverity.Info, "hello") { Channels = ["Phone"] }).Id);
        NotificationDelivery delivery = Assert.Single(entry.Deliveries);
        Assert.Equal((EDeliveryState.Failed, Notifier.Waits.Length + 1), (delivery.State, delivery.Attempts));
        Assert.Contains("Telegram cannot be reached: no route", delivery.Error);
        await _notifier.StopAsync(default);
        Assert.DoesNotContain(Token, File.ReadAllText(LogFile));
    }

    [Fact]
    public async Task TheCallerNeverWaits_NorFails_AndTheQueueIsBounded()
    {
        var gate = new TaskCompletionSource();
        _providers.Gate = gate.Task;
        List<NotificationEntry> entries = Enumerable.Range(0, Notifier.MaxWaiting + 20)
            .Select(i => _notifier.Notify(new NotificationEvent(ENotificationSeverity.Info, $"{i}") { Channels = ["Phone"] })).ToList();

        int refused = _log.List().Count(entry => entry.Deliveries[0].Error?.Contains("are waiting") == true);
        Assert.InRange(refused, 19, 20); // one may be on its way already
        gate.SetResult();
        await SentAsync(entries[0].Id);

        // Whatever is given to it.
        Assert.Equal("(no title)", _notifier.Notify(new NotificationEvent(ENotificationSeverity.Info, "")).Title);
        Assert.NotNull(_notifier.Notify(new NotificationEvent(ENotificationSeverity.Info, null!) { Lines = null! }));
        _app.WriteConfig("{ broken");
        Assert.NotNull(_notifier.Notify(new NotificationEvent(ENotificationSeverity.Info, "x")).Note);
    }

    [Fact]
    public async Task ChosenChannels_AndTheOnesThatAreOff()
    {
        Assert.Equal(["Phone", "Team"], Channels(null));
        Assert.Equal(["Phone", "Team"], Channels([]));
        Assert.Equal(["Team"], Channels(["Team"]));
        Assert.Empty(Channels(["Old"]));
        Assert.Contains("Old", _log.List()[0].Note);
        Assert.Null(((INotifier)_notifier).Notify((NotifyConfig?)null, new NotificationEvent(ENotificationSeverity.Info, "x")));
        Assert.Null(((INotifier)_notifier).Notify(new NotifyConfig(), new NotificationEvent(ENotificationSeverity.Info, "x")));
        Assert.Single(((INotifier)_notifier).Notify(new NotifyConfig { Enabled = true, Channels = ["Phone"] }, new NotificationEvent(ENotificationSeverity.Info, "x"))!.Deliveries);

        _app.WriteConfig("{}");
        Assert.Equal("No notification channel is set up.", _notifier.Notify(new NotificationEvent(ENotificationSeverity.Info, "x")).Note);
        await Task.CompletedTask;

        IEnumerable<string> Channels(string[]? names) => _notifier.Notify(new NotificationEvent(ENotificationSeverity.Info, "x") { Channels = names }).Deliveries.Select(delivery => delivery.Channel);
    }

    /// <summary>Three messages to a real chat. Telegram answers with the text as the reader sees it, and entities where it found markup.</summary>
    [TelegramFact]
    public async Task RealTelegram_ShowsEveryCharacter_AndTakesTheLongestMessage()
    {
        string[] login = TelegramFactAttribute.Login!.Split('|');
        _app.WriteConfig(new JsonObject
        {
            ["notifications"] = new JsonObject { ["channels"] = new JsonArray(new JsonObject { ["name"] = "Real", ["type"] = "telegram", ["botToken"] = login[0], ["chatId"] = login[1] }) },
        }.ToJsonString());
        var answers = new RecordingHandler();
        var log = new NotificationLog(_app.Paths, NullLogger<NotificationLog>.Instance);
        var notifier = new Notifier(_app.Config, new ChannelSender(new HttpClient(answers)), log, _mutes, _clock, new ConfigurationBuilder().Build(), NullLogger<Notifier>.Instance);
        string[] odd = ["a < b && c > d, &amp; <b>bold?</b> </code>", "snake_case *star* _under_ `tick` ```block``` ~x~ ||y||", @"[a](b) \back\ #h > quote 🔴 é ü 漢"];
        string first = notifier.Notify(new NotificationEvent(ENotificationSeverity.Problem, "TEST <&_*`> odd characters") { Lines = odd, Page = "/general/status" }).Id;
        List<string> lines = Enumerable.Range(1, 400).Select(i => $"TEST line {i} of a long message <&>").ToList();
        string second = notifier.Notify(new NotificationEvent(ENotificationSeverity.Info, "TEST long message") { Lines = lines }).Id;
        await TestApp.WaitUntilAsync(() => new[] { first, second }.All(id => log.Find(id)!.Deliveries[0].State != EDeliveryState.Queued));

        Assert.All(new[] { first, second }, id => Assert.Equal((EDeliveryState.Sent, null), (log.Find(id)!.Deliveries[0].State, log.Find(id)!.Deliveries[0].Error)));
        List<JsonNode> messages = answers.Bodies.Select(body => JsonNode.Parse(body)!["result"]!).ToList();
        Assert.Equal("🔴 TEST <&_*`> odd characters\n" + string.Join('\n', odd) + "\nhttp://localhost:20700/general/status", messages[0]["text"]!.ToString());
        Assert.Equal(["bold"], messages[0]["entities"]!.AsArray().Select(entity => entity!["type"]!.ToString()).Where(type => type is not ("url" or "hashtag"))); // these two it finds by itself
        Assert.Equal(3, messages.Count); // the long one is two
        Assert.Equal(log.Find(second)!.Lines, messages.Skip(1).SelectMany(message => message["text"]!.ToString().Split('\n').Skip(1)));
        await notifier.StopAsync(default);
    }

    private sealed class RecordingHandler() : DelegatingHandler(new SocketsHttpHandler())
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
            Bodies.Add(await response.Content.ReadAsStringAsync(cancellationToken));
            return response;
        }
    }

    // ---- repeats and mutes ----

    [Fact]
    public void TheSameKey_IsSentOnce_UntilItSaysSomethingElse_OrTimeHasPassed()
    {
        string first = Send(ENotificationSeverity.Problem);
        Assert.Equal(first, Send(ENotificationSeverity.Problem));
        Assert.Equal(first, Send(ENotificationSeverity.Problem));
        Assert.Equal(2, _log.Find(first)!.Repeats);
        Assert.NotEqual(first, Send(ENotificationSeverity.Problem, "another"));
        Assert.NotEqual(Send(ENotificationSeverity.Problem, null), Send(ENotificationSeverity.Problem, null));

        string recovered = Send(ENotificationSeverity.Recovered);
        string again = Send(ENotificationSeverity.Problem);
        Assert.Equal(3, new[] { first, recovered, again }.Distinct().Count());

        _clock.Now = _clock.Now.AddMinutes(61);
        Assert.NotEqual(again, Send(ENotificationSeverity.Problem));

        string Send(ENotificationSeverity severity, string? key = "status/x") => _notifier.Notify(new NotificationEvent(severity, "x") { DedupKey = key }).Id;
    }

    [Fact]
    public async Task Muted_NothingIsSent_ButItIsInTheList()
    {
        _mutes.Set(new MuteRequest("shop", true));
        Assert.Equal(EMuted.Project, Send("shop").Muted);
        Assert.Null(Send("other").Muted);
        _mutes.Set(new MuteRequest(null, true, 60));
        Assert.Equal((EMuted.All, 0), (Send("other").Muted, Send("other").Deliveries.Count));
        Assert.Equal(EMuted.All, new NotificationMutes(_app.Paths, _app.Config, _clock).Find(null)); // after a restart too

        _clock.Now = _clock.Now.AddMinutes(60);
        Assert.Null(_mutes.Get().All);
        NotificationEntry muted = Send("shop");
        Assert.Equal(EMuted.Project, muted.Muted); // that one has no end
        _notifier.Resend(muted.Id); // by hand it goes out
        Assert.Null((await SentAsync(muted.Id)).Muted);
        _mutes.Set(new MuteRequest("shop", false));
        Assert.Null(Send("shop").Muted);

        // What was muted is no reason to keep quiet later.
        _mutes.Set(new MuteRequest(null, true));
        NotificationEvent keyed = new(ENotificationSeverity.Problem, "x") { DedupKey = "k" };
        string silent = _notifier.Notify(keyed).Id;
        Assert.Equal(silent, _notifier.Notify(keyed).Id);
        _mutes.Set(new MuteRequest(null, false));
        Assert.NotEqual(silent, _notifier.Notify(keyed).Id);
        Assert.Throws<ApiException>(() => _mutes.Set(new MuteRequest("nope", true)));
        Assert.Throws<ApiException>(() => _mutes.Set(new MuteRequest(null, true, 0)));

        NotificationEntry Send(string project) => _notifier.Notify(new NotificationEvent(ENotificationSeverity.Info, "x") { Project = project });
    }

    // ---- secrets ----

    [Fact]
    public void Mask_FindsWhatIsSecret_AndLeavesTheRest()
    {
        _app.WriteConfig("""
            { "mysqlTargets": [ { "name": "shop-db", "password": "s3cret-pw", "user": "shop-user", "database": "shop" }, { "name": "weak", "password": "shop-user" }, { "name": "short", "password": "abc" } ],
              "s3": { "accessKey": "AKEXAMPLE", "secretKey": "very/secret+key" },
              "general": { "scripts": [ { "id": "x", "path": "x.sh", "env": { "UPLOAD_TOKEN": "upload-me-1", "MODE": "production" } } ] },
              "notifications": { "channels": [ { "name": "a", "type": "discord", "webhookUrl": "https://discord.com/api/webhooks/1/zzzzzz" } ] } }
            """);
        Assert.Equal("login ******** key ******** and ******** tok ******** in production",
            _notifier.Mask("login s3cret-pw key AKEXAMPLE and very/secret+key tok upload-me-1 in production"));
        Assert.Equal("user shop-user", _notifier.Mask("user shop-user"));
        Assert.Equal("abc password=******** x", _notifier.Mask("abc password=abc x"));
        Assert.Equal("""{"db_password": ********, "a": 1}""", _notifier.Mask("""{"db_password": "x", "a": 1}"""));
        Assert.Equal("mysql://me:********@box/db", _notifier.Mask("mysql://me:x1@box/db"));
        Assert.Equal("Access denied for user 'root'@'x' (using password: YES)", _notifier.Mask("Access denied for user 'root'@'x' (using password: YES)"));
        Assert.Equal("POST ******** failed", _notifier.Mask("POST https://discord.com/api/webhooks/1/zzzzzz failed"));
        Assert.Equal("a ******** b", _notifier.Mask($"a {Token} b"));

        // Without being asked, also over several lines.
        const string begin = "-----BEGIN OPENSSH ", end = "-----END OPENSSH ";
        NotificationEntry entry = _notifier.Notify(new NotificationEvent(ENotificationSeverity.Info, "pw s3cret-pw") { Lines = ["at", begin + "PRIVATE KEY-----", "abcdef", end + "PRIVATE KEY-----", "ok"] });
        Assert.Equal("pw ********", entry.Title);
        Assert.Equal(["at", "********", "ok"], entry.Lines);
    }

    // ---- the list ----

    [Fact]
    public async Task TheList_IsKept_Bounded_AndWhatWasWaitingGoesOutAtTheNextStart()
    {
        _providers.Gate = new TaskCompletionSource().Task;
        string waiting = _notifier.Notify(new NotificationEvent(ENotificationSeverity.Info, "waiting") { Channels = ["Phone"] }).Id;
        await _notifier.StopAsync(default);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(LogFile));
        }

        _providers.Gate = Task.CompletedTask;
        var log = new NotificationLog(_app.Paths, NullLogger<NotificationLog>.Instance);
        Notifier next = NewNotifier(log);
        await next.StartAsync(default);
        await TestApp.WaitUntilAsync(() => log.Find(waiting)!.Deliveries[0].State == EDeliveryState.Sent);

        _app.WriteConfig("{}");
        for (int i = 0; i < NotificationLog.MaxEntries + 10; i++)
        {
            next.Notify(new NotificationEvent(ENotificationSeverity.Info, $"{i}"));
        }

        Assert.Equal((NotificationLog.MaxEntries, $"{NotificationLog.MaxEntries + 9}"), (log.List().Count, log.List()[0].Title));
        for (int i = 0; i < 300; i++)
        {
            next.Notify(new NotificationEvent(ENotificationSeverity.Info, "long") { Lines = [new string('x', 5000)] });
        }

        Assert.InRange(log.List().Count, 150, 200); // the size counts too
        await next.StopAsync(default);
    }

    [Fact]
    public async Task WhatWaitedTooLong_IsNotSentAnyMore()
    {
        _providers.Gate = new TaskCompletionSource().Task;
        string id = _notifier.Notify(new NotificationEvent(ENotificationSeverity.Info, "waiting") { Channels = ["Phone"] }).Id;
        await _notifier.StopAsync(default);
        _clock.Now = _clock.Now.AddHours(2);
        var log = new NotificationLog(_app.Paths, NullLogger<NotificationLog>.Instance);
        await NewNotifier(log).StartAsync(default);
        Assert.Equal((EDeliveryState.Failed, "DCX Ops was stopped before it was sent."), (log.Find(id)!.Deliveries[0].State, log.Find(id)!.Deliveries[0].Error));
    }

    // ---- settings ----

    [Fact]
    public void Save_KeepsUntouchedSecrets_Comments_AndUnknownFields()
    {
        NotificationSettings settings = NewSettings();
        settings.Save("Phone", new ChannelForm("Phone", EChannelType.Telegram, true, null, "44"));
        settings.Save("Team", new ChannelForm("Team", EChannelType.Discord, false, WebhookUrl: SecretMask.Mask));
        string text = File.ReadAllText(_app.Paths.ConfigFile);
        Assert.Contains("// stays", text);
        Assert.Contains("\"later\": 1", text);
        NotificationsConfig saved = _app.Store.Config.Notifications!;
        Assert.Equal((Token, "44", true), (saved.FindChannel("Phone")!.BotToken, saved.FindChannel("Phone")!.ChatId, saved.FindChannel("Phone")!.Enabled));
        Assert.Equal((Webhook, false), (saved.FindChannel("Team")!.WebhookUrl, saved.FindChannel("Team")!.Enabled));

        settings.Save(null, new ChannelForm("New", EChannelType.Telegram, true, "1:abc", "@news"));
        Assert.Equal(4, _app.Store.Config.Notifications!.Channels.Count);
        Assert.Equal(409, Assert.Throws<ApiException>(() => settings.Save(null, new ChannelForm("New", EChannelType.Telegram, true, "1:abc", "1"))).Status);
        Assert.All(new[]
        {
            new ChannelForm(" ", EChannelType.Telegram, true, "1:abc", "1"), new ChannelForm("a", EChannelType.Telegram, true, "abc", "1"), new ChannelForm("a", EChannelType.Telegram, true, "1:abc", "me"),
            new ChannelForm("a", EChannelType.Telegram, true, null, "1"), new ChannelForm("a", EChannelType.Discord, true), new ChannelForm("a", EChannelType.Discord, true, WebhookUrl: "https://discord.com/channels/1/2"),
        }, form => Assert.Equal(400, Assert.Throws<ApiException>(() => settings.Save(null, form)).Status));

        string masked = JsonSerializer.Serialize(_app.Store.Config, SecretMask.JsonOptions);
        Assert.DoesNotContain(Token, masked);
        Assert.DoesNotContain(Webhook, masked);
    }

    [Fact]
    public void ANewName_IsFollowed_AndAChosenChannelIsNotRemoved()
    {
        NotificationSettings settings = NewSettings();
        ApiException refused = Assert.Throws<ApiException>(() => settings.Remove("Phone"));
        Assert.Equal(["hosts/box/notify", "projects/shop/environments/prod/endpoints/api/notify"], refused.UsedBy);

        settings.Save("Phone", new ChannelForm("Mobile", EChannelType.Telegram, true, null, "42"));
        Assert.Equal(["Mobile"], _app.Store.Config.FindProject("shop")!.FindEnvironment("prod")!.Endpoints[0].Notify!.Channels);
        Assert.Equal(["Mobile", "Team"], _app.Store.Config.FindHost("box")!.Notify!.Channels);
        Assert.DoesNotContain(_app.Config.Current.Warnings, warning => warning.Contains("notification channel"));

        settings.Remove("Old");
        Assert.Null(_app.Store.Config.Notifications!.FindChannel("Old"));
    }

    [Fact]
    public void UnknownChannels_AreReported_AndTheS3FormKeepsItsNotify()
    {
        _app.WriteConfig("""
            { "s3": { "bucket": "dumps", "notify": { "enabled": true, "channels": ["Nobody"] } }, "statusChecks": { "schedule": { "kind": "daily" } },
              "projects": [ { "id": "shop", "services": [ { "name": "web", "notify": { "enabled": true, "channels": ["Nobody"] } } ] } ] }
            """);
        IReadOnlyList<string> warnings = _app.Config.Current.Warnings;
        Assert.Contains("s3/notify: there is no notification channel \"Nobody\"", warnings);
        Assert.Contains(warnings, warning => warning.StartsWith("statusChecks/schedule: "));
        Assert.Contains(warnings, warning => warning.StartsWith("projects/shop/services/web: there is no notification channel \"Nobody\""));

        new S3Settings(_app.Config, new S3Storage(_app.Config)).Save(new S3Form("", null, "other", null, null, null));
        Assert.Equal(("other", "Nobody"), (_app.Store.Config.S3!.Bucket, _app.Store.Config.S3.Notify!.Channels!.Single()));
    }

    private string LogFile => _app.PathOf("data/notifications/sent.json");

    private NotificationSettings NewSettings() => new(_app.Config, _notifier);

    private Notifier NewNotifier(NotificationLog log) => new(_app.Config, _providers.NewSender(), log, _mutes, _clock, new ConfigurationBuilder().Build(), NullLogger<Notifier>.Instance, (time, token) =>
    {
        lock (_waits)
        {
            _waits.Add(time);
        }

        return Task.Delay(1, token);
    });

    /// <summary>When no delivery of it is waiting any more.</summary>
    private async Task<NotificationEntry> SentAsync(string id)
    {
        await TestApp.WaitUntilAsync(() => _log.Find(id)!.Deliveries.All(delivery => delivery.State != EDeliveryState.Queued));
        return _log.Find(id)!;
    }

    /// <summary>Telegram and Discord, as far as the sender sees them.</summary>
    private sealed class FakeProviders : HttpMessageHandler
    {
        private readonly List<(string Provider, JsonNode Body)> _requests = [];

        /// <summary>By the number of the request to it.</summary>
        public Func<int, (int Status, string Body)> Telegram { get; set; } = _ => (200, """{"ok":true}""");
        public Func<int, (int Status, string Body)> Discord { get; set; } = _ => (200, "{}");
        public Task Gate { get; set; } = Task.CompletedTask;

        public ChannelSender NewSender() => new(new HttpClient(this, disposeHandler: false));

        public IReadOnlyList<JsonNode> Bodies(string provider)
        {
            lock (_requests)
            {
                return _requests.Where(request => request.Provider == provider).Select(request => request.Body).ToList();
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Gate;
            string provider = request.RequestUri!.Host == "api.telegram.org" ? "telegram" : "discord";
            JsonNode body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            lock (_requests)
            {
                _requests.Add((provider, body));
            }

            (int status, string answer) = (provider == "telegram" ? Telegram : Discord)(Bodies(provider).Count);
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(answer) };
        }
    }
}
