using System.Text.Json;
using Main.Core.Config;

namespace Main.Tests;

public sealed class ConfigTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public void MissingFile_IsAStatus_NotAnError()
    {
        ConfigSnapshot snapshot = _app.Config.Current;

        Assert.Equal(EConfigStatus.Missing, snapshot.Status);
        Assert.Empty(snapshot.Config.Projects);
    }

    [Fact]
    public void ExampleConfig_LoadsWithoutBrokenReferences()
    {
        _app.WriteConfig(File.ReadAllText(_app.Paths.ExampleConfigFile).Replace("{ \"id\": \"my-other-app\", \"file\": \"my-other-app/dcx-ops.project.json\" }", ""));
        _app.WriteProject("my-app", File.ReadAllText(Path.Combine(Path.GetDirectoryName(_app.Paths.ExampleConfigFile)!, "example.project.json")));

        ConfigSnapshot snapshot = _app.Config.Current;

        Assert.Null(snapshot.Error);
        Assert.Equal(EConfigStatus.Ok, snapshot.Status);
        Assert.NotEmpty(snapshot.Config.Projects);
        Assert.All(snapshot.Warnings, warning => Assert.Contains(ConfigValidator.Placeholder, warning));
    }

    [Fact]
    public void ChangedFile_IsReadAgain()
    {
        _app.WriteConfig("""{ "hosts": [ { "name": "one" } ] }""");
        Assert.Single(_app.Config.Current.Config.Hosts);

        _app.WriteConfig("""{ "hosts": [ { "name": "one" }, { "name": "two", "kind": "local" } ] }""");

        Assert.Equal(["one", "two"], _app.Config.Current.Config.Hosts.Select(host => host.Name));
        Assert.True(_app.Config.Current.Config.IsLocalHost("two"));
        Assert.False(_app.Config.Current.Config.IsLocalHost("one"));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "hosts": [ { "name": "same" }, { "name": "same" } ] }""")]
    [InlineData("""{ "projects": [ { "id": "Not Valid" } ] }""")]
    public void UnusableFile_IsInvalid_WithAMessage(string json)
    {
        _app.WriteConfig(json);

        Assert.Equal(EConfigStatus.Invalid, _app.Config.Current.Status);
        Assert.False(string.IsNullOrEmpty(_app.Config.Current.Error));
    }

    [Fact]
    public void BrokenReferencesAndPlaceholders_AreWarnings()
    {
        _app.WriteConfig("""
            {
              "hosts": [ { "name": "lab", "address": "CHANGE_ME" } ],
              "projects": [ { "id": "app", "databases": [ "nope" ], "scripts": [ { "id": "s", "path": "s.sh", "host": "gone" } ] } ],
            }
            """);

        IReadOnlyList<string> warnings = _app.Config.Current.Warnings;

        Assert.Equal(3, warnings.Count);
        Assert.Contains(warnings, warning => warning.Contains("\"nope\""));
        Assert.Contains(warnings, warning => warning.Contains("\"gone\""));
        Assert.Contains(warnings, warning => warning.StartsWith("hosts/lab/address"));
    }

    [Fact]
    public void Secrets_AreMasked_AndTheStoredConfigKeepsThem()
    {
        _app.WriteConfig("""
            {
              "mysqlTargets": [ { "name": "db", "password": "pw-1" }, { "name": "open", "password": "" } ],
              "s3": { "bucket": "dumps", "accessKey": "ak-2", "secretKey": "sk-3" },
              "projects": [ { "id": "app", "scripts": [ { "id": "s", "env": { "TOKEN": "tk-4" } } ] } ]
            }
            """);

        AppConfig config = _app.Config.Current.Config;
        string json = JsonSerializer.Serialize(config, SecretMask.JsonOptions);

        Assert.All(new[] { "pw-1", "ak-2", "sk-3", "tk-4" }, secret => Assert.DoesNotContain(secret, json));
        Assert.Contains("\"bucket\":\"dumps\"", json);
        Assert.Contains($"\"TOKEN\":\"{SecretMask.Mask}\"", json);
        Assert.Contains("\"password\":\"\"", json); // "not set" stays visible
        Assert.Equal("pw-1", config.FindMysqlTarget("db")!.Password);
    }
}
