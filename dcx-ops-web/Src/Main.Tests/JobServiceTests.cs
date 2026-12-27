using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;

namespace Main.Tests;

public sealed class JobServiceTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Success_StoresOutputOfBothStreams_AndTheResult()
    {
        JobInfo started = _app.Jobs.Start(new JobRequest("test", "Hello")
        {
            Project = "app",
            Pipeline = TestApp.Bash("echo out; echo err >&2"),
            Meta = new Dictionary<string, string> { ["file"] = "x" },
        });
        JobInfo ended = await _app.Jobs.WaitAsync(started.Id);

        Assert.Equal(ERunState.Succeeded, ended.State);
        Assert.Equal(0, ended.ExitCode);
        Assert.NotNull(ended.StartedAt);
        Assert.NotNull(ended.EndedAt);
        string output = _app.OutputOf(started.Id);
        Assert.Contains("out\n", output);
        Assert.Contains("err\n", output);

        JobInfo afterRestart = _app.NewJobService().Get(started.Id)!;
        Assert.Equal(ended with { Meta = afterRestart.Meta }, afterRestart);
        Assert.Equal("x", afterRestart.Meta["file"]);
    }

    [Fact]
    public async Task NonZeroExitCode_IsFailed()
    {
        JobInfo job = await RunAsync(TestApp.Bash("exit 7"));

        Assert.Equal(ERunState.Failed, job.State);
        Assert.Equal(7, job.ExitCode);
    }

    [Fact]
    public async Task ProgramThatDoesNotExist_IsFailed_WithAMessage()
    {
        JobInfo job = await RunAsync(new ProcessSpec("no-such-program-here"));

        Assert.Equal(ERunState.Failed, job.State);
        Assert.Contains("no-such-program-here", job.Error);
    }

    [Fact]
    public async Task ScriptThatAsksAQuestion_GetsEndOfInput_AndDoesNotHang()
    {
        JobInfo job = await RunAsync(TestApp.Bash("read -r answer || echo no answer"));

        Assert.Contains("no answer", _app.OutputOf(job.Id));
    }

    [Fact]
    public async Task Cancel_StopsTheWholeProcessTree()
    {
        string pidFile = _app.PathOf("child.pid");
        // The parent ignores the polite signal, so this also covers the forced stop.
        JobInfo job = _app.Jobs.Start(new JobRequest("test", "Long")
        {
            Pipeline = TestApp.Bash("trap '' TERM; bash -c 'echo $$ > \"$0\"; sleep 300; true' \"$1\"; sleep 300", pidFile),
        });
        await TestApp.WaitUntilAsync(() => File.Exists(pidFile) && File.ReadAllText(pidFile).EndsWith('\n'));
        int child = int.Parse(File.ReadAllText(pidFile));

        JobInfo cancelled = (await _app.Jobs.CancelAsync(job.Id))!;

        Assert.Equal(ERunState.Cancelled, cancelled.State);
        Assert.Null(cancelled.ExitCode);
        await TestApp.WaitUntilAsync(() => !IsRunning(child));
        Assert.Equal(ERunState.Cancelled, _app.NewJobService().Get(job.Id)!.State);
    }

    [Fact]
    public async Task JobThatWasRunningWhenTheAppDied_IsInterrupted_AndKeepsItsOutput()
    {
        JobInfo job = _app.Jobs.Start(new JobRequest("test", "Long") { Pipeline = TestApp.Bash("echo started; sleep 300") });
        await TestApp.WaitUntilAsync(() => _app.OutputOf(job.Id).Contains("started"));

        JobService restarted = _app.NewJobService(); // same files, while job.json still says "running"
        JobInfo found = restarted.Get(job.Id)!;

        Assert.Equal(ERunState.Interrupted, found.State);
        Assert.NotNull(found.EndedAt);
        using IStreamHandle stream = restarted.Open(job.Id)!;
        Assert.Contains("started", await TestApp.ReadToEndAsync(stream.Output));

        await _app.Jobs.CancelAsync(job.Id);
    }

    [Fact]
    public async Task ShutdownOfTheApp_StopsJobs_AsInterrupted()
    {
        JobInfo job = _app.Jobs.Start(new JobRequest("test", "Long") { Pipeline = TestApp.Bash("sleep 300") });
        await TestApp.WaitUntilAsync(() => _app.Jobs.Get(job.Id)!.State == ERunState.Running);

        await _app.Jobs.StopAsync(default);

        Assert.Equal(ERunState.Interrupted, _app.Jobs.Get(job.Id)!.State);
    }

    [Fact]
    public async Task SameConcurrencyKey_RunsOneAfterTheOther_AndAQueuedJobCanBeCancelled()
    {
        JobRequest request = new("test", "Queued") { Pipeline = TestApp.Bash("sleep 300"), ConcurrencyKey = "db" };
        JobInfo first = _app.Jobs.Start(request);
        await TestApp.WaitUntilAsync(() => _app.Jobs.Get(first.Id)!.State == ERunState.Running);
        JobInfo second = _app.Jobs.Start(request);
        JobInfo third = _app.Jobs.Start(request with { Pipeline = TestApp.Bash("echo third") });

        await Task.Delay(200);
        Assert.Equal(ERunState.Queued, _app.Jobs.Get(second.Id)!.State);
        Assert.Equal(3, _app.Jobs.List(new JobQuery(Active: true)).Count);

        Assert.Equal(ERunState.Cancelled, (await _app.Jobs.CancelAsync(second.Id))!.State);
        await _app.Jobs.CancelAsync(first.Id);
        Assert.Equal(ERunState.Succeeded, (await _app.Jobs.WaitAsync(third.Id)).State);
    }

    [Fact]
    public async Task Body_RunsSeveralSteps_AndItsExceptionFailsTheJob()
    {
        JobInfo job = _app.Jobs.Start(new JobRequest("test", "Steps")
        {
            CommandLine = "two steps",
            Body = async (context, cancellationToken) =>
            {
                await context.RunAsync(TestApp.Bash("echo one"), cancellationToken);
                context.SetMeta("step", "two");
                throw new InvalidOperationException("upload refused");
            },
        });
        job = await _app.Jobs.WaitAsync(job.Id);

        Assert.Equal(ERunState.Failed, job.State);
        Assert.Equal("upload refused", job.Error);
        Assert.Equal("two", job.Meta["step"]);
        Assert.Contains("one\n", _app.OutputOf(job.Id));
    }

    [Fact]
    public async Task Viewer_GetsStoredOutputFirst_ThenFollows_ThenTheEnd()
    {
        string go = _app.PathOf("go");
        JobInfo job = _app.Jobs.Start(new JobRequest("test", "Follow")
        {
            Pipeline = TestApp.Bash("echo before; while [ ! -e \"$1\" ]; do sleep 0.05; done; echo after", go),
        });
        await TestApp.WaitUntilAsync(() => _app.OutputOf(job.Id).Contains("before"));

        using IStreamHandle stream = _app.Jobs.Open(job.Id)!;
        Task<string> reading = TestApp.ReadToEndAsync(stream.Output);
        File.WriteAllText(go, "");

        Assert.Matches("before\nafter\n$", await reading);
        Assert.Equal(ERunState.Succeeded, stream.Status.State);
    }

    private async Task<JobInfo> RunAsync(ProcessSpec spec) =>
        await _app.Jobs.WaitAsync(_app.Jobs.Start(new JobRequest("test", "Test") { Pipeline = spec }).Id);

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
