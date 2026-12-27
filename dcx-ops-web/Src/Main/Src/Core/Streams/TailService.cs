using System.Collections.Concurrent;
using Main.Core.Processes;

namespace Main.Core.Streams;

public sealed class TailService(IProcessRunner runner) : ITailService, IStreamProvider, IHostedService
{
    /// <summary>What a viewer that joins later, or comes back after a reload, still sees.</summary>
    private const int ReplayBytes = 1024 * 1024;

    private readonly ConcurrentDictionary<string, Tail> _tails = new();

    /// <summary>Changed by tests only.</summary>
    internal TimeSpan IdleTime { get; set; } = TimeSpan.FromSeconds(30);

    public TailInfo Start(TailRequest request)
    {
        if (request.Pipeline == null == (request.Body == null))
        {
            throw new ArgumentException("A tail needs either a Pipeline or a Body.", nameof(request));
        }

        var tail = new Tail(this, request);
        tail.Run(request.Body ?? ((output, cancellationToken) => runner.RunAsync(request.Pipeline!, output, cancellationToken)));
        _tails[tail.Info.Id] = tail;
        return tail.Info;
    }

    public IReadOnlyList<TailInfo> List() => _tails.Values.Select(tail => tail.Info).OrderBy(info => info.StartedAt).ToList();

    public async Task<bool> StopAsync(string id)
    {
        if (!_tails.TryRemove(id, out Tail? tail))
        {
            return false;
        }

        await tail.StopAsync();
        return true;
    }

    public IStreamHandle? Open(string id) => _tails.TryGetValue(id, out Tail? tail) ? tail.Attach() : null;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.WhenAll(_tails.Keys.Select(StopAsync));

    private sealed class Tail
    {
        private readonly TailService _service;
        private readonly CancellationTokenSource _stop = new();
        private readonly RingOutputLog _output = new(ReplayBytes);
        private readonly Timer _idleTimer;
        private readonly object _lock = new();
        private Task _run = Task.CompletedTask;
        private int _viewers;

        public Tail(TailService service, TailRequest request)
        {
            _service = service;
            Info = new TailInfo(
                $"tail-{Guid.NewGuid():N}", request.Title, request.Project, request.CommandLine ?? request.Pipeline?.Display ?? "",
                ERunState.Running, null, null, DateTime.UtcNow);
            _idleTimer = new Timer(_ => _ = service.StopAsync(Info.Id), null, service.IdleTime, Timeout.InfiniteTimeSpan);
        }

        public TailInfo Info { get; private set; }

        public void Run(Func<IOutputWriter, CancellationToken, Task<int>> body) => _run = Task.Run(async () =>
        {
            try
            {
                int exitCode = await body(_output, _stop.Token);
                Info = Info with { State = exitCode == 0 ? ERunState.Succeeded : ERunState.Failed, ExitCode = exitCode };
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                Info = Info with { State = ERunState.Cancelled };
            }
            catch (Exception e)
            {
                Info = Info with { State = ERunState.Failed, Error = e.Message };
            }

            _output.Complete();
        });

        public async Task StopAsync()
        {
            await _idleTimer.DisposeAsync();
            await _stop.CancelAsync();
            await _run;
        }

        public IStreamHandle Attach()
        {
            lock (_lock)
            {
                _viewers++;
                SetIdleTimer(Timeout.InfiniteTimeSpan);
            }

            return new Handle(this);
        }

        private void Detach()
        {
            lock (_lock)
            {
                if (--_viewers == 0)
                {
                    SetIdleTimer(_service.IdleTime);
                }
            }
        }

        private void SetIdleTimer(TimeSpan dueTime)
        {
            try
            {
                _idleTimer.Change(dueTime, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // stopped meanwhile
            }
        }

        private sealed class Handle(Tail tail) : IStreamHandle
        {
            private int _disposed;

            public OutputLog Output => tail._output;

            public StreamStatus Status
            {
                get
                {
                    TailInfo info = tail.Info;
                    return new StreamStatus(info.Id, "tail", info.Title, info.CommandLine, info.State, info.ExitCode, info.Error);
                }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    tail.Detach();
                }
            }
        }
    }
}
