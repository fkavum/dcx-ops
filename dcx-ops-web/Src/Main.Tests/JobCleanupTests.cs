using System.Text.Json;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Scheduling;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Logs.Alerts;
using Main.Features.Mysql.Backups;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Main.Tests;

public sealed class JobCleanupTests : IDisposable
{
    private const int Megabyte = 1024 * 1024;

    private readonly TestApp _app = new();
    private readonly TestClock _clock = new("2026-06-01 12:00");
    private int _count;

    public JobCleanupTests() => Limits(days: 30, jobs: 2000, megabytes: 1024);

    public void Dispose() => _app.Dispose();

    [Fact]
    public void Defaults_AreThirtyDays_2000Jobs_AndAGigabyte()
    {
        _app.WriteConfig("{}");
        JobHistoryConfig limits = Cleanup().Preview().Limits;
        Assert.Equal((30, 2000, 1024), (limits.Days, limits.MaxJobs, limits.MaxMegabytes));
    }

    [Fact]
    public void Age_CountsFromTheEnd()
    {
        string old = Job(days: 31), service = Job(days: 80, endedDays: 29), young = Job(days: 30 - 0.01), last = Job(days: 0.5);
        JobService jobs = _app.NewJobService();
        JobHistory preview = Cleanup(jobs).Preview();
        Assert.Equal((4, 1, 0), (preview.Jobs, preview.RemoveJobs, preview.Kept));
        Assert.True(preview.Bytes > preview.RemoveBytes && preview.RemoveBytes > 0);
        Assert.Equal(4, Folders().Count); // a preview removes nothing

        CleanupResult result = Cleanup(jobs).CleanUp();
        Assert.Equal((preview.RemoveJobs, preview.RemoveBytes), (result.Jobs, result.Bytes));
        Assert.Equal([service, young, last], Folders().Order());
        Assert.Null(jobs.Get(old));
        Assert.Equal(3, jobs.List().Count);
        Assert.Equal("Nothing to remove", Cleanup(jobs).CleanUp().ToString());
    }

    [Fact]
    public void Count_RemovesTheOldest()
    {
        List<string> ids = Enumerable.Range(0, 10).Select(i => Job(days: 20 - i)).ToList();
        Limits(jobs: 4);
        Cleanup().CleanUp();
        Assert.Equal(ids.TakeLast(4).Order(), Folders());
    }

    [Fact]
    public void Size_RemovesTheOldest()
    {
        List<string> ids = Enumerable.Range(0, 6).Select(i => Job(days: 20 - i, bytes: Megabyte)).ToList();
        Limits(megabytes: 3);
        Cleanup().CleanUp();
        Assert.Equal(ids.TakeLast(2).Order(), Folders()); // 3 MB and three job.json are too much
    }

    [Fact]
    public void OneHugeOutput_DoesNotPushOutTheOthers()
    {
        List<string> ids = Enumerable.Range(0, 5).Select(i => Job(days: 20 - i, bytes: 1000)).ToList();
        ids.Add(Job(days: 0.2, bytes: 5 * Megabyte));
        Limits(megabytes: 2);
        Assert.Equal(0, Cleanup().CleanUp().Jobs);
        Assert.Equal(ids.Order(), Folders());
    }

    [Fact]
    public void WhatIsYoung_Stays_WhateverTheLimits()
    {
        List<string> ids = Enumerable.Range(0, 5).Select(i => Job(days: 0.9 - i * 0.1, bytes: Megabyte)).ToList();
        string old = Job(days: 1.1), older = Job(days: 5, kind: "other"), another = Job(days: 6, kind: "other");
        Limits(days: 1, jobs: 1, megabytes: 1);
        JobHistory preview = Cleanup().Preview();
        Cleanup().CleanUp();
        Assert.Equal([..ids.Append(older).Order()], Folders());
        Assert.Equal((2, 6), (preview.RemoveJobs, preview.Kept));
        Assert.DoesNotContain(Folders(), id => id == old || id == another);
    }

    [Fact]
    public async Task WhatRunsOrWaits_Stays()
    {
        JobRequest request = new("test", "Long") { Pipeline = TestApp.Bash("sleep 300"), ConcurrencyKey = "one" };
        JobInfo running = _app.Jobs.Start(request), waiting = _app.Jobs.Start(request);
        await TestApp.WaitUntilAsync(() => _app.Jobs.Get(running.Id)!.State == ERunState.Running || _app.Jobs.Get(waiting.Id)!.State == ERunState.Running);
        Limits(days: 1, jobs: 1, megabytes: 1);
        _clock.Now = DateTime.UtcNow.AddDays(400);

        Assert.Equal(0, Cleanup(_app.Jobs).CleanUp().Jobs);
        Assert.False(_app.Jobs.Remove(running.Id));
        Assert.False(_app.Jobs.Remove(waiting.Id));
        Assert.Equal(2, _app.Jobs.List().Count);
        await _app.Jobs.CancelAsync(running.Id);
        await _app.Jobs.CancelAsync(waiting.Id);

        // The last of its kind stays also then.
        Assert.Equal(1, Cleanup(_app.Jobs).CleanUp().Jobs);
        Assert.Single(_app.Jobs.List());
    }

    [Fact]
    public void TheLastOfEachKind_AndOfEachScheduledDatabase_Stay()
    {
        Job(days: 100, kind: "script");
        string script = Job(days: 90, kind: "script"), restore = Job(days: 300, kind: "mysql-restore");
        Job(days: 99, kind: "mysql-dump", target: "a", database: "x");
        string good = Job(days: 98, kind: "mysql-dump", target: "a", database: "x");
        Job(days: 97, kind: "mysql-dump", target: "a", database: "x", state: ERunState.Failed);
        string bad = Job(days: 96, kind: "mysql-dump", target: "a", database: "x", state: ERunState.Failed);
        string other = Job(days: 95, kind: "mysql-dump", target: "a", database: "y"), second = Job(days: 94, kind: "mysql-dump", target: "b", database: "x");
        string byHand = Job(days: 50, kind: "mysql-dump");

        Assert.Equal(3, Cleanup().CleanUp().Jobs);
        Assert.Equal(new[] { script, restore, good, bad, other, second, byHand }.Order(), Folders());
    }

    [Fact]
    public void FoldersThatAreNoJob()
    {
        string job = Job(days: 0.5);
        string half = Folder("20260101-000000-aaaaaa.removed", days: 0), broken = Folder("20260101-000000-bbbbbb", days: 40), fresh = Folder("20260101-000000-cccccc", days: 2), foreign = Folder("my notes", days: 400);
        File.WriteAllText(Path.Combine(half, "job.json"), File.ReadAllText(Path.Combine(_app.Paths.JobsDir, job, "job.json")));
        JobService jobs = _app.NewJobService();
        Assert.Single(jobs.List());

        Cleanup(jobs).CleanUp();
        Assert.False(Directory.Exists(half) || Directory.Exists(broken));
        Assert.True(Directory.Exists(fresh) && Directory.Exists(foreign));

        string Folder(string name, double days)
        {
            string path = Directory.CreateDirectory(Path.Combine(_app.Paths.JobsDir, name)).FullName;
            Directory.SetLastWriteTimeUtc(path, _clock.Now.AddDays(-days));
            return path;
        }
    }

    [Fact]
    public void Settings_AreChecked_AndTheRestOfTheFileStays()
    {
        _app.WriteConfig("""{ /* mine */ "jobHistory": { "later": 1 }, "tools": {} }""");
        Cleanup().Save(new JobHistoryConfig { Days = 7, MaxJobs = 50, MaxMegabytes = 20 });
        string text = File.ReadAllText(_app.Paths.ConfigFile);
        Assert.Contains("/* mine */", text);
        Assert.Contains("\"later\": 1", text);
        Assert.Equal(7, Cleanup().Preview().Limits.Days);
        Assert.Equal(400, Assert.Throws<ApiException>(() => Cleanup().Save(new JobHistoryConfig { Days = 0 })).Status);
        Assert.Throws<ApiException>(() => Cleanup().Preview(new JobHistoryConfig { MaxMegabytes = 0 }));

        // By hand anything can be in there; then the defaults count, and a file that cannot be read removes nothing.
        Limits(days: 0);
        Assert.Equal(30, Cleanup().Preview().Limits.Days);
        Assert.Contains(_app.Config.Current.Warnings, warning => warning.StartsWith("jobHistory: "));
        Job(days: 100);
        Job(days: 90);
        _app.WriteConfig("{ nonsense");
        Assert.Equal(409, Assert.Throws<ApiException>(() => Cleanup().CleanUp()).Status);
        Assert.Equal(2, Folders().Count);
    }

    [Fact]
    public async Task ItIsADailyTask()
    {
        Job(days: 100);
        Job(days: 90);
        BackgroundTask task = Assert.Single(new JobCleanupTask(Cleanup()).GetTasks());
        Assert.Equal("Daily at 04:40", ScheduleTimes.Describe(task.Schedule));
        Assert.StartsWith("Removed 1 job, 0", await task.Run(default));
    }

    // ---- the other files that grow

    [Fact]
    public async Task ATaskThatIsGone_IsForgottenAfterThreeMonths()
    {
        List<BackgroundTask> tasks = [NewTask("a"), NewTask("b")];
        var scheduler = new BackgroundScheduler([new Source(tasks)], _app.Paths, new ConfigurationBuilder().Build(), _clock, NullLogger<BackgroundScheduler>.Instance);
        scheduler.SetEnabled("b", false);
        scheduler.Tick();
        BackgroundTask b = tasks[1];
        tasks.RemoveAt(1);
        scheduler.Tick();

        // Back in time: it is as it was.
        _clock.Now = _clock.Now.AddDays(80);
        scheduler.Tick();
        tasks.Add(b);
        scheduler.Tick();
        Assert.False(scheduler.Get("b")!.Enabled);

        tasks.RemoveAt(1);
        scheduler.Tick();
        _clock.Now = _clock.Now.AddDays(91);
        scheduler.Tick();
        await scheduler.WaitAsync();
        string file = File.ReadAllText(Path.Combine(_app.Paths.DataDir, "background", "tasks.json"));
        Assert.Contains("\"a\"", file);
        Assert.DoesNotContain("\"b\"", file);

        static BackgroundTask NewTask(string id) => new(id, id, ScheduleConfig.EveryMinutes(5), _ => Task.FromResult<string?>(null));
    }

    [Fact]
    public void WhatIsKnownAboutRemovedBackupsAndRules_IsForgottenAfterThreeMonths()
    {
        var states = new BackupStates(_app.Paths, NullLogger<BackupStates>.Instance);
        foreach ((string name, int days) in new[] { ("old", 100), ("recent", 80), ("there", 100) })
        {
            states.Use(name, state => state.Since = _clock.Now.AddDays(-days));
        }

        states.SwitchOffWhere(name => name != "there", _clock.Now);
        string file = File.ReadAllText(Path.Combine(_app.Paths.DataDir, "backups", "state.json"));
        Assert.True(file.Contains("\"recent\"") && file.Contains("\"there\"") && !file.Contains("\"old\""));

        using var store = new AlertStore(_app.Paths, NullLogger<AlertStore>.Instance);
        store.Add("gone", "a", Match(days: 100));
        store.Add("gone", "b", Match(days: 10));
        store.Add("shop", "c", Match(days: 100));
        store.Forget(new HashSet<string> { AlertStore.KeyOf("shop", "c") }, _clock.Now.AddDays(-90));
        Assert.Equal((0, 1, 1), (store.GetMatches("gone", "a").Count, store.GetMatches("gone", "b").Count, store.GetMatches("shop", "c").Count));

        AlertMatch Match(int days) => new(_clock.Now.AddDays(-days), "web", "prod", "docker", null, "x", EMatchOutcome.Alerted, 1);
    }

    // ---- helpers

    private sealed class Source(List<BackgroundTask> tasks) : IBackgroundTaskSource
    {
        public IEnumerable<BackgroundTask> GetTasks() => tasks;
    }

    private JobCleanup Cleanup(JobService? jobs = null) => new(jobs ?? _app.NewJobService(), _app.Config, _app.Paths, _clock);

    private void Limits(int days = 365, int jobs = 2000, int megabytes = 1024) =>
        _app.WriteConfig($$"""{ "jobHistory": { "days": {{days}}, "maxJobs": {{jobs}}, "maxMegabytes": {{megabytes}} } }""");

    private List<string> Folders() => Directory.GetDirectories(_app.Paths.JobsDir).Select(folder => Path.GetFileName(folder)).Order().ToList();

    /// <summary>One that ran so many days ago, as it is on disk.</summary>
    private string Job(double days, double? endedDays = null, string kind = "test", int bytes = 10, string? target = null, string? database = null, ERunState state = ERunState.Succeeded)
    {
        DateTime created = _clock.Now.AddDays(-days);
        string id = $"{created:yyyyMMdd-HHmmss}-{++_count:x6}";
        string folder = Directory.CreateDirectory(Path.Combine(_app.Paths.JobsDir, id)).FullName;
        File.WriteAllText(Path.Combine(folder, "output.log"), new string('x', bytes));
        File.WriteAllText(Path.Combine(folder, "job.json"), JsonSerializer.Serialize(new JobInfo(id, kind, "Test", null, "x")
        {
            State = state, CreatedAt = created, StartedAt = created, EndedAt = _clock.Now.AddDays(-(endedDays ?? days)),
            Meta = target == null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["target"] = target, ["database"] = database!, ["scheduled"] = "true" },
        }, AppJson.Indented));
        return id;
    }
}
