using System.Collections.Concurrent;
using System.Text.Json;
using Main.Core.Common;
using Main.Core.Processes;
using Main.Core.Streams;

namespace Main.Features.Jobs;

public sealed class JobService(AppPaths paths, IProcessRunner runner, ILogger<JobService> logger) : IJobService, IStreamProvider, IHostedService
{
    private const string InfoFile = "job.json";
    internal const string OutputFile = "output.log";

    /// <summary>Ending of a folder that is being deleted. One that is left over is deleted later, and never read.</summary>
    internal const string RemovedEnding = ".removed";

    private readonly ConcurrentDictionary<string, Job> _jobs = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _queues = new();
    private volatile bool _stopping;

    public JobInfo Start(JobRequest request)
    {
        if (request.Pipeline == null == (request.Body == null))
        {
            throw new ArgumentException("A job needs either a Pipeline or a Body.", nameof(request));
        }

        if (_stopping)
        {
            throw ApiException.Conflict("DCX Ops is shutting down.");
        }

        DateTime now = DateTime.UtcNow;
        string id = $"{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        string directory = Path.Combine(paths.JobsDir, id);
        Directory.CreateDirectory(directory);

        var info = new JobInfo(id, request.Kind, request.Title, request.Project, request.CommandLine ?? request.Pipeline?.Display ?? "")
        {
            CreatedAt = now,
            Meta = new Dictionary<string, string>(request.Meta),
        };
        var job = new Job(directory, info, FileOutputLog.Create(Path.Combine(directory, OutputFile)));
        job.Update(current => current);
        job.Run = Task.Run(() => RunAsync(job, request));
        _jobs[id] = job; // last: whoever finds it may wait for Run
        return info;
    }

    public JobInfo? Get(string id) => _jobs.GetValueOrDefault(id)?.Info;

    public IReadOnlyList<JobInfo> List(JobQuery? query = null)
    {
        query ??= new JobQuery();
        return _jobs.Values.Select(job => job.Info)
            .Where(info => query.Project == null || info.Project == query.Project)
            .Where(info => query.Kind == null || info.Kind == query.Kind)
            .Where(info => query.Active == null || info.State.IsFinished() != query.Active)
            .OrderByDescending(info => info.CreatedAt)
            .Take(query.Limit)
            .ToList();
    }

    public async Task<JobInfo?> CancelAsync(string id)
    {
        if (!_jobs.TryGetValue(id, out Job? job))
        {
            return null;
        }

        await job.Stop.CancelAsync();
        await job.Run;
        return job.Info;
    }

    public async Task<JobInfo> WaitAsync(string id, CancellationToken cancellationToken = default)
    {
        Job job = _jobs.GetValueOrDefault(id) ?? throw new KeyNotFoundException($"No job {id}");
        await job.Run.WaitAsync(cancellationToken);
        return job.Info;
    }

    /// <summary>Takes a job that has ended out of the history, with its files.</summary>
    /// <returns>False: it is not there, has not ended, or its files are in use.</returns>
    internal bool Remove(string id)
    {
        if (!_jobs.TryGetValue(id, out Job? job) || !job.Info.State.IsFinished())
        {
            return false;
        }

        string removed = job.Directory + RemovedEnding;
        try
        {
            // First another name, which works for all of it or not at all: a job never loses only a part of its files.
            if (Directory.Exists(job.Directory))
            {
                Directory.Move(job.Directory, removed);
            }

            _jobs.TryRemove(id, out _);
            if (Directory.Exists(removed))
            {
                Directory.Delete(removed, recursive: true);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The files of job {Id} cannot be deleted: {Message}", id, e.Message);
            return !_jobs.ContainsKey(id);
        }
    }

    /// <summary>The raw stored output, for downloading.</summary>
    public string? GetOutputPath(string id) => _jobs.TryGetValue(id, out Job? job) ? Path.Combine(job.Directory, OutputFile) : null;

    public IStreamHandle? Open(string id) => _jobs.TryGetValue(id, out Job? job) ? new Handle(job) : null;

    /// <summary>Loads the history. Runs before the web server takes requests.</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(paths.JobsDir);
        foreach (string directory in Directory.EnumerateDirectories(paths.JobsDir).Where(directory => !directory.EndsWith(RemovedEnding, StringComparison.Ordinal)))
        {
            try
            {
                LoadStored(directory);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogWarning("Job {Directory} cannot be read and is left out of the history: {Message}", directory, e.Message);
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>Jobs do not outlive the app (that is what screen sessions are for): stop them, so none is left without an owner.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping = true;
        List<Job> running = _jobs.Values.Where(job => !job.Info.State.IsFinished()).ToList();
        await Task.WhenAll(running.Select(job => job.Stop.CancelAsync()));
        await Task.WhenAll(running.Select(job => job.Run)).WaitAsync(cancellationToken);
    }

    private void LoadStored(string directory)
    {
        string json = File.ReadAllText(Path.Combine(directory, InfoFile));
        JobInfo info = JsonSerializer.Deserialize<JobInfo>(json, AppJson.Options) ?? throw new JsonException("empty");
        string output = Path.Combine(directory, OutputFile);
        var job = new Job(directory, info, FileOutputLog.OpenStored(output));
        if (!info.State.IsFinished())
        {
            // The last output is the best guess for when the app died.
            DateTime endedAt = File.Exists(output) ? File.GetLastWriteTimeUtc(output) : info.CreatedAt;
            job.Update(current => current with { State = ERunState.Interrupted, EndedAt = endedAt });
        }

        _jobs[info.Id] = job;
    }

    private async Task RunAsync(Job job, JobRequest request)
    {
        CancellationToken stop = job.Stop.Token;
        SemaphoreSlim? queue = request.ConcurrencyKey == null
            ? null
            : _queues.GetOrAdd(request.ConcurrencyKey, _ => new SemaphoreSlim(1, 1));
        bool entered = false;
        try
        {
            if (queue != null)
            {
                await queue.WaitAsync(stop);
                entered = true;
            }

            stop.ThrowIfCancellationRequested();
            job.Update(info => info with { State = ERunState.Running, StartedAt = DateTime.UtcNow });

            var context = new JobContext(job, runner);
            int exitCode = request.Body == null
                ? await context.RunAsync(request.Pipeline!, stop)
                : await request.Body(context, stop);
            Finish(exitCode == 0 ? ERunState.Succeeded : ERunState.Failed, exitCode, null);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Finish(_stopping ? ERunState.Interrupted : ERunState.Cancelled, null, null);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Job {Id} ({Title}) failed", job.Info.Id, job.Info.Title);
            Finish(ERunState.Failed, null, e.Message);
        }
        finally
        {
            if (entered)
            {
                queue!.Release();
            }
        }

        void Finish(ERunState state, int? exitCode, string? error)
        {
            try
            {
                job.Update(info => info with { State = state, ExitCode = exitCode, Error = error, EndedAt = DateTime.UtcNow });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Memory has the result; without the file the job shows as interrupted after a restart.
                logger.LogError(e, "Job {Id} could not be saved", job.Info.Id);
            }

            // After the update: a viewer that reaches the end of the output asks for the final state.
            job.Output.Complete();
        }
    }

    private sealed class Job(string directory, JobInfo info, OutputLog output)
    {
        private readonly object _lock = new();
        private JobInfo _info = info;

        public string Directory { get; } = directory;
        public OutputLog Output { get; } = output;
        public CancellationTokenSource Stop { get; } = new();
        public Task Run { get; set; } = Task.CompletedTask;

        public JobInfo Info
        {
            get
            {
                lock (_lock)
                {
                    return _info;
                }
            }
        }

        public void Update(Func<JobInfo, JobInfo> change)
        {
            lock (_lock)
            {
                _info = change(_info);
                // Never a half-written file, also when the app dies right here.
                string file = Path.Combine(Directory, InfoFile);
                File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(_info, AppJson.Indented));
                File.Move(file + ".tmp", file, overwrite: true);
            }
        }
    }

    private sealed class JobContext(Job job, IProcessRunner runner) : IJobContext
    {
        public string JobId => job.Info.Id;
        public string Directory => job.Directory;

        public void Write(ReadOnlySpan<byte> data) => job.Output.Write(data);

        public Task<int> RunAsync(ProcessPipeline pipeline, CancellationToken cancellationToken)
        {
            this.WriteLine($"\u001b[90m$ {pipeline.Display}\u001b[0m");
            return runner.RunAsync(pipeline, this, cancellationToken);
        }

        public void SetMeta(string key, string value) =>
            job.Update(info => info with { Meta = new Dictionary<string, string>(info.Meta) { [key] = value } });
    }

    private sealed class Handle(Job job) : IStreamHandle
    {
        public OutputLog Output => job.Output;

        public StreamStatus Status
        {
            get
            {
                JobInfo info = job.Info;
                return new StreamStatus(info.Id, "job", info.Title, info.CommandLine, info.State, info.ExitCode, info.Error);
            }
        }

        public void Dispose()
        {
        }
    }
}
