using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Jobs;
using Main.Features.Ssh;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Main.Tests;

/// <summary>Through the real pipeline, in memory.</summary>
public sealed class ApiTests : IDisposable
{
    private readonly TestApp _files = new();
    private readonly WebApplicationFactory<Program> _factory;

    public ApiTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            foreach ((string key, string? value) in _files.Settings)
            {
                builder.UseSetting(key, value);
            }
        });
    }

    public void Dispose()
    {
        _factory.Dispose();
        _files.Dispose();
    }

    [Fact]
    public async Task Config_AnswersWithoutAFile_AndMasksSecrets()
    {
        HttpClient client = _factory.CreateClient();
        Assert.Contains("\"status\":\"missing\"", await client.GetStringAsync("/api/config"));

        _files.WriteConfig("""{ "mysqlTargets": [ { "name": "db", "password": "pw-1" } ] }""");
        string json = await client.GetStringAsync("/api/config");

        Assert.Contains("\"status\":\"ok\"", json);
        Assert.DoesNotContain("pw-1", json);
    }

    /// <summary>~/.dcx-ops/ssh is that of the person who runs the tests, and a change of a host rewrites the ssh config.</summary>
    [Fact]
    public async Task WithoutAnSshDir_TheFolderIsThatOfTheTest_NeverTheRealOne()
    {
        IConfigStore store = _factory.Services.GetRequiredService<IConfigStore>();
        string folder = _files.PathOf("default-ssh");
        Assert.Equal(folder, SshHome.Of(store.Config).Dir); // no file
        _files.WriteConfig("{ broken", asItIs: true);
        Assert.Equal(folder, SshHome.Of(store.Config).Dir);
        _files.WriteConfig("""{ "ssh": { "dir": null } }""", asItIs: true);
        Assert.Equal(folder, SshHome.Of(store.Config).Dir);
        _files.WriteConfig($$"""{ "ssh": { "dir": "{{_files.PathOf("own")}}" } }""", asItIs: true);
        Assert.Equal(_files.PathOf("own"), SshHome.Of(store.Config).Dir); // what the config says wins
        _files.WriteConfig("{}", asItIs: true);
        Assert.Equal(folder, SshHome.Of(store.Config).Dir);

        HttpResponseMessage saved = await _factory.CreateClient().PostAsJsonAsync("/api/ssh/hosts", new { name = "box", kind = "remote", address = "box.example", port = 22, user = "me" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Contains("Host box", File.ReadAllText(Path.Combine(folder, "config")));
        Assert.DoesNotContain("\"ssh\"", File.ReadAllText(_files.Paths.ConfigFile));

        // Outside the tests nothing is different.
        Assert.Equal("~/.dcx-ops/ssh", new AppPaths(new ConfigurationBuilder().Build()).DefaultSshDir);
    }

    [Fact]
    public async Task OtherPagesInTheBrowser_AreRefused()
    {
        HttpClient client = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync("http://localhost", "https://evil.example"));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync("http://localhost", "http://localhost:3000"));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync("http://evil.example", null));
        Assert.Equal(HttpStatusCode.OK, await PostAsync("http://localhost", "http://localhost"));

        async Task<HttpStatusCode> PostAsync(string host, string? origin)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"{host}/api/system/self-test/job") { Content = JsonContent.Create(new { seconds = 1 }) };
            if (origin != null)
            {
                request.Headers.Add("Origin", origin);
            }

            return (await client.SendAsync(request)).StatusCode;
        }
    }

    [Fact]
    public async Task UnknownAddresses_AnswerJson404()
    {
        HttpClient client = _factory.CreateClient();
        foreach (string path in new[] { "/api/nope", "/api/jobs/nope" })
        {
            HttpResponseMessage response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Contains("\"error\":", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task WebSocket_SendsInfo_Output_End_AndThenCloses()
    {
        HttpClient client = _factory.CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/system/self-test/job", new { seconds = 1, fail = true });
        JobInfo job = (await response.Content.ReadFromJsonAsync<JobInfo>(AppJson.Options))!;

        (List<JsonElement> messages, string output) = await ReadStreamAsync(job.Id);

        Assert.Equal(["info", "end"], messages.Select(message => message.GetProperty("type").GetString()));
        Assert.Equal("failed", messages[^1].GetProperty("state").GetString());
        Assert.Equal(3, messages[^1].GetProperty("exitCode").GetInt32());
        Assert.Contains("1 of 1", output);

        (messages, _) = await ReadStreamAsync("nope");
        Assert.Equal("notFound", Assert.Single(messages).GetProperty("type").GetString());
    }

    private async Task<(List<JsonElement> Messages, string Output)> ReadStreamAsync(string id)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        WebSocket socket = await _factory.Server.CreateWebSocketClient().ConnectAsync(new Uri($"ws://localhost/api/streams/{id}"), timeout.Token);
        List<JsonElement> messages = [];
        var output = new StringBuilder();
        byte[] buffer = new byte[128 * 1024];
        while (true)
        {
            WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, timeout.Token);
            string text = Encoding.UTF8.GetString(buffer, 0, result.Count);
            switch (result.MessageType)
            {
                case WebSocketMessageType.Text:
                    messages.Add(JsonDocument.Parse(text).RootElement);
                    break;
                case WebSocketMessageType.Binary:
                    output.Append(text);
                    break;
                default:
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
                    return (messages, output.ToString());
            }
        }
    }
}
