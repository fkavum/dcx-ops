using System.Collections.Concurrent;
using Main.Core.Common;

namespace Main.Features.Status;

/// <summary>
/// Runs checks in the background and keeps the last answer of each. Every check runs on its own, so one that waits for a
/// dead host holds up nothing else.
/// </summary>
public sealed class StatusBoard(Func<IReadOnlyList<StatusCheck>> getChecks, TimeSpan? limit = null, StatusMonitor? monitor = null) : IDisposable
{
    private const int LocalMaxAgeSeconds = 10;

    /// <summary>A round leaves out what somebody has just checked by hand.</summary>
    private const int JustCheckedSeconds = 20;

    /// <summary>The probes have shorter limits of their own; this one is for what they did not think of.</summary>
    private readonly TimeSpan _limit = limit ?? TimeSpan.FromSeconds(20);

    // With the item it is about: an answer is not shown any more when the config has changed what is checked.
    private readonly ConcurrentDictionary<string, (StatusItem Item, StatusResult Result)> _results = new();
    private readonly ConcurrentDictionary<string, Task> _running = new();
    private readonly CancellationTokenSource _stop = new();
    private int _open;

    public IReadOnlyList<StatusEntry> GetAll() =>
        getChecks().SelectMany(check => check.Items.Select(item => new StatusEntry(item, _running.ContainsKey(KeyOf(check)), FindResult(item)))).ToList();

    /// <summary>Returns at once; <see cref="GetAll"/> shows the answers as they come. What is being checked already is not started twice.</summary>
    public IReadOnlyList<StatusEntry> Check(CheckRequest request)
    {
        foreach (StatusCheck check in getChecks().Where(check => (check.IsLocal || !request.FromPage || check.Items.Any(item => FindResult(item) == null)) && check.Items.Any(IsWanted) && !IsFresh(check, request.MaxAgeSeconds)))
        {
            Start(check);
        }

        return GetAll();

        bool IsWanted(StatusItem item) =>
            (request.Ids == null || request.Ids.Contains(item.Id)) && (request.Project == null || item.Projects.Contains(request.Project));
    }

    /// <summary>Checks everything, as far as the automatic checks may, and waits for it.</summary>
    /// <returns>What came out, in a few words.</returns>
    public async Task<string> RunRoundAsync(CancellationToken cancellationToken)
    {
        Check(new CheckRequest(MaxAgeSeconds: JustCheckedSeconds));
        await WaitAsync().WaitAsync(cancellationToken);
        List<StatusEntry> entries = GetAll().Where(entry => entry.Result is { State: not EStatusState.NotConfigured }).ToList();
        List<string> parts = new[] { EStatusState.Online, EStatusState.Degraded, EStatusState.Offline, EStatusState.Unknown }
            .Select(state => (Name: state.ToString().ToLowerInvariant(), Count: entries.Count(entry => entry.Result!.State == state)))
            .Where(item => item.Count > 0).Select(item => $"{item.Count} {item.Name}").ToList();
        return parts.Count == 0 ? "Nothing to check" : string.Join(", ", parts);
    }

    /// <summary>Until nothing is being checked.</summary>
    public Task WaitAsync() => Task.WhenAll(_running.Values);

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }

    private bool IsFresh(StatusCheck check, int? maxAgeSeconds)
    {
        if (maxAgeSeconds is not { } seconds)
        {
            return false;
        }

        DateTime oldest = DateTime.UtcNow.AddSeconds(-(check.IsLocal ? Math.Min(seconds, LocalMaxAgeSeconds) : seconds));
        return check.Items.All(item => FindResult(item) is { } result && (result.CheckedAt > oldest || result.CheckedAt + result.AutomaticPause > DateTime.UtcNow));
    }

    private void Start(StatusCheck check)
    {
        string key = KeyOf(check);
        var done = new TaskCompletionSource();
        if (_running.TryAdd(key, done.Task))
        {
            Interlocked.Increment(ref _open);
            CancellationToken stop = _stop.Token;
            _ = Task.Run(async () =>
            {
                IReadOnlyList<StatusResult> results = await RunAsync(check, stop);
                for (int i = 0; i < check.Items.Count; i++)
                {
                    _results[check.Items[i].Id] = (check.Items[i], results[i]);
                    if (!stop.IsCancellationRequested)
                    {
                        monitor?.Observe(check.Items[i], results[i]);
                    }
                }

                if (Interlocked.Decrement(ref _open) == 0 && !stop.IsCancellationRequested)
                {
                    monitor?.Settle();
                }

                _running.TryRemove(key, out _);
                done.SetResult();
            });
        }
    }

    private async Task<IReadOnlyList<StatusResult>> RunAsync(StatusCheck check, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(_limit);
        string problem;
        try
        {
            IReadOnlyList<StatusResult> results = await check.Run(timeout.Token).WaitAsync(timeout.Token);
            if (results.Count == check.Items.Count)
            {
                return results;
            }

            problem = "The check did not answer for every item.";
        }
        catch (OperationCanceledException)
        {
            problem = $"The check did not finish within {_limit.TotalSeconds:0} seconds.";
        }
        catch (ApiException e)
        {
            problem = e.Message;
        }
        catch (Exception e)
        {
            problem = $"The check itself failed: {e.Message}";
        }

        return check.Items.Select(_ => new StatusResult(EStatusState.Unknown, problem)).ToList();
    }

    private StatusResult? FindResult(StatusItem item) =>
        _results.TryGetValue(item.Id, out (StatusItem Item, StatusResult Result) known) && known.Item.Target == item.Target ? known.Result : null;

    private static string KeyOf(StatusCheck check) => check.Items[0].Id;
}
