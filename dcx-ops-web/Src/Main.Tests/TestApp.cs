using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;
using Main.Features.Projects;
using Main.Features.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Main.Tests;

/// <summary>A temp folder with its own config and data, and the real services on top of it.</summary>
public sealed class TestApp : IDisposable
{
    private readonly ServiceProvider _provider;

    public TestApp(string? root = null)
    {
        Root = root ?? Directory.CreateTempSubdirectory("dcx-ops-test-").FullName;
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(Settings).Build();
        Paths = new AppPaths(configuration);
        Config = new ConfigStore(Paths);

        var services = new ServiceCollection();
        services.AddSingleton<IConfigStore>(Config);
        services.AddSingleton<IToolResolver, ToolResolver>();
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        foreach (ToolDefinition tool in KnownTools.All)
        {
            services.AddSingleton(tool);
        }

        _provider = services.BuildServiceProvider();
        Tools = _provider.GetRequiredService<IToolResolver>();
        Runner = _provider.GetRequiredService<IProcessRunner>();
        Jobs = NewJobService();
    }

    public string Root { get; }
    public AppPaths Paths { get; }
    public ConfigStore Config { get; }
    public IConfigStore Store => Config;
    public IToolResolver Tools { get; }
    public IProcessRunner Runner { get; }
    public JobService Jobs { get; }

    public Dictionary<string, string?> Settings => new()
    {
        ["DCX_OPS_CONFIG"] = Path.Combine(Root, "local.config.json"),
        ["DCX_OPS_DATA"] = Path.Combine(Root, "data"),
        ["DCX_OPS_SSH"] = Path.Combine(Root, "default-ssh"), // never the folder of the person who runs the tests
        ["DCX_OPS_BACKGROUND"] = "off", // a test that wants it says so
    };

    /// <summary>What a restarted app would have: same data folder, empty memory.</summary>
    public JobService NewJobService()
    {
        var jobs = new JobService(Paths, Runner, NullLogger<JobService>.Instance);
        jobs.StartAsync(default).GetAwaiter().GetResult();
        return jobs;
    }

    /// <summary>With an "ssh.dir" of its own when it names none.</summary>
    /// <param name="asItIs">For a test that is about the text of the file.</param>
    public void WriteConfig(string json, bool asItIs = false) => File.WriteAllText(Paths.ConfigFile, asItIs ? json : WithSshDir(json));

    private string WithSshDir(string json)
    {
        try
        {
            if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) is not JsonObject config || config.ContainsKey("ssh"))
            {
                return json;
            }

            string section = new JsonObject { ["dir"] = PathOf("ssh-home") }.ToJsonString();
            int start = json.IndexOf('{') + 1;
            return $"{json[..start]} \"ssh\": {section}{(config.Count == 0 ? "" : ",")}{json[start..]}";
        }
        catch (JsonException)
        {
            return json; // a test about a broken file
        }
    }

    /// <summary>A project in a file of its own, as the config folder has them. The main file must name it.</summary>
    public void WriteProject(string id, string json)
    {
        Directory.CreateDirectory(PathOf("projects"));
        File.WriteAllText(ProjectPath(id), json);
    }

    public string ProjectPath(string id) => PathOf($"projects/{id}.json");

    public ProjectEditor NewEditor() => new(Config);
    public ServiceManager NewServiceManager() => new(Config, Jobs, Runner, Tools, new PortCleaner(Runner, Tools), NewEditor());

    /// <summary>An ssh folder that looks set up, with files no ssh could use. For "ssh.dir" in the config.</summary>
    public string FakeSshDir(string name = "ssh-home")
    {
        string dir = Directory.CreateDirectory(PathOf(name)).FullName;
        File.WriteAllText(Path.Combine(dir, "config"), "");
        File.WriteAllText(Path.Combine(dir, "id_dcx_ops"), "");
        return dir;
    }

    public string PathOf(string name) => Path.Combine(Root, name);

    public static ProcessSpec Bash(string script, params string[] args) => new("bash", ["-c", script, "test", ..args]);

    public string OutputOf(string jobId) => File.ReadAllText(Jobs.GetOutputPath(jobId)!);

    public static async Task<string> ReadToEndAsync(OutputLog log, long? tailBytes = null)
    {
        OutputLog.Reader reader = log.OpenReader(tailBytes);
        var text = new MemoryOutputWriter();
        byte[] buffer = new byte[1000];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        int count;
        while ((count = await reader.ReadAsync(buffer, timeout.Token)) > 0)
        {
            text.Write(buffer.AsSpan(0, count));
        }

        return text.ToString();
    }

    public static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 200; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail("Condition was not met within 10 seconds.");
    }

    public void Dispose()
    {
        _provider.Dispose();
        Directory.Delete(Root, recursive: true);
    }
}
