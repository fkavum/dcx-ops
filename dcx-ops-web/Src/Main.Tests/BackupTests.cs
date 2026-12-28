using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Scheduling;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Mysql;
using Main.Features.Mysql.Backups;
using Main.Features.Mysql.Viewer;
using Main.Features.Notifications;
using Main.Features.S3;
using Main.Features.Ssh;
using Main.Features.Status;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Main.Tests;

/// <summary>The arithmetic of what is kept, and whose files it is about.</summary>
public sealed class RetentionTests
{
    private static readonly DateTime Now = TestClock.Utc("2026-06-17 12:00"); // a Wednesday

    private static StoredDump At(DateTime time) => new($"{time:yyyyMMdd_HHmmss}", EDumpSource.S3, 1, time, time, null);
    private static StoredDump At(string time) => At(TestClock.Utc(time));

    /// <summary>One at 03:00 each day, the newest today.</summary>
    private static List<StoredDump> Daily(int days) => Enumerable.Range(0, days).Select(i => At(Now.Date.AddHours(3).AddDays(-i))).ToList();

    private static List<string> KeptDays(BackupConfig rules, IReadOnlyList<StoredDump> backups, TimeZoneInfo? zone = null)
    {
        HashSet<string> old = Retention.FindOld(rules, backups, Now, zone ?? TimeZoneInfo.Utc).Select(backup => backup.File).ToHashSet();
        return backups.Where(backup => !old.Contains(backup.File)).OrderBy(backup => backup.TakenAt).Select(backup => backup.TakenAt.ToString("MM-dd", CultureInfo.InvariantCulture)).ToList();
    }

    [Fact]
    public void EachRule_AndAllTogether()
    {
        List<StoredDump> backups = Daily(100);
        Assert.Equal(["06-15", "06-16", "06-17"], KeptDays(new BackupConfig { KeepLast = 3 }, backups));
        Assert.Equal(["06-16", "06-17"], KeptDays(new BackupConfig { KeepDays = 2 }, backups)); // the one of the 15th was 57 hours ago
        Assert.Equal(["06-07", "06-14", "06-17"], KeptDays(new BackupConfig { KeepWeeks = 3 }, backups)); // Sundays, and today
        Assert.Equal(["04-30", "05-31", "06-17"], KeptDays(new BackupConfig { KeepMonths = 3 }, backups));
        Assert.Equal(["06-17"], KeptDays(new BackupConfig { KeepLast = 1 }, backups));
        Assert.Equal(["06-17"], KeptDays(new BackupConfig { KeepWeeks = 1 }, backups));

        // Either rule keeps it.
        Assert.Equal(["06-14", "06-15", "06-16", "06-17"], KeptDays(new BackupConfig { KeepLast = 4, KeepDays = 2 }, backups));
        Assert.Equal(["06-13", "06-14", "06-15", "06-16", "06-17"], KeptDays(new BackupConfig { KeepLast = 2, KeepDays = 5 }, backups));
        Assert.Equal(["04-30", "05-31", "06-07", "06-14", "06-16", "06-17"], KeptDays(new BackupConfig { KeepLast = 2, KeepWeeks = 3, KeepMonths = 3 }, backups));
    }

    [Fact]
    public void Everything_IsTheUnionOfTheRules()
    {
        var random = new Random(7);
        for (int round = 0; round < 300; round++)
        {
            List<StoredDump> backups = Enumerable.Range(0, random.Next(0, 40)).Select(_ => At(Now.AddMinutes(-random.Next(0, 400 * 24 * 60)))).DistinctBy(backup => backup.File).ToList();
            int? Some(int max) => random.Next(2) == 0 ? null : random.Next(1, max);
            var rules = new BackupConfig { KeepLast = Some(10), KeepDays = Some(60), KeepWeeks = Some(10), KeepMonths = Some(12) };
            HashSet<string> kept = KeptBy(rules);
            if (!Retention.HasRules(rules))
            {
                Assert.Equal(backups.Count, kept.Count);
                continue;
            }

            HashSet<string> union = new[]
            {
                new BackupConfig { KeepLast = rules.KeepLast }, new BackupConfig { KeepDays = rules.KeepDays }, new BackupConfig { KeepWeeks = rules.KeepWeeks }, new BackupConfig { KeepMonths = rules.KeepMonths },
            }.Where(Retention.HasRules).SelectMany(KeptBy).ToHashSet();
            Assert.True(union.SetEquals(kept));
            Assert.True(backups.Count == 0 || kept.Contains(backups.MaxBy(backup => backup.TakenAt)!.File));

            // A copy on this PC is never removed before the one in the bucket, which has at least as many.
            List<StoredDump> some = backups.Where(_ => random.Next(2) == 0).ToList();
            Assert.Subset(Retention.FindOld(rules, backups, Now, TimeZoneInfo.Utc).Select(backup => backup.File).ToHashSet(), Retention.FindOld(rules, some, Now, TimeZoneInfo.Utc).Select(backup => backup.File).ToHashSet());

            HashSet<string> KeptBy(BackupConfig one)
            {
                HashSet<string> old = Retention.FindOld(one, backups, Now, TimeZoneInfo.Utc).Select(backup => backup.File).ToHashSet();
                return backups.Select(backup => backup.File).Where(file => !old.Contains(file)).ToHashSet();
            }
        }
    }

    [Fact]
    public void NothingIsRemoved_WithoutRules_WithBadOnes_AndFromNothing()
    {
        List<StoredDump> backups = Daily(50);
        Assert.Empty(Retention.FindOld(new BackupConfig(), backups, Now, TimeZoneInfo.Utc));
        Assert.Empty(Retention.FindOld(new BackupConfig { KeepLast = 0 }, backups, Now, TimeZoneInfo.Utc));
        Assert.Empty(Retention.FindOld(new BackupConfig { KeepLast = 3, KeepDays = -1 }, backups, Now, TimeZoneInfo.Utc));
        Assert.Empty(Retention.FindOld(new BackupConfig { KeepLast = 1 }, [], Now, TimeZoneInfo.Utc));
        Assert.Empty(Retention.FindOld(new BackupConfig { KeepDays = 1 }, [At("2020-01-01 03:00")], Now, TimeZoneInfo.Utc)); // the only one there is
    }

    [Fact]
    public void BackupsFromAWrongClock_DoNotCount_AndStay()
    {
        List<StoredDump> future = [At("2031-01-01 03:00"), At("2031-01-02 03:00"), At("2031-01-03 03:00")], real = Daily(5);
        IReadOnlyList<StoredDump> old = Retention.FindOld(new BackupConfig { KeepLast = 3 }, [..future, ..real], Now, TimeZoneInfo.Utc);
        Assert.Equal(["06-13", "06-14"], old.Select(backup => backup.TakenAt.ToString("MM-dd")));

        // The clock is wrong now: all that is there is from the future, and nothing happens to it.
        Assert.Empty(Retention.FindOld(new BackupConfig { KeepLast = 1, KeepDays = 1 }, real, TestClock.Utc("2020-01-01 00:00"), TimeZoneInfo.Utc));
    }

    [Fact]
    public void WeeksAndMonths_AreThoseOfThisPc()
    {
        // Sunday 23:30 UTC is Monday in Berlin.
        StoredDump sunday = At("2026-06-14 20:00"), monday = At("2026-06-14 23:30"), today = At("2026-06-17 03:00");
        Assert.Equal(["06-14", "06-17"], KeptDays(new BackupConfig { KeepWeeks = 2 }, [sunday, monday, today], TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")));
        Assert.Equal([monday], Retention.FindOld(new BackupConfig { KeepWeeks = 2 }, [sunday, monday, today], Now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")));
        Assert.Equal([sunday], Retention.FindOld(new BackupConfig { KeepWeeks = 2 }, [sunday, monday, today], Now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Words()
    {
        Assert.Equal("Keeps every backup: nothing is removed.", Retention.Describe(new BackupConfig()));
        Assert.Equal("Keeps the last 14 backups. Older ones are removed, but never the newest.", Retention.Describe(new BackupConfig { KeepLast = 14 }));
        Assert.Equal("Keeps the last backup, those of the last 30 days and the last one of each week for 8 weeks. What none of these rules keeps is removed, but never the newest.",
            Retention.Describe(new BackupConfig { KeepLast = 1, KeepDays = 30, KeepWeeks = 8 }));
        Assert.Equal(TimeSpan.FromDays(4), BackupTexts.PeriodOf(ScheduleConfig.WeeklyOn("03:00", DayOfWeek.Monday, DayOfWeek.Thursday)));
        Assert.Equal(TimeSpan.FromDays(7), BackupTexts.PeriodOf(ScheduleConfig.WeeklyOn("03:00", DayOfWeek.Friday)));
        Assert.Equal(TimeSpan.FromDays(1), BackupTexts.PeriodOf(ScheduleConfig.DailyAt("03:00")));
        Assert.Equal(TimeSpan.FromHours(6), BackupTexts.PeriodOf(ScheduleConfig.EveryHours(6)));
    }

    [Fact]
    public void Owner_TakesOnlyItsOwn()
    {
        const string good = "mysql/main/orders/orders_prod_20260601_030000Z.sql.gz";
        var owner = new BackupOwner("main", "prod", ["shop-prod", "shop-old"], false);
        DumpDetails details = new("shop-prod", "orders", "8.0.1", TestClock.Utc("2026-06-01 03:00:00"), 1) { Server = "main", Environment = "prod", Size = 10, Scheduled = true };

        Assert.True(Owns(good, details));
        Assert.True(Owns(good.Replace("Z.sql", "Z_2.sql"), details));
        Assert.True(Owns(good, details with { Target = "shop-old" }));

        // By the details: of another environment, target, database or server, by hand, incomplete, another file, or none at all.
        Assert.False(Owns(good, null));
        foreach (DumpDetails other in new[]
                 {
                     details with { Environment = "dev" }, details with { Environment = "Prod" }, details with { Target = "shop-prod-2" }, details with { Database = "users" }, details with { Server = "other" },
                     details with { Scheduled = false }, details with { BeforeRestore = true }, details with { Partial = true }, details with { SchemaOnly = true }, details with { Size = 11 },
                     details with { TakenAt = TestClock.Utc("2026-06-02 03:00") },
                 })
        {
            Assert.False(Owns(good, other), other.ToString());
        }

        // By the name.
        foreach (string name in new[]
                 {
                     "mysql/main/orders/orders_dev_20260601_030000Z.sql.gz", "mysql/main/orders/orders_prod_eu_20260601_030000Z.sql.gz", "mysql/main/orders/orders_prod_20260601_030000Z.sql",
                     "mysql/main/orders/orders_prod_20260601_030000.sql.gz", "mysql/main/orders/orders_prod_20260601_030000Z.sql.gz.sql.gz", "mysql/main/orders/orders_prod_20261301_030000Z.sql.gz",
                     "mysql/main/orders/my_orders_prod_20260601_030000Z.sql.gz", "mysql/main/orders/ORDERS_prod_20260601_030000Z.sql.gz", "mysql/main/orders_eu/orders_prod_20260601_030000Z.sql.gz",
                     "mysql/other/orders/orders_prod_20260601_030000Z.sql.gz", "mysql/main/orders/x/orders_prod_20260601_030000Z.sql.gz", "backup/mysql/main/orders/orders_prod_20260601_030000Z.sql.gz",
                     "MYSQL/main/orders/orders_prod_20260601_030000Z.sql.gz", "orders_prod_20260601_030000Z.sql.gz", "mysql/main/orders/orders_prod_20260601_030000Z.sql.gz\n", "",
                 })
        {
            Assert.False(Owns(name, details), name);
        }

        BackupOwner withManual = owner with { IncludeManual = true };
        Assert.True(withManual.Owns(Dump(good, details with { Scheduled = false }), "orders"));
        Assert.False(withManual.Owns(Dump(good, details with { Scheduled = false, BeforeRestore = true }), "orders"));
        Assert.False(withManual.Owns(Dump(good, details with { Scheduled = false, Partial = true }), "orders"));

        bool Owns(string file, DumpDetails? said) => owner.Owns(Dump(file, said), "orders");
        static StoredDump Dump(string file, DumpDetails? said) => new(file, EDumpSource.S3, 10, said?.TakenAt ?? Now, Now, said);
    }

    [Theory]
    [InlineData(null, "mysql:8.0")]
    [InlineData("8.0.46", "mysql:8.0")]
    [InlineData("8.4.3-log", "mysql:8.4")]
    [InlineData("5.7.44-log", "mysql:5.7")]
    public void RestoreTest_UsesTheSameVersion(string? version, string image) => Assert.Equal(image, RestoreTest.ImageFor(version));

    [Theory]
    [InlineData("10.11.6-MariaDB")]
    [InlineData("5.5.5-10.5.4-MariaDB")]
    [InlineData("5.6.1")]
    public void RestoreTest_RefusesOthers(string version) => Assert.Throws<InvalidOperationException>(() => RestoreTest.ImageFor(version));
}

/// <summary>Whole runs: real jobs and files, a bucket in memory, and a stand-in for docker with a server that has the databases "orders" and "users".</summary>
public sealed class BackupTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly FakeBucket _bucket = new();
    private readonly TestClock _clock = new("2026-06-17 03:30");
    private readonly FakeNotifier _notifier = new();
    private readonly DumpStore _store;
    private readonly DumpBucket _dumpBucket;
    private readonly DumpService _dumps;
    private readonly MysqlInspector _inspector;
    private readonly BackupFiles _files;
    private readonly BackupSettings _settings;
    private readonly TargetSettings _targets;
    private BackupStates _states;
    private BackupService _backups;
    private StatusResult _status = new(EStatusState.Online, "fine");

    public BackupTests()
    {
        _bucket.Now = () => _clock.Now;
        var ssh = new SshCommandBuilder(_app.Config);
        var commands = new MysqlCommands(ssh);
        _inspector = new MysqlInspector(_app.Config, commands, _app.Runner, _app.Tools, ssh);
        _store = new DumpStore(_app.Paths);
        _dumpBucket = new DumpBucket(new S3Storage(_app.Config), _store, _app.Jobs, _inspector);
        _dumps = new DumpService(_inspector, commands, _store, _dumpBucket, _app.Jobs, _clock);
        _files = new BackupFiles(_app.Config, _inspector, _store, _dumpBucket, _app.Jobs, _clock);
        _settings = new BackupSettings(_app.Config, _dumpBucket);
        _targets = new TargetSettings(_app.Config, _inspector, commands, new MysqlSessions(_app.Config, ssh, _app.Runner), _app.Runner);
        _states = NewStates();
        _backups = NewService();
        WriteConfig();
    }

    public void Dispose()
    {
        _bucket.Dispose();
        _app.Dispose();
    }

    private BackupStates NewStates() => new(_app.Paths, NullLogger<BackupStates>.Instance);
    private BackupService NewService(IHostApplicationLifetime? lifetime = null, TimeSpan? timeLimit = null) =>
        new(_app.Config, _inspector, _dumps, _files, _states, _app.Jobs, _notifier, (_, _) => Task.FromResult(_status), _clock, lifetime)
        {
            StartDelay = TimeSpan.Zero, TimeLimit = timeLimit ?? TimeSpan.FromMinutes(1),
        };

    /// <summary>As after a start of the app.</summary>
    private void Restart()
    {
        _states = NewStates();
        _backups = NewService();
    }

    private BackupConfig Backup => _app.Config.Current.Config.FindMysqlTarget("shop-prod")!.Backup!;
    private string Text => File.ReadAllText(_app.Paths.ConfigFile);
    private Task<string?> RunAsync(string target = "shop-prod") => _backups.RunAsync(target, default).WaitAsync(TimeSpan.FromSeconds(60));
    private async Task<string> FailAsync(string target = "shop-prod") => (await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(target))).Message;
    private IEnumerable<string> BucketDumps => _bucket.Items.Keys.Where(name => !name.EndsWith(".json")).Order(StringComparer.Ordinal);

    // ---- a run

    [Fact]
    public async Task ARun_Uploads_RemovesTheLocalFile_AndExactlyTheOldBackups()
    {
        SaveBackup(backup => (backup.KeepLast, backup.NotifySuccess) = (3, true));
        for (int day = 1; day <= 5; day++)
        {
            AddToBucket($"2026-06-0{day} 03:30");
        }

        // All of these are older, and none of them is a scheduled one of shop-prod.
        AddToBucket("2026-05-01 03:30", details => details with { Scheduled = false });
        AddToBucket("2026-05-02 03:30", details => details with { Environment = "dev", Target = "shop-dev" }, "dev");
        AddToBucket("2026-05-03 03:30", details => details with { Environment = "local", Target = "shop-local", Scheduled = false }, "local");
        AddToBucket("2026-05-04 03:30", details => details with { Target = "same-place" }); // two targets with the same server, database and environment
        AddToBucket("2026-05-05 03:30", details => details with { BeforeRestore = true });
        AddToBucket("2026-05-06 03:30", details => details with { Database = "users" }, database: "users"); // not in this schedule
        _bucket.Put("mysql/main/orders/orders_prod_20260507_033000Z.sql.gz", "without details");
        _bucket.Put("mysql/main/orders/orders_prod_20260508_033000Z.sql.gz", "x");
        _bucket.Put("mysql/main/orders/orders_prod_20260508_033000Z.sql.gz.json", "not json");
        _bucket.Put("mysql/main/orders/notes.txt", "mine");
        _bucket.Put("photos/orders_prod_20260509_033000Z.sql.gz", "mine");
        List<string> before = [.._bucket.Items.Keys];

        string? message = await RunAsync();

        const string fresh = "mysql/main/orders/orders_prod_20260617_033000Z.sql.gz";
        Assert.StartsWith("orders, ", message);
        Assert.EndsWith("in the bucket. 3 old backups removed", message);
        Assert.Equal(new[] { 1, 2, 3 }.SelectMany(day => new[] { $"mysql/main/orders/orders_prod_2026060{day}_033000Z.sql.gz", $"mysql/main/orders/orders_prod_2026060{day}_033000Z.sql.gz.json" }), _bucket.Deleted);
        Assert.Equal(before.Except(_bucket.Deleted).Append(fresh).Append(fresh + ".json").Order(), _bucket.Items.Keys.Order());
        DumpDetails details = DumpStore.ParseDetails(System.Text.Encoding.UTF8.GetString(_bucket.Items[fresh + ".json"].Content))!;
        Assert.Equal((true, 2, "prod", "shop-prod"), (details.Scheduled, details.TablesAtSource, details.Environment, details.Target));
        Assert.Equal(details.Sha256, _bucket.Items[fresh].Sha256);
        Assert.Empty(_store.List());

        Assert.Equal(["mysql-dump", "mysql-cleanup"], _app.Jobs.List().OrderBy(job => job.CreatedAt).ThenByDescending(job => job.Kind).Select(job => job.Kind));
        Assert.Contains("orders_prod_20260601_033000Z", _app.OutputOf(_app.Jobs.List(new JobQuery(Kind: "mysql-cleanup")).Single().Id));
        NotificationEvent told = Assert.Single(_notifier.Sent);
        Assert.Equal((ENotificationSeverity.Info, "Backup of shop-prod done", "prod", "shop"), (told.Severity, told.Title, told.Environment, told.Project));
        Assert.Matches(@"^orders \(prod\): \d+ B, 2 tables, [\d.]+ s$", told.Lines[0]);
        Assert.Equal("3 old backups removed.", told.Lines[1]);
        BackupRun run = _states.Use("shop-prod", state => state.LastGood)!;
        Assert.Equal((EBackupResult.Succeeded, 3, fresh), (run.Result, run.Removed, run.Parts.Single().File));
    }

    [Fact]
    public async Task OnThisPc_TheSameRules_AndTheBucketIsLeftAlone()
    {
        SaveBackup(backup => (backup.Upload, backup.KeepLast) = (false, 2));
        string inBucket = AddToBucket("2026-06-01 03:30");
        string[] here = [AddHere("2026-06-01 03:30"), AddHere("2026-06-02 03:30"), AddHere("2026-06-03 03:30"), AddHere("2026-06-04 03:30", details => details with { Scheduled = false })];

        Assert.EndsWith("2 old backups removed", await RunAsync());

        Assert.Equal([here[2], here[3], "mysql/main/orders/orders_prod_20260617_033000Z.sql.gz"], _store.List().Select(dump => dump.File).Order(StringComparer.Ordinal));
        Assert.False(File.Exists(_store.PathOf(here[0]) + ".json"));
        Assert.True(_bucket.Items.ContainsKey(inBucket));
        Assert.Empty(_bucket.Deleted);
    }

    [Fact]
    public async Task ManualOnes_FollowTheRules_OnlyWhenAskedTo()
    {
        AddToBucket("2026-06-01 03:30", details => details with { Scheduled = false });
        AddToBucket("2026-06-02 03:30", details => details with { Scheduled = false, Partial = true });
        AddToBucket("2026-06-03 03:30");
        SaveBackup(backup => backup.KeepLast = 2);
        await RunAsync();
        Assert.Empty(_bucket.Deleted); // the manual one takes no place either

        SaveBackup(backup => (backup.KeepLast, backup.IncludeManual) = (2, true));
        _clock.Now = _clock.Now.AddMinutes(1);
        await RunAsync();
        Assert.Equal(["mysql/main/orders/orders_prod_20260601_033000Z.sql.gz", "mysql/main/orders/orders_prod_20260603_033000Z.sql.gz"], _bucket.Deleted.Where(name => name.EndsWith(".gz")).Order());
    }

    [Fact]
    public async Task AllDatabases_EachIsAFileOfItsOwn()
    {
        SaveBackup(backup => (backup.AllDatabases, backup.KeepLast) = (true, 1));
        AddToBucket("2026-06-01 03:30");
        AddToBucket("2026-06-01 03:30", database: "users");
        AddToBucket("2026-06-01 03:30", database: "dropped"); // not on the server any more: its last backups stay

        Assert.StartsWith("2 databases, ", await RunAsync());

        Assert.Equal(["mysql/main/dropped/dropped_prod_20260601_033000Z.sql.gz", "mysql/main/orders/orders_prod_20260617_033000Z.sql.gz", "mysql/main/users/users_prod_20260617_033000Z.sql.gz"], BucketDumps);
    }

    // ---- nothing is removed unless all went well

    [Theory]
    [InlineData("FAIL", "exit code 2")]
    [InlineData("CUT", "cut off")]
    [InlineData("DOWN", "is stopped")]
    [InlineData("FEWER", "The dump holds only 1 of the 2 tables")]
    [InlineData("FAIL-users", "users: The dump failed with exit code 2. Nothing was saved. Good: orders.")]
    public async Task AFailedRun_RemovesNothing_AndSaysWhy(string mode, string reason)
    {
        SaveBackup(backup => (backup.Databases, backup.KeepLast, backup.KeepDays) = (["orders", "users"], 1, 1));
        AddToBucket("2026-06-01 03:30");
        AddToBucket("2026-06-02 03:30");
        AddHere("2026-06-01 03:30");
        AddHere("2026-06-02 03:30");
        SetMode(mode);

        Assert.Contains(reason, await FailAsync());

        Assert.Empty(_bucket.Deleted);
        Assert.Equal(2, _store.List().Count);
        NotificationEvent told = Assert.Single(_notifier.Sent);
        Assert.Equal((ENotificationSeverity.Problem, "Backup of shop-prod failed"), (told.Severity, told.Title));
        Assert.Contains(reason, told.Lines[0]);
        Assert.Contains("No old backup was removed.", told.Lines);
        Assert.Equal(EBackupResult.Failed, _states.Use("shop-prod", state => state.Last)!.Result);
        Assert.Null(_states.Use("shop-prod", state => state.LastGood));
    }

    [Fact]
    public async Task AFailedUpload_KeepsTheFileHere_AndRemovesNothing()
    {
        SaveBackup(backup => backup.KeepLast = 1);
        AddToBucket("2026-06-01 03:30");
        AddHere("2026-06-01 03:30");
        _bucket.Refuses = request => request.StartsWith("PUT") && request.EndsWith(".gz");

        Assert.Contains("stays on this PC, but it did not get into the bucket", await FailAsync());

        Assert.Equal(2, _store.List().Count);
        Assert.Empty(_bucket.Deleted);

        // The next good run tidies up here, too.
        _bucket.Refuses = _ => false;
        _clock.Now = _clock.Now.AddDays(1);
        Assert.EndsWith("2 old backups removed", await RunAsync());
        Assert.Equal("mysql/main/orders/orders_prod_20260617_033000Z.sql.gz", Assert.Single(_store.List()).File);
        Assert.Equal(["mysql/main/orders/orders_prod_20260618_033000Z.sql.gz"], BucketDumps);
        Assert.Equal(ENotificationSeverity.Recovered, _notifier.Sent.Last().Severity);
    }

    [Fact]
    public async Task AnUploadThatArrivedDifferently_DoesNotCostTheLocalFile()
    {
        SaveBackup(_ => { });
        _bucket.Alter = item => item with { Sha256 = "other" };
        Assert.Contains("The bucket does not hold the same file", await FailAsync());
        Assert.Single(_store.List());
    }

    [Theory]
    [InlineData("empty", "The bucket does not list")]
    [InlineData("clock", "differ by 3 days")]
    [InlineData("refused", "refused by the test")]
    public async Task ABucketThatLooksOdd_LosesNothing_AndTheBackupIsGood(string what, string reason)
    {
        SaveBackup(backup => (backup.KeepLast, backup.KeepDays) = (1, 1));
        for (int day = 1; day <= 3; day++)
        {
            AddToBucket($"2026-06-0{day} 03:30");
        }

        _bucket.ListsNothing = what == "empty";
        _bucket.Now = () => what == "clock" ? _clock.Now.AddDays(-3) : _clock.Now;
        _bucket.Refuses = request => what == "refused" && request.StartsWith("DELETE");

        Assert.Contains(reason, await RunAsync());

        Assert.Equal(4, BucketDumps.Count());
        Assert.Empty(_bucket.Deleted);
        NotificationEvent told = Assert.Single(_notifier.Sent);
        Assert.Equal("Backup of shop-prod is done, but old ones could not be removed", told.Title);
        Assert.Contains(reason, told.Lines[0]);
    }

    [Fact]
    public async Task RulesThatWereTakenAwayDuringTheRun_RemoveNothing()
    {
        SaveBackup(backup => backup.KeepLast = 1);
        AddToBucket("2026-06-01 03:30");
        SetMode("SLOW");
        Task<string?> run = RunAsync();
        await TestApp.WaitUntilAsync(() => File.Exists(_app.PathOf("calls")));
        SaveBackup(backup => backup.KeepLast = null);
        await run;
        Assert.Equal(2, BucketDumps.Count());
    }

    [Fact]
    public async Task AFileThatIsInUse_IsLeftForTheNextTime()
    {
        SaveBackup(backup => backup.KeepLast = 1);
        string old = AddToBucket("2026-06-01 03:30");
        var done = new TaskCompletionSource();
        JobInfo restore = _app.Jobs.Start(new JobRequest("mysql-restore", "x") { Meta = new Dictionary<string, string> { ["file"] = old }, Body = async (_, _) => { await done.Task; return 0; } });
        await RunAsync();
        Assert.True(_bucket.Items.ContainsKey(old));
        done.SetResult();
        await _app.Jobs.WaitAsync(restore.Id);
    }

    // ---- when

    [Fact]
    public async Task AnOfflineHost_IsSkipped_AndSaidOnceAfterThree()
    {
        SaveBackup(backup => backup.KeepLast = 1);
        AddToBucket("2026-06-01 03:30");
        _status = new StatusResult(EStatusState.Offline, "192.0.2.5 took too long to answer.") { Problem = EProblem.HostOffline };

        Assert.Equal("Skipped: host offline. 192.0.2.5 took too long to answer.", await RunAsync());
        _backups.ExpectByHand("shop-prod", true);
        await RunAsync(); // asked for by the user, who sees it: not counted
        await RunAsync();
        Assert.Empty(_notifier.Sent);
        Restart(); // counted across restarts
        await RunAsync();
        await RunAsync();
        NotificationEvent told = Assert.Single(_notifier.Sent);
        Assert.Equal((ENotificationSeverity.Problem, "Backup of shop-prod skipped 3 times in a row: host offline"), (told.Severity, told.Title));
        Assert.Empty(_app.Jobs.List());
        Assert.Empty(_bucket.Deleted);

        _status = new StatusResult(EStatusState.Online, "fine");
        await RunAsync();
        Assert.Equal((ENotificationSeverity.Recovered, "Backup of shop-prod works again"), (_notifier.Sent.Last().Severity, _notifier.Sent.Last().Title));
        Assert.Equal(0, _states.Use("shop-prod", state => state.Skips));
    }

    [Theory]
    [InlineData(EMysqlMode.Direct, "db.example.com", EProblem.Server, true)]
    [InlineData(EMysqlMode.Direct, "127.0.0.1", EProblem.Server, false)]
    [InlineData(EMysqlMode.Container, "", EProblem.Container, false)]
    [InlineData(EMysqlMode.Container, "", EProblem.HostOffline, true)]
    [InlineData(EMysqlMode.Direct, "db.example.com", EProblem.Login, false)]
    [InlineData(EMysqlMode.Container, "", null, false)] // the check could not tell: try
    public void OnlyWhatIsOutOfReach_IsSkipped(EMysqlMode mode, string address, EProblem? problem, bool expected) =>
        Assert.Equal(expected, _backups.IsOutOfReach(new MysqlTargetConfig { Mode = mode, Address = address }, new StatusResult(EStatusState.Offline, "") { Problem = problem }));

    [Fact]
    public async Task Overdue_IsSaidOnce_AlsoWhenTheAppWasOff_AndClearedByTheNextGoodOne()
    {
        SaveBackup(_ => { });
        Assert.Equal("1 schedule, none overdue", _backups.CheckOverdue()); // new: it has two days from now
        await RunAsync();
        _clock.Now = _clock.Now.AddHours(47);
        Assert.Equal("1 schedule, none overdue", _backups.CheckOverdue());

        // The PC was off for some days.
        _clock.Now = _clock.Now.AddDays(3);
        Restart();
        Assert.Equal("Overdue: shop-prod", _backups.CheckOverdue());
        NotificationEvent told = Assert.Single(_notifier.Sent);
        Assert.Equal((ENotificationSeverity.Problem, "No backup of shop-prod for 4 days"), (told.Severity, told.Title));
        Assert.Contains("Last good backup: 2026-06-17 03:30.", told.Lines);
        Assert.Contains("There was no try since. DCX Ops was probably not running.", told.Lines);

        Restart();
        _clock.Now = _clock.Now.AddDays(1);
        _backups.CheckOverdue();
        Assert.Single(_notifier.Sent);

        await RunAsync();
        Assert.Equal((2, ENotificationSeverity.Recovered), (_notifier.Sent.Count, _notifier.Sent.Last().Severity));
        Assert.All(_notifier.Sent, sent => Assert.Equal(TimeSpan.Zero, sent.RepeatAfter)); // never held back because the same was said some hours ago
        Assert.Equal("1 schedule, none overdue", _backups.CheckOverdue());

        // Again, after tries that failed.
        SetMode("FAIL");
        _clock.Now = _clock.Now.AddDays(3);
        await FailAsync();
        _backups.CheckOverdue();
        Assert.StartsWith("The last try, 2026-06-26 02:30: orders: The dump failed", _notifier.Sent.Last().Lines[2]);
    }

    [Fact]
    public void Overdue_CountsFromWhenItIsSwitchedOn_OrChanged()
    {
        SaveBackup(backup => backup.Enabled = false);
        _backups.CheckOverdue();
        _clock.Now = _clock.Now.AddDays(30);
        Assert.Equal("No schedule is on", _backups.CheckOverdue());
        _settings.SetEnabled("shop-prod", true);
        Assert.Equal("1 schedule, none overdue", _backups.CheckOverdue());
        _clock.Now = _clock.Now.AddDays(1.5);
        SaveBackup(backup => backup.Schedule = ScheduleConfig.EveryHours(1)); // a shorter rhythm: not late at once
        Assert.Equal("1 schedule, none overdue", _backups.CheckOverdue());
        _clock.Now = _clock.Now.AddHours(3);
        Assert.Equal("Overdue: shop-prod", _backups.CheckOverdue());

        // Taken away, and set up again much later.
        BackupConfig backup = Backup;
        _settings.Remove("shop-prod");
        _backups.Observe();
        _clock.Now = _clock.Now.AddDays(100);
        _settings.Save("shop-prod", backup);
        Assert.Equal("1 schedule, none overdue", _backups.CheckOverdue());

        SaveBackup(it => it.OverdueHours = 1);
        _backups.CheckOverdue();
        _clock.Now = _clock.Now.AddMinutes(61);
        Assert.Equal("Overdue: shop-prod", _backups.CheckOverdue());
    }

    [Fact]
    public async Task TheScheduler_RunsIt_AndMakesUpForAMissedOneOnce()
    {
        SaveBackup(_ => { });
        BackgroundScheduler scheduler = NewScheduler();
        scheduler.Tick();
        BackgroundTaskInfo task = scheduler.Get("backup/shop-prod")!;
        Assert.Equal(("Backup of shop-prod", "shop", "Daily at 03:30", true), (task.Title, task.Project, task.ScheduleText, task.Enabled));
        Assert.Equal("orders (prod), to the bucket. Keeps every backup: nothing is removed", task.Description);
        await scheduler.WaitAsync();
        Assert.Empty(BucketDumps);

        // Off for five days: one run at the next start, not five.
        _clock.Now = _clock.Now.AddDays(5).AddHours(2);
        Restart();
        _backups.CheckOverdue(); // comes first, for a missed run waits a minute after the start
        scheduler = NewScheduler();
        for (int i = 0; i < 5; i++)
        {
            scheduler.Tick();
            await scheduler.WaitAsync();
            _clock.Now = _clock.Now.AddSeconds(5);
        }

        Assert.Equal("mysql/main/orders/orders_prod_20260622_053000Z.sql.gz", Assert.Single(BucketDumps));
        Assert.Equal((ETaskResult.Succeeded, TestClock.Utc("2026-06-23 03:30")), (scheduler.Get("backup/shop-prod")!.LastRun!.Result, scheduler.Get("backup/shop-prod")!.NextRun));
        Assert.Equal([ENotificationSeverity.Problem, ENotificationSeverity.Recovered], _notifier.Sent.Select(sent => sent.Severity)); // it was overdue

        scheduler.SetEnabled("backup/shop-prod", false);
        Assert.False(Backup.Enabled);
        Assert.Null(scheduler.Get("backup/shop-prod")!.NextRun);
    }

    [Fact]
    public async Task TheFirstRunAfterTheStart_Waits_ButNotOneByHand()
    {
        SaveBackup(_ => { });
        var slow = new BackupService(_app.Config, _inspector, _dumps, _files, _states, _app.Jobs, _notifier, (_, _) => Task.FromResult(_status), _clock) { StartDelay = TimeSpan.FromMinutes(1) };
        using var stop = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow.RunAsync("shop-prod", stop.Token));
        Assert.Empty(_app.Jobs.List());
        slow.ExpectByHand("shop-prod", true);
        await slow.RunAsync("shop-prod", default);
        _clock.Now = _clock.Now.AddMinutes(1);
        await slow.RunAsync("shop-prod", default);
        Assert.Equal(2, BucketDumps.Count());
    }

    [Fact]
    public async Task OnTheSameServer_OneAfterTheOther_OnOthersAtTheSameTime()
    {
        SaveBackup(_ => { });
        SaveBackup(_ => { }, "same-place"); // the same container
        SaveBackup(_ => { }, "shop-dev"); // another one
        SetMode("SLOW");
        await Task.WhenAll(RunAsync(), RunAsync("same-place"), RunAsync("shop-dev"));
        // "+name" when a dump begins, "-name" when it ends.
        List<string> calls = File.ReadAllLines(_app.PathOf("calls")).ToList();
        Assert.Equal(["+db", "-db", "+db", "-db"], calls.Where(call => call.EndsWith("db")));
        Assert.True(calls.IndexOf("+db-dev") < calls.LastIndexOf("+db"));
        Assert.Equal(3, BucketDumps.Count()); // two of them have the same place and the same second
    }

    [Fact]
    public async Task WhenTheAppStops_ItIsNoFailure()
    {
        SaveBackup(_ => { });
        SetMode("SLOW");
        var lifetime = new FakeLifetime();
        _backups = NewService(lifetime);
        using var stop = new CancellationTokenSource();
        Task<string?> run = _backups.RunAsync("shop-prod", stop.Token);
        await TestApp.WaitUntilAsync(() => File.Exists(_app.PathOf("calls")));

        await lifetime.Stop.CancelAsync(); // the jobs end first…
        await _app.Jobs.StopAsync(default);
        await Task.Delay(200);
        Assert.False(run.IsCompleted); // …and the run is not over with that
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Assert.Empty(_notifier.Sent);
        Assert.Null(_states.Use("shop-prod", state => state.Last));
        Assert.Empty(_store.List());
    }

    [Fact]
    public async Task OneThatTakesTooLong_IsAFailure_AndCancelledByHandNeedsNoMessage()
    {
        SaveBackup(_ => { });
        SetMode("SLOW");
        _backups = NewService(timeLimit: TimeSpan.FromMilliseconds(400));
        Assert.StartsWith("Not finished within", await FailAsync());
        Assert.Single(_notifier.Sent);
        Assert.Equal(ERunState.Cancelled, _app.Jobs.List().Single().State);

        Restart();
        Task<string> failed = FailAsync();
        await TestApp.WaitUntilAsync(() => _app.Jobs.List(new JobQuery(Active: true)).Count == 1);
        await _app.Jobs.CancelAsync(_app.Jobs.List(new JobQuery(Active: true)).Single().Id);
        Assert.Equal("orders: Cancelled by hand.", await failed);
        Assert.Single(_notifier.Sent);
    }

    // ---- the config

    [Fact]
    public void Settings_ReplaceWhatWasThere_AndKeepWhatTheyDoNotKnow()
    {
        SaveBackup(backup => (backup.KeepLast, backup.KeepDays, backup.Notify) = (5, 30, new NotifyConfig { Enabled = true, Channels = ["Phone"] }));
        _app.WriteConfig(Text.Replace("\"keepLast\": 5", "\"keepLast\": 5, \"later\": 1"));
        SaveBackup(backup => (backup.KeepLast, backup.KeepDays, backup.Notify) = (null, 7, null));
        Assert.Equal((null, 7, null), (Backup.KeepLast, Backup.KeepDays, Backup.Notify));
        Assert.Contains("\"later\": 1", Text);
        Assert.Contains("// mine", Text);

        // The form of the target leaves the schedule alone, and a new name takes the old backups along.
        var form = new TargetForm("shop-live", ["shop"], "prod", EMysqlMode.Container, null, "db", null, 0, "orders", "root", null, true, "main");
        _targets.Save("shop-prod", form);
        BackupConfig renamed = _app.Config.Current.Config.FindMysqlTarget("shop-live")!.Backup!;
        Assert.Equal((7, "shop-prod"), (renamed.KeepDays, renamed.FormerNames!.Single()));
        _settings.Save("shop-live", new BackupConfig { KeepDays = 8 });
        renamed = _app.Config.Current.Config.FindMysqlTarget("shop-live")!.Backup!;
        Assert.Equal((8, "shop-prod"), (renamed.KeepDays, renamed.FormerNames!.Single()));
        Assert.Equal(["shop-live", "shop-prod"], _files.OwnerOf(_app.Config.Current.Config.FindMysqlTarget("shop-live")!, renamed).Targets);
        _targets.Save(null, form with { Name = "shop-prod" }); // a new target with the old name: what says that name is its own
        Assert.Equal(["shop-live"], _files.OwnerOf(_app.Config.Current.Config.FindMysqlTarget("shop-live")!, renamed).Targets);

        _settings.Remove("shop-live");
        Assert.Null(_app.Config.Current.Config.FindMysqlTarget("shop-live")!.Backup);
    }

    [Fact]
    public void Settings_RefuseWhatCannotWork()
    {
        SaveBackup(_ => { });
        string before = Text;
        foreach (BackupConfig bad in new[]
                 {
                     new BackupConfig { KeepLast = 0 }, new BackupConfig { KeepDays = -1 }, new BackupConfig { KeepWeeks = 100_000 }, new BackupConfig { NotifyAfterSkips = 0 }, new BackupConfig { OverdueHours = 0 },
                     new BackupConfig { Schedule = ScheduleConfig.DailyAt("25:00") }, new BackupConfig { Databases = ["mysql"] }, new BackupConfig { Databases = ["a b"] }, new BackupConfig { Databases = ["../x"] },
                 })
        {
            Assert.Equal(400, Assert.Throws<ApiException>(() => _settings.Save("shop-prod", bad)).Status);
        }

        Assert.Equal(404, Assert.Throws<ApiException>(() => _settings.Save("nope", new BackupConfig())).Status);
        Assert.Equal(404, Assert.Throws<ApiException>(() => _settings.SetEnabled("shop-dev", true)).Status);
        Assert.Equal(before, Text);

        // Without a bucket it can be prepared, but not switched on.
        WriteConfig(withS3: false);
        SaveBackup(backup => backup.Enabled = false);
        Assert.Equal(409, Assert.Throws<ApiException>(() => _settings.SetEnabled("shop-prod", true)).Status);
        Assert.Equal(409, Assert.Throws<ApiException>(() => SaveBackup(_ => { })).Status);

        // By hand in the file: said, and no rule of it removes anything.
        _app.WriteConfig("""{ "mysqlTargets": [ { "name": "a", "database": "x", "backup": { "keepLast": 0, "schedule": null, "notify": { "enabled": true, "channels": ["Gone"] } } } ] }""");
        Assert.Equal(2, _app.Config.Current.Warnings.Count(warning => warning.StartsWith("mysqlTargets/a/backup")));
    }

    [Fact]
    public async Task Preview_SaysWhatWouldGo_NowAndWithTheNextOne()
    {
        for (int day = 1; day <= 4; day++)
        {
            AddToBucket($"2026-06-0{day} 03:30");
        }

        AddHere("2026-06-01 03:30");
        AddToBucket("2026-05-01 03:30", details => details with { Scheduled = false });
        MysqlTargetConfig target = _inspector.Get("shop-prod");
        (IReadOnlyList<StoredDump> dumps, string? problem) = await _files.ReadAsync("mysql/main/", default);
        Assert.Null(problem);
        var rules = new BackupConfig { Upload = true, KeepLast = 4 };
        Assert.Empty(_files.FindOld(target, rules, dumps, null));
        Assert.Equal([(EDumpSource.S3, "mysql/main/orders/orders_prod_20260601_033000Z.sql.gz")], _files.FindOld(target, rules, dumps, _clock.Now.AddDays(1)).Select(dump => (dump.Place, dump.File)));
        Assert.Equal(5, _files.GroupsOf(target, rules, dumps).Sum(group => group.Count()));
        Assert.Empty(_files.FindOld(target, new BackupConfig { Upload = false, KeepLast = 1 }, dumps, null)); // only this PC, and there is one

        _bucket.Refuses = _ => true;
        (dumps, problem) = await _files.ReadAsync("mysql/main/", default);
        Assert.Single(dumps);
        Assert.Contains("refused by the test", problem);
    }

    // ---- helpers

    private void SaveBackup(Action<BackupConfig> change, string target = "shop-prod")
    {
        var backup = new BackupConfig { Enabled = true, Upload = true, Notify = new NotifyConfig { Enabled = true } };
        change(backup);
        _settings.Save(target, backup);
    }

    private BackgroundScheduler NewScheduler()
    {
        var scheduler = new BackgroundScheduler([new BackupTasks(_app.Config, _inspector, _backups, _settings)], _app.Paths, new ConfigurationBuilder().Build(), _clock, NullLogger<BackgroundScheduler>.Instance);
        scheduler.Load();
        return scheduler;
    }

    private (string File, string Content, DumpDetails Details) NewDump(string time, Func<DumpDetails, DumpDetails>? change, string environment, string database)
    {
        DateTime at = TestClock.Utc(time);
        string content = $"dump of {time}";
        var details = new DumpDetails("shop-prod", database, "8.0.46", at, 1) { Server = "main", Environment = "prod", Size = content.Length, Scheduled = true, Sha256 = "x" };
        return (MysqlNames.DumpName("main", database, environment, at), content, change?.Invoke(details) ?? details);
    }

    private string AddToBucket(string time, Func<DumpDetails, DumpDetails>? change = null, string environment = "prod", string database = "orders")
    {
        (string file, string content, DumpDetails details) = NewDump(time, change, environment, database);
        _bucket.Put(file, content, TestClock.Utc(time));
        _bucket.Put(file + ".json", JsonSerializer.Serialize(details, AppJson.Options), TestClock.Utc(time));
        return file;
    }

    private string AddHere(string time, Func<DumpDetails, DumpDetails>? change = null)
    {
        (string file, string content, DumpDetails details) = NewDump(time, change, "prod", "orders");
        Directory.CreateDirectory(Path.GetDirectoryName(_store.PathOf(file))!);
        File.WriteAllText(_store.PathOf(file), content);
        _store.SaveDetails(file, details);
        return file;
    }

    private void SetMode(string mode) => File.WriteAllText(_app.PathOf("mode"), mode);

    private void WriteConfig(bool withS3 = true)
    {
        // Answers like the MySQL tools in the container that is asked for.
        string docker = _app.PathOf("docker");
        File.WriteAllText(docker,
            $$"""
            #!/usr/bin/env bash
            cd '{{_app.Root}}'
            mode=$(cat mode 2>/dev/null)
            [ "$mode" != DOWN ] || { echo "Error response from daemon: container 0542af is not running" >&2; exit 1; }
            container=$4 database=${!#}
            case "$*" in
              *mysqldump*)
                echo "+$container" >> calls
                if [ "$mode" = FAIL ] || [ "$mode" = "FAIL-$database" ]; then echo "mysqldump: Got error" >&2; exit 2; fi
                [ "$mode" != SLOW ] || sleep 1
                echo "-- MySQL dump 10.13"
                echo "CREATE TABLE \`${database}_1\` ("
                if [ "$mode" = CUT ]; then exit 0; fi
                [ "$mode" = FEWER ] || echo "CREATE TABLE \`${database}_2\` ("
                echo "-- Dump completed on 2026-06-17"
                echo "-$container" >> calls ;;
              *)
                printf 'version\t8.0.46\ndatabase\torders\tutf8mb4\tutf8mb4_0900_ai_ci\t2\t0\t100\ndatabase\tusers\tutf8mb4\tutf8mb4_0900_ai_ci\t2\t0\t100\n' ;;
            esac

            """);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(docker, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _app.WriteConfig(
            $$"""
            {
              // mine
              "projects": [ { "id": "shop" } ],
              "tools": { "docker": "{{docker}}" },
              {{(withS3 ? $"\"s3\": {_bucket.Config}," : "")}}
              "mysqlTargets": [
                { "name": "shop-prod", "mode": "container", "container": "db", "database": "orders", "environment": "prod", "server": "main", "protected": true },
                { "name": "same-place", "mode": "container", "container": "db", "database": "orders", "environment": "prod", "server": "main" },
                { "name": "shop-dev", "mode": "container", "container": "db-dev", "database": "orders", "environment": "dev", "server": "main" }
              ]
            }
            """);
        _app.WriteProject("shop", """{ "id": "shop", "databases": [ "shop-prod", "shop-dev" ] }""");
    }

    private sealed class FakeNotifier : INotifier
    {
        public ConcurrentQueue<NotificationEvent> Sent { get; } = new();

        public NotificationEntry Notify(NotificationEvent notification)
        {
            Sent.Enqueue(notification);
            return new NotificationEntry("", DateTime.UtcNow, notification.Severity, notification.Title);
        }

        public string Mask(string text) => text;
    }

    private sealed class FakeLifetime : IHostApplicationLifetime
    {
        public CancellationTokenSource Stop { get; } = new();
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => Stop.Token;
        public CancellationToken ApplicationStopped => default;
        public void StopApplication() => Stop.Cancel();
    }
}
