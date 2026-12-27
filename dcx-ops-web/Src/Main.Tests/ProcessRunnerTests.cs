using System.Diagnostics;
using System.IO.Compression;
using Main.Core.Processes;
using Main.Core.Streams;

namespace Main.Tests;

public sealed class ProcessRunnerTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly MemoryOutputWriter _output = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Pipeline_MovesALotOfData_ThroughGzipFiles_Unchanged()
    {
        string dump = _app.PathOf("dump.gz");
        string copy = _app.PathOf("copy.txt");
        int dumped = await RunAsync(new ProcessPipeline(TestApp.Bash("seq 1 300000"), TestApp.Bash("cat"))
        {
            OutputFile = dump, GzipOutput = true,
        });
        int restored = await RunAsync(new ProcessPipeline(TestApp.Bash("cat")) { InputFile = dump, GunzipInput = true, OutputFile = copy });

        Assert.Equal((0, 0), (dumped, restored));
        Assert.Equal(300000, File.ReadLines(copy).Count());
        Assert.Equal("300000", File.ReadLines(copy).Last());
        Assert.Equal("", _output.ToString());
    }

    [Fact]
    public async Task FailedStage_FailsThePipeline_AndLeavesNoOutputFile()
    {
        string dump = _app.PathOf("dump.sql");
        int exitCode = await RunAsync(new ProcessPipeline(TestApp.Bash("echo half; echo broken >&2; exit 2"), TestApp.Bash("cat")) { OutputFile = dump });

        Assert.Equal(2, exitCode);
        Assert.False(File.Exists(dump));
        Assert.False(File.Exists(dump + ".part"));
        Assert.Contains("broken", _output.ToString());
    }

    [Fact]
    public async Task ReaderThatStopsEarly_DoesNotHangTheWriter()
    {
        await RunAsync(new ProcessPipeline(TestApp.Bash("while echo y; do :; done 2>/dev/null"), TestApp.Bash("head -n 1")))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("y\n", _output.ToString());
    }

    [Fact]
    public async Task BrokenGzip_FailsInsteadOfHanging()
    {
        File.WriteAllText(_app.PathOf("bad.gz"), "this is not gzip");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            RunAsync(new ProcessPipeline(TestApp.Bash("cat")) { InputFile = _app.PathOf("bad.gz"), GunzipInput = true })
                .WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task BackgroundProcessLeftBehind_DoesNotKeepTheRunOpen()
    {
        var watch = Stopwatch.StartNew();
        await RunAsync(TestApp.Bash("sleep 15 & echo done"));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), $"took {watch.Elapsed}");
        Assert.Contains("done", _output.ToString());
        Assert.Contains("left background processes", _output.ToString());
    }

    [Fact]
    public async Task Capture_SeparatesStreams_SendsInput_AndTimesOut()
    {
        CapturedResult result = await _app.Runner.CaptureAsync(
            TestApp.Bash("cat; echo \"$SECRET\"; echo err >&2; exit 4") with
            {
                StdinText = "in\n", Env = new Dictionary<string, string?> { ["SECRET"] = "s" },
            }, TimeSpan.FromSeconds(10));
        Assert.Equal(new CapturedResult(4, "in\ns\n", "err\n", false), result);

        CapturedResult slow = await _app.Runner.CaptureAsync(TestApp.Bash("sleep 60"), TimeSpan.FromMilliseconds(300));
        Assert.True(slow.TimedOut);
        Assert.False(slow.Succeeded);
    }

    [Fact]
    public async Task OwnSettings_DoNotLeakIntoPrograms()
    {
        Environment.SetEnvironmentVariable("ASPNETCORE_LEAK_TEST", "leaked");
        try
        {
            CapturedResult result = await _app.Runner.CaptureAsync(TestApp.Bash("echo \"[$ASPNETCORE_LEAK_TEST]\""), TimeSpan.FromSeconds(10));
            Assert.Equal("[]\n", result.StdOut);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_LEAK_TEST", null);
        }
    }

    [Fact]
    public void Display_QuotesWhatAShellWouldSplit()
    {
        var pipeline = new ProcessPipeline(new ProcessSpec("docker", "exec", "db", "sh", "-c", "it's here")) { OutputFile = "a.gz", GzipOutput = true };

        Assert.Equal(@"docker exec db sh -c 'it'\''s here' | gzip > a.gz", pipeline.Display);
    }

    [Fact]
    public async Task Tools_AreDescribed_AndAConfiguredPathWins()
    {
        ToolInfo bash = (await _app.Tools.DescribeAllAsync()).Single(tool => tool.Name == "bash");
        Assert.True(bash.Found);
        Assert.Contains("bash", bash.Version);

        _app.WriteConfig("""{ "tools": { "bash": "/no/such/bash" } }""");
        Assert.Null(_app.Tools.Find("bash"));
        Assert.Throws<ToolMissingException>(() => _app.Tools.Require("bash"));
    }

    private Task<int> RunAsync(ProcessPipeline pipeline) => _app.Runner.RunAsync(pipeline, _output, default);
}
