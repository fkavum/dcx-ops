using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Ssh;
using Main.Features.Ssh.Contracts;
using Main.Features.Status;

namespace Main.Features.Logs;

/// <summary>
/// When to log in to a host again. Nobody is there to notice that it does not work, so it must neither hammer a host that is off, nor look like
/// somebody who guesses passwords: servers block an address for that.
/// </summary>
public sealed class LinkRetry
{
    /// <summary>After a failure that only the user can end, e.g. a key that is refused; as the status checks do it.</summary>
    public static readonly TimeSpan AfterRefusal = TimeSpan.FromHours(1);

    private static readonly TimeSpan[] Waits =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5)];

    /// <summary>What the status checks found is believed for so long; then it is tried here, too: they may be paused.</summary>
    private static readonly TimeSpan Believed = TimeSpan.FromMinutes(10);

    private int _failures;
    private bool _asked;

    public DateTime Due { get; private set; } = DateTime.MinValue;

    public static bool NeedsUser(EProblem? problem) => problem is EProblem.KeyRefused or EProblem.HostNotTrusted or EProblem.HostKeyChanged or EProblem.SshNotSetUp;

    public void Failed(DateTime now, EProblem? problem)
    {
        _asked = false;
        Due = now + (NeedsUser(problem) ? AfterRefusal : Waits[Math.Min(_failures++, Waits.Length - 1)]);
    }

    public void Worked() => _failures = 0;

    /// <summary>The user asks, or a check has just found the host online.</summary>
    public void TryNow() => _asked = true;

    /// <summary>Whether it may be tried now.</summary>
    /// <param name="status">What the last check of the host found, if there was one.</param>
    /// <returns>Null: yes. Otherwise why not, from the check, or an empty text while it is not yet time.</returns>
    public string? FindReasonToWait(DateTime now, StatusCondition? status)
    {
        if (_asked)
        {
            return null;
        }

        if (now < Due)
        {
            return "";
        }

        if (status == null)
        {
            return null;
        }

        TimeSpan age = now - status.CheckedAt;
        bool blocks = status.State == EStatusState.Offline ? age < Believed : status.State == EStatusState.Degraded && NeedsUser(status.Problem) && age < AfterRefusal;
        return blocks ? status.Reason : null;
    }
}

/// <summary>
/// One ssh connection to a host that all its logs go through, so that ten logs are one login and not ten. It is there while somebody holds it. ssh does the sharing
/// (ControlMaster), which it cannot on Windows: there this is only the scout that tries first, and each log has a connection of its own.
/// </summary>
public sealed class HostLink
{
    /// <summary>A connection that lasted so long was a good one; the next failure is the first again.</summary>
    private static readonly TimeSpan Good = TimeSpan.FromMinutes(1);

    private const string Ready = "ready";

    private readonly string _host;
    private readonly HostLinks _links;
    private readonly LinkRetry _retry = new();
    private readonly object _lock = new();
    private readonly string? _socket;
    private TaskCompletionSource _up = New();
    private TaskCompletionSource _wake = New();
    private CancellationTokenSource? _stop;
    private Task _run = Task.CompletedTask;
    private int _holders;
    private bool _isConfigWrong;

    internal HostLink(string host, HostLinks links)
    {
        (_host, _links) = (host, links);
        _socket = links.SocketOf(host);
    }

    public bool IsUp { get; private set; }

    /// <summary>Why it is not up; null when it is, or is being made.</summary>
    public string? Reason { get; private set; }

    /// <summary>It does not help to wait: the user has to do something.</summary>
    public bool NeedsUser { get; private set; }

    public DateTime? NextTry { get; private set; }
    public DateTime? UpSince { get; private set; }

    /// <summary>Logins that were tried since the app was started.</summary>
    public int Attempts { get; private set; }

    /// <summary>Keeps the connection open, and makes it when it is not. Dispose to let go.</summary>
    public IDisposable Hold()
    {
        lock (_lock)
        {
            if (_holders++ == 0)
            {
                CancellationToken stop = (_stop = new CancellationTokenSource()).Token;
                Task before = _run;
                _run = Task.Run(async () =>
                {
                    await before; // ssh removes its socket when it ends, which must not be the new one
                    await RunAsync(stop);
                });
            }
        }

        return new Holder(this);
    }

    /// <summary>For somebody who can do without: only when it is up.</summary>
    public IDisposable? TryHold()
    {
        lock (_lock)
        {
            if (!IsUp || _socket == null || _holders == 0)
            {
                return null;
            }

            _holders++;
            return new Holder(this);
        }
    }

    public Task WaitAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return _up.Task.WaitAsync(cancellationToken);
        }
    }

    /// <summary>An ssh command that goes through this connection.</summary>
    public ProcessSpec Through(ProcessSpec command) =>
        _socket == null || command.Program != "ssh" ? command : command with { Args = ["-o", "ControlMaster=no", "-o", $"ControlPath={_socket}", ..command.Args] };

    public void TryNow()
    {
        lock (_lock)
        {
            if (!IsUp)
            {
                _retry.TryNow();
                _wake.TrySetResult();
            }
        }
    }

    /// <summary>What was wrong in the config may be right now. A login that was refused is not repeated because of it.</summary>
    internal void OnConfigChange()
    {
        if (_isConfigWrong)
        {
            TryNow();
        }
    }

    /// <summary>Whoever still holds it: the app ends, and must not leave its ssh behind.</summary>
    internal Task EndAsync()
    {
        lock (_lock)
        {
            _stop?.Cancel();
            return _run;
        }
    }

    private void LetGo()
    {
        lock (_lock)
        {
            if (--_holders == 0)
            {
                _stop!.Cancel();
            }
        }
    }

    private async Task RunAsync(CancellationToken stop)
    {
        try
        {
            while (true)
            {
                string? wait = _retry.FindReasonToWait(_links.Now, _links.StatusOf(_host));
                if (wait != null)
                {
                    Reason = wait.Length > 0 ? wait : Reason;
                    NextTry = wait.Length > 0 ? null : _retry.Due;
                    await SleepAsync(stop);
                    continue;
                }

                await ConnectAsync(stop);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            SetDown();
            (Reason, NextTry, NeedsUser) = (null, null, false);
        }
    }

    /// <summary>Until somebody wakes it, but not longer than a few seconds: the clock may have been set, or the PC asleep.</summary>
    private async Task SleepAsync(CancellationToken stop)
    {
        Task wake;
        lock (_lock)
        {
            if (_wake.Task.IsCompleted)
            {
                _wake = New();
            }

            wake = _wake.Task;
        }

        await Task.WhenAny(wake, Task.Delay(TimeSpan.FromSeconds(2), stop));
        stop.ThrowIfCancellationRequested();
    }

    private async Task ConnectAsync(CancellationToken stop)
    {
        (Reason, NextTry, NeedsUser, _isConfigWrong) = (null, null, false, false);
        DateTime started = _links.Now;
        SshFailure? failure = null;
        string? problem = null;
        try
        {
            ProcessSpec command = _links.BuildCommand(_host, $"echo {Ready}; while sleep 30; do echo; done");
            List<string> options = ["-o", "ConnectTimeout=10", "-o", "ServerAliveInterval=15", "-o", "ServerAliveCountMax=3"];
            if (_socket != null)
            {
                File.Delete(_socket); // of an app that was killed
                options.AddRange(["-o", "ControlMaster=yes", "-o", $"ControlPath={_socket}", "-o", "ControlPersist=no"]);
            }

            Attempts++;
            var errors = new LastLines();
            await _links.Runner.RunAsync(command with { Args = [..options, ..command.Args] }, new LineReader(line =>
            {
                if (line == Ready)
                {
                    SetUp();
                }
            }), errors, stop);
            failure = SshFailure.Explain(errors.Text, false, _links.HostOf(_host));
        }
        catch (ApiException e)
        {
            // The config or the app's keys, not the host.
            (problem, NeedsUser, _isConfigWrong) = (e.Message, true, true);
        }

        bool wasUp = IsUp;
        SetDown();
        if (wasUp && _links.Now - started > Good)
        {
            _retry.Worked();
        }

        EProblem? kind = wasUp ? null : failure?.Problem;
        _retry.Failed(_links.Now, kind);
        if (problem == null)
        {
            NeedsUser = LinkRetry.NeedsUser(kind);
        }

        Reason = problem ?? (wasUp ? "The connection was lost." : failure!.Message);
        NextTry = _retry.Due;
        _links.Logger.LogInformation("The connection to {Host} for its logs: {State}, next try at {Next:HH:mm:ss}", _host, wasUp ? "lost" : "not made", _retry.Due.ToLocalTime());
    }

    private void SetUp()
    {
        lock (_lock)
        {
            IsUp = true;
            UpSince = _links.Now;
            _up.TrySetResult();
        }
    }

    private void SetDown()
    {
        lock (_lock)
        {
            IsUp = false;
            UpSince = null;
            if (_up.Task.IsCompleted)
            {
                _up = New();
            }
        }
    }

    private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Holder(HostLink link) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                link.LetGo();
            }
        }
    }
}

/// <summary>The end of what a program said, for the reason why it ended.</summary>
public sealed class LastLines : IOutputWriter
{
    private const int Max = 20;

    private readonly Queue<string> _lines = new();
    private readonly LineReader _reader;

    public LastLines() => _reader = new LineReader(line =>
    {
        lock (_lines)
        {
            _lines.Enqueue(line);
            if (_lines.Count > Max)
            {
                _lines.Dequeue();
            }
        }
    }, 1000);

    public string Text
    {
        get
        {
            lock (_lines)
            {
                return string.Join('\n', _lines);
            }
        }
    }

    public void Write(ReadOnlySpan<byte> data) => _reader.Write(data);
}

/// <summary>The connections to the hosts whose logs are watched.</summary>
public sealed class HostLinks(IConfigStore configStore, ISshCommandBuilder ssh, IProcessRunner runner, IStatusMonitor status, TimeProvider time, ILogger<HostLinks> logger) : IDisposable
{
    /// <summary>A path of a socket may have about 104 characters, and ssh adds 17 while it makes it.</summary>
    private const int MaxSocketPath = 86;

    private readonly ConcurrentDictionary<string, HostLink> _links = new();
    private readonly Lazy<string?> _folder = new(MakeFolder);

    public HostLink For(string host) => _links.GetOrAdd(host, name => new HostLink(name, this));
    public HostLink? Find(string host) => _links.GetValueOrDefault(host);

    public Task EndAsync() => Task.WhenAll(_links.Values.Select(link => link.EndAsync()));

    public void OnConfigChange()
    {
        foreach (HostLink link in _links.Values)
        {
            link.OnConfigChange();
        }
    }

    internal DateTime Now => time.GetUtcNow().UtcDateTime;
    internal IProcessRunner Runner => runner;
    internal ILogger Logger => logger;
    internal StatusCondition? StatusOf(string host) => status.Find($"host/{host}");
    internal ProcessSpec BuildCommand(string host, string command) => ssh.BuildCommand(host, command);
    internal HostConfig HostOf(string host) => configStore.Config.FindHost(host) ?? new HostConfig { Name = host, Address = host };

    internal string? SocketOf(string host)
    {
        string? path = _folder.Value == null ? null : Path.Combine(_folder.Value, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(host)))[..8].ToLowerInvariant());
        return path?.Length <= MaxSocketPath ? path : null;
    }

    /// <summary>For the user only: whoever can open the socket is logged in.</summary>
    private static string? MakeFolder()
    {
        try
        {
            return OperatingSystem.IsWindows() ? null : Directory.CreateTempSubdirectory("dcxops-").FullName;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        try
        {
            if (_folder.IsValueCreated && _folder.Value != null)
            {
                Directory.Delete(_folder.Value, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
