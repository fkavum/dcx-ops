using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Mysql;
using Main.Features.Mysql.Backups;
using Main.Features.Status;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

namespace Main.Tests;

/// <summary>Backups through the whole app; with Docker also against a real MySQL.</summary>
public sealed class BackupApiTests : IClassFixture<MysqlServer>, IDisposable
{
    private readonly TestApp _files = new();
    private readonly FakeBucket _bucket = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;
    private readonly MysqlServer _server;

    public BackupApiTests(MysqlServer server)
    {
        _server = server;
        _files.WriteConfig($$"""
            { "s3": {{_bucket.Config}},
              "mysqlTargets": [ { "name": "live", "mode": "container", "container": "{{server.Container}}", "database": "awk", "password": {{JsonSerializer.Serialize(MysqlServer.Password)}}, "server": "main", "environment": "prod" } ] }
            """);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            foreach ((string key, string? value) in _files.Settings)
            {
                builder.UseSetting(key, value);
            }
        });
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _factory.Dispose();
        _bucket.Dispose();
        _files.Dispose();
    }

    private async Task<BackupInfo> GetAsync(string target = "live") => (await _client.GetFromJsonAsync<BackupOverview>("/api/mysql/backups", AppJson.Options))!.Targets.Single(info => info.Target == target);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body = null)
    {
        HttpResponseMessage answer = await _client.SendAsync(new HttpRequestMessage(method, "/api/mysql/backups" + path) { Content = body == null ? null : JsonContent.Create(body, options: AppJson.Options) });
        string text = await answer.Content.ReadAsStringAsync();
        Assert.True(answer.IsSuccessStatusCode, text);
        return JsonSerializer.Deserialize<T>(text, AppJson.Options)!;
    }

    [Fact]
    public async Task TheSchedule_IsSavedSwitchedAndRemoved()
    {
        Assert.Null((await GetAsync()).Backup);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync("/api/mysql/backups/live/run", null)).StatusCode);

        await SendAsync<BackupOverview>(HttpMethod.Put, "/live", new BackupConfig { Enabled = true, Upload = true, KeepLast = 3 });
        BackupInfo info = await GetAsync();
        Assert.Equal(("Daily at 03:30", true, false), (info.ScheduleText, info.Backup!.Enabled, info.IsOverdue));
        Assert.StartsWith("Keeps the last 3 backups", info.Rules);

        await SendAsync<BackupOverview>(HttpMethod.Put, "/live/enabled", new EnabledRequest(false));
        Assert.False((await GetAsync()).Backup!.Enabled);

        BackupPreview preview = await SendAsync<BackupPreview>(HttpMethod.Post, "/preview", new BackupPreviewRequest("live", new BackupConfig { Upload = true, KeepDays = 2 }));
        Assert.Equal((null, 0, "2 days without a good backup"), (preview.Problem, preview.Now.Count, preview.OverdueText));
        preview = await SendAsync<BackupPreview>(HttpMethod.Post, "/preview", new BackupPreviewRequest("live", new BackupConfig { KeepDays = 0 }));
        Assert.StartsWith("What is kept must be", preview.Problem);
        Assert.Empty((await SendAsync<BackupFileMarks>(HttpMethod.Get, "/files")).Scheduled);

        // A new name keeps what is known about it.
        _factory.Services.GetRequiredService<BackupStates>().Use("live", state => state.Skips = 2);
        HttpResponseMessage renamed = await _client.PutAsJsonAsync("/api/mysql/targets/live", new TargetForm("live2", [], "prod", EMysqlMode.Container, null, "db", null, 0, "awk", "root", null, false, "main"), AppJson.Options);
        Assert.True(renamed.IsSuccessStatusCode, await renamed.Content.ReadAsStringAsync());
        Assert.Equal(2, (await GetAsync("live2")).Skips);

        await SendAsync<BackupOverview>(HttpMethod.Delete, "/live2");
        Assert.Null((await GetAsync("live2")).Backup);
        Assert.DoesNotContain("backup", File.ReadAllText(_files.Paths.ConfigFile));
    }

    [DockerFact]
    public async Task ARealDatabase_IsBackedUp_AndCanBeRestored()
    {
        // A trigger that is created in the middle of several statements keeps the ";" behind it, and MySQL's own dump of it cannot be restored then.
        await using (MySqlConnection admin = await _server.AdminAsync())
        {
            foreach (string sql in new[] { "DROP TRIGGER awk.trg", "CREATE TRIGGER awk.trg AFTER INSERT ON awk.parent FOR EACH ROW INSERT INTO awk.log VALUES (NEW.id)", "DROP EVENT awk.ev", "CREATE EVENT awk.ev ON SCHEDULE EVERY 1 DAY DISABLE DO INSERT INTO awk.t VALUES (97, 'e')" })
            {
                await MysqlServer.ExecuteAsync(admin, sql);
            }
        }

        string before = await _server.FingerprintAsync();
        await SendAsync<BackupOverview>(HttpMethod.Put, "/live", new BackupConfig { Upload = true, AllDatabases = true, KeepLast = 1 });
        for (int i = 0; i < 2; i++)
        {
            await SendAsync<BackupOverview>(HttpMethod.Post, "/live/run");
            await TestApp.WaitUntilAsync(() => GetAsync().Result is { RunningSince: null, Last: not null });
            BackupInfo info = await GetAsync();
            Assert.True(info.Last!.Result == EBackupResult.Succeeded, info.Last.Message);
            Assert.Equal(i, info.Last.Removed);
            BackupPart part = Assert.Single(info.Last.Parts);
            Assert.Equal(("awk", 7), (part.Database, part.Tables)); // with the odd names, and the view
        }

        string file = Assert.Single(_bucket.Items.Keys, name => name.EndsWith(".gz"));
        Assert.Equal([file], (await SendAsync<BackupFileMarks>(HttpMethod.Get, "/files")).Scheduled);
        DumpStore store = _factory.Services.GetRequiredService<DumpStore>();
        Assert.Empty(store.List());

        IJobService jobs = _factory.Services.GetRequiredService<IJobService>();
        JobInfo job = await jobs.WaitAsync((await SendAsync<JobInfo>(HttpMethod.Post, "/restore-test", new RestoreTestRequest(EDumpSource.S3, file))).Id).WaitAsync(TimeSpan.FromMinutes(5));
        string output = File.ReadAllText(Path.Combine(_files.Paths.JobsDir, job.Id, "output.log"));
        Assert.True(job.State == ERunState.Succeeded, job.Error + "\n" + output);
        Assert.Equal("6 tables, 1 view, 5,008 rows", job.Meta["result"]);
        Assert.Contains("odd `name: 3 rows", output);
        Assert.Contains("The container is removed.", output);
        Assert.Empty(store.List()); // the download is gone, too
        Assert.Equal(before, await _server.FingerprintAsync());
        string left = (await _files.Runner.CaptureAsync(new ProcessSpec("docker", "ps", "-a", "--format", "{{.Names}}"), TimeSpan.FromSeconds(20))).StdOut;
        Assert.DoesNotContain("dcx-ops-restore-test-", left);
    }
}
