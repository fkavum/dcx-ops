using System.Text;
using Main.Core.Streams;

namespace Main.Tests;

public sealed class StreamTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task RingLog_KeepsOnlyTheEnd_AndReportsWhatWasLost()
    {
        var log = new RingOutputLog(10);
        OutputLog.Reader early = log.OpenReader();
        log.Write("abcdef"u8);
        log.Write("ghijkl"u8);
        log.Write("mn"u8);
        log.Complete();

        Assert.Equal("efghijklmn", await TestApp.ReadToEndAsync(log));
        Assert.Equal("lmn", await TestApp.ReadToEndAsync(log, tailBytes: 3));

        byte[] buffer = new byte[100];
        int count = await early.ReadAsync(buffer, default);
        Assert.StartsWith("e", Encoding.UTF8.GetString(buffer, 0, count));
        Assert.Equal(4, early.SkippedBytes);

        var small = new RingOutputLog(4);
        small.Write("0123456789"u8);
        small.Complete();
        Assert.Equal("6789", await TestApp.ReadToEndAsync(small));
    }

    [Fact]
    public async Task Tail_Replays_AndIsStoppedWhenNobodyWatches()
    {
        var tails = new TailService(_app.Runner) { IdleTime = TimeSpan.FromMilliseconds(500) };
        TailInfo tail = tails.Start(new TailRequest("Test") { Pipeline = TestApp.Bash("echo hello; sleep 300") });

        IStreamHandle viewer = tails.Open(tail.Id)!;
        await TestApp.WaitUntilAsync(() => viewer.Output.Length > 0);
        await Task.Delay(800);
        Assert.Single(tails.List()); // watched, so it stays

        Task<string> reading = TestApp.ReadToEndAsync(viewer.Output);
        viewer.Dispose();

        Assert.Equal("hello\n", await reading);
        Assert.Equal(ERunState.Cancelled, viewer.Status.State);
        Assert.Empty(tails.List());
        Assert.Null(tails.Open(tail.Id));
    }
}
