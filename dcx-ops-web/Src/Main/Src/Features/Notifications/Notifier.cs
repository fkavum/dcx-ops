using System.Collections.Concurrent;
using System.Threading.Channels;
using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.Notifications;

/// <summary>
/// The one way out for messages of every feature. Each channel has a short queue and a worker of its own, so the messages of one arrive in
/// order, and one that is down holds up no other.
/// </summary>
public sealed class Notifier : INotifier, IHostedService
{
    /// <summary>Waiting for one channel. More would be a flood that nobody reads.</summary>
    internal const int MaxWaiting = 100;

    /// <summary>What was still waiting when the app stopped is sent at the next start, when that is not longer ago.</summary>
    private static readonly TimeSpan StillOfUse = TimeSpan.FromHours(1);

    /// <summary>A provider that wants more patience than this gets no more tries.</summary>
    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(15);

    /// <summary>Telegram takes about one message a second for one chat.</summary>
    private static readonly TimeSpan Between = TimeSpan.FromSeconds(1.1);

    /// <summary>Waits between the tries.</summary>
    internal static readonly TimeSpan[] Waits =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5)];

    private readonly IConfigStore _configStore;
    private readonly ChannelSender _sender;
    private readonly NotificationLog _log;
    private readonly NotificationMutes _mutes;
    private readonly TimeProvider _time;
    private readonly ILogger<Notifier> _logger;
    private readonly string _appUrl;
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, Lazy<Channel<string>>> _queues = new();
    private int _sending;

    public Notifier(
        IConfigStore configStore, ChannelSender sender, NotificationLog log, NotificationMutes mutes, TimeProvider time, IConfiguration configuration, ILogger<Notifier> logger,
        Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        (_configStore, _sender, _log, _mutes, _time, _logger) = (configStore, sender, log, mutes, time, logger);
        _appUrl = $"http://localhost:{configuration.GetValue("DCX_OPS_PORT", AppPaths.DefaultPort)}";
        _wait = wait ?? Task.Delay;
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    // ---- for the features

    public string Mask(string text) => SecretText.Mask(_configStore.Config, text);

    public NotificationEntry Notify(NotificationEvent notification)
    {
        try
        {
            return Accept(notification);
        }
        catch (Exception e)
        {
            // Whoever reports a problem must not get another one.
            _logger.LogError(e, "A notification could not be taken");
            return new NotificationEntry("", Now, notification.Severity, "") { Note = "It could not be sent; see the log of DCX Ops." };
        }
    }

    private NotificationEntry Accept(NotificationEvent notification)
    {
        AppConfig config = _configStore.Config;
        // Joined, because a key may go over several lines.
        string text = SecretText.Mask(config, string.Join('\n', notification.Lines));
        var fresh = new NotificationEntry(NewId(), Now, notification.Severity, MessageText.CleanTitle(SecretText.Mask(config, notification.Title)))
        {
            Lines = text.Length == 0 ? [] : MessageText.CleanLines([text]),
            Project = notification.Project,
            Environment = notification.Environment,
            Item = notification.Item,
            DedupKey = notification.DedupKey,
            Page = notification.Page,
            StatusItems = notification.StatusItems ?? [],
            Muted = _mutes.Find(notification.Project, notification.StatusItems),
        };
        if (fresh.Muted == null)
        {
            (IReadOnlyList<NotificationChannelConfig> channels, string? note) = Choose(config, notification.Channels);
            fresh = fresh with { Note = note, Deliveries = channels.Select(channel => new NotificationDelivery(channel.Name, channel.Type, EDeliveryState.Queued)).ToList() };
        }

        NotificationEntry entry = _log.Put(entries => FindSame(entries, notification, goesOut: fresh.Deliveries.Count > 0) is { } same ? same with { Repeats = same.Repeats + 1 } : fresh);
        if (entry.Id == fresh.Id)
        {
            Enqueue(entry.Id, entry.Deliveries.Select(delivery => delivery.Channel));
        }

        return entry;
    }

    /// <summary>The last one with this key, when it says the same. For one that goes out only those count that reached somebody, or still may.</summary>
    private NotificationEntry? FindSame(IReadOnlyList<NotificationEntry> entries, NotificationEvent notification, bool goesOut) =>
        notification.DedupKey != null
        && entries.FirstOrDefault(entry => entry.DedupKey == notification.DedupKey && (entry.IsOnItsWay || !goesOut)) is { } last
        && last.Severity == notification.Severity && Now - last.Time < notification.RepeatAfter ? last : null;

    private static (IReadOnlyList<NotificationChannelConfig>, string? Note) Choose(AppConfig config, IReadOnlyList<string>? names)
    {
        List<NotificationChannelConfig> all = config.Notifications?.Channels ?? [];
        List<NotificationChannelConfig> chosen = all.Where(channel => channel.Enabled && (names is not { Count: > 0 } || names.Contains(channel.Name))).ToList();
        return (chosen, chosen.Count > 0 ? null
            : all.Count == 0 ? "No notification channel is set up."
            : names is not { Count: > 0 } ? "Every notification channel is switched off."
            : $"Not there, or switched off: {string.Join(", ", names)}.");
    }

    // ---- for the page

    /// <summary>To the channels where it failed; to all when it was muted or there was none.</summary>
    public NotificationEntry Resend(string id)
    {
        NotificationEntry entry = _log.Find(id) ?? throw ApiException.NotFound("This message is not in the list any more.");
        List<string> failed = entry.Deliveries.Where(delivery => delivery.State == EDeliveryState.Failed).Select(delivery => delivery.Channel).ToList();
        if (entry.Deliveries.Count > 0 && failed.Count == 0)
        {
            throw ApiException.Conflict("It was sent, or is on its way.");
        }

        (IReadOnlyList<NotificationChannelConfig> channels, string? note) = Choose(_configStore.Config, failed);
        if (note != null)
        {
            throw ApiException.Conflict(note);
        }

        List<string> again = channels.Select(channel => channel.Name).ToList();
        _log.Change(id, current => current with
        {
            Note = null,
            Muted = null,
            Deliveries = [..current.Deliveries.Where(delivery => !again.Contains(delivery.Channel)), ..channels.Select(channel => new NotificationDelivery(channel.Name, channel.Type, EDeliveryState.Queued))],
        });
        Enqueue(id, again);
        return _log.Find(id) ?? entry;
    }

    /// <summary>One try, now, whatever is muted or switched off. For a form, with values that need not be saved.</summary>
    public async Task<ChannelTestResult> TestAsync(NotificationChannelConfig channel, CancellationToken cancellationToken)
    {
        if (ChannelSender.FindProblem(channel) is { } problem)
        {
            throw ApiException.BadRequest(problem);
        }

        string name = channel.Name.Length == 0 ? "new channel" : channel.Name;
        var entry = new NotificationEntry(NewId(), Now, ENotificationSeverity.Info, "Test message from DCX Ops") { Lines = [$"For the channel \"{name}\"."] };
        MessagePart part = ChannelSender.Format(channel, entry, _configStore.Config, _appUrl)[0];
        SendResult result = await _sender.SendAsync(channel, part, entry.Severity, cancellationToken);
        _log.Put(_ => entry with
        {
            Deliveries = [new NotificationDelivery(name, channel.Type, result.Error == null ? EDeliveryState.Sent : EDeliveryState.Failed) { Attempts = 1, Error = result.Error, SentAt = result.Error == null ? Now : null }],
        });
        return new ChannelTestResult(result.Error == null, result.Error ?? $"Sent. {channel.Type} accepted the message.");
    }

    // ---- delivery

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Oldest first.
        foreach (NotificationEntry entry in _log.List().Reverse().Where(entry => entry.Deliveries.Any(delivery => delivery.State == EDeliveryState.Queued)))
        {
            List<string> waiting = entry.Deliveries.Where(delivery => delivery.State == EDeliveryState.Queued).Select(delivery => delivery.Channel).ToList();
            if (Now - entry.Time < StillOfUse)
            {
                Enqueue(entry.Id, waiting);
            }
            else
            {
                waiting.ForEach(channel => SetDelivery(entry.Id, channel, delivery => delivery with { State = EDeliveryState.Failed, Error = "DCX Ops was stopped before it was sent." }));
            }
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stop.CancelAsync();
        for (int i = 0; i < 20 && Volatile.Read(ref _sending) > 0; i++)
        {
            await Task.Delay(50, CancellationToken.None); // so that what was just sent is written down as sent
        }

        _log.Close();
    }

    private void Enqueue(string id, IEnumerable<string> channels)
    {
        foreach (string channel in channels.ToList())
        {
            Lazy<Channel<string>> queue = _queues.GetOrAdd(channel, name => new Lazy<Channel<string>>(() =>
            {
                Channel<string> made = Channel.CreateBounded<string>(MaxWaiting);
                _ = Task.Run(() => WorkAsync(name, made.Reader));
                return made;
            }));
            if (!queue.Value.Writer.TryWrite(id))
            {
                SetDelivery(id, channel, delivery => delivery with { State = EDeliveryState.Failed, Error = $"Not sent: {MaxWaiting} messages are waiting for this channel already." });
            }
        }
    }

    private async Task WorkAsync(string channel, ChannelReader<string> queue)
    {
        try
        {
            await foreach (string id in queue.ReadAllAsync(_stop.Token))
            {
                try
                {
                    await DeliverAsync(id, channel);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _logger.LogError(e, "A notification could not be delivered to {Channel}", channel);
                    SetDelivery(id, channel, delivery => delivery with { State = EDeliveryState.Failed, Error = e.Message });
                }

                await _wait(Between, _stop.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task DeliverAsync(string id, string name)
    {
        int sent = 0; // parts that need not be sent again
        for (int attempt = 1; ; attempt++)
        {
            // Read again each time: the channel may have been corrected or removed meanwhile.
            AppConfig config = _configStore.Config;
            if (_log.Find(id) is not { } entry)
            {
                return;
            }

            if (config.Notifications?.FindChannel(name) is not { Enabled: true } channel)
            {
                SetDelivery(id, name, delivery => delivery with { State = EDeliveryState.Failed, Error = "The channel was removed or switched off." });
                return;
            }

            IReadOnlyList<MessagePart> parts = ChannelSender.Format(channel, entry, config, _appUrl);
            SendResult result = SendResult.Ok;
            while (sent < parts.Count && result.Error == null)
            {
                if (sent > 0)
                {
                    await _wait(Between, _stop.Token);
                }

                Interlocked.Increment(ref _sending);
                try
                {
                    // Not cancelled when the app stops: it would not be known whether the message arrived.
                    result = await _sender.SendAsync(channel, parts[sent], entry.Severity, CancellationToken.None);
                    sent += result.Error == null ? 1 : 0;
                    if (sent == parts.Count)
                    {
                        SetDelivery(id, name, delivery => delivery with { State = EDeliveryState.Sent, Attempts = attempt, Error = null, SentAt = Now });
                        return;
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _sending);
                }
            }

            TimeSpan wait = attempt <= Waits.Length ? Waits[attempt - 1] : TimeSpan.Zero;
            wait = result.RetryAfter > wait ? result.RetryAfter.Value : wait;
            if (!result.MayRetry || attempt > Waits.Length || wait > MaxWait)
            {
                _logger.LogWarning("Notification {Id} was not delivered to {Channel} after {Attempts} tries", id, name, attempt);
                SetDelivery(id, name, delivery => delivery with { State = EDeliveryState.Failed, Attempts = attempt, Error = Mask(result.Error!) });
                return;
            }

            SetDelivery(id, name, delivery => delivery with { Attempts = attempt, Error = Mask(result.Error!) });
            await _wait(wait, _stop.Token);
        }
    }

    private void SetDelivery(string id, string channel, Func<NotificationDelivery, NotificationDelivery> change) => _log.Change(id, entry => entry with
    {
        Deliveries = entry.Deliveries.Select(delivery => delivery.Channel == channel ? change(delivery) : delivery).ToList(),
    });

    private string NewId() => $"{Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
}
