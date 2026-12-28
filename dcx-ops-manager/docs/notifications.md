# Background tasks and notifications

What the app does by itself, how it notices changes, and how it tells you. Scheduler: `Core/Scheduling`, `Features/Background`. Status events:
`Features/Status`. Messages: `Features/Notifications`. Client: `api/background.ts`, `api/notifications.ts`, `features/background`, `features/notifications`,
`features/settings/ChannelsPanel.tsx`.

## Using it

- **General / Background tasks**: everything that runs by itself, its schedule, last result and next run; run now, on and off.
- **General / Settings, Notifications**: the channels. Telegram needs the token of a bot and a chat id, Discord the address of a webhook. "Send test message" uses
  the values of the form, saved or not, and shows the answer of the provider.
- **The bell** of a line on the Status pages (also on Environments, Services, Databases and Hosts / SSH): one click and you are told when it goes down. When it is on, a click shows channels, mute and
  the last messages. The same switch is in the forms. Many at once: the bell with numbers, of a panel, a project, or everything of a project. When something counts as down:
  [Messages about the status](#messages-about-the-status).
- **Notify me when it ends**: on the view of a job that runs (scripts, dumps, restores), and for runs inside `screen` before and while they run, [scripts.md](scripts.md#notify-me-when-it-ends).
- **General / Notifications**: what was sent and whether it arrived, "Send again", mute everything or one project. While everything is muted the header says so on every page.

## Schedules

One type everywhere, `ScheduleConfig` (`Core/Config/ScheduleConfig.cs`; TypeScript in `api/types.ts`):

```json
{ "kind": "interval", "hours": 6 }
{ "kind": "interval", "minutes": 5 }
{ "kind": "daily", "time": "03:30" }
{ "kind": "weekly", "days": ["monday", "thursday"], "time": "03:30" }
```

Times are local. An interval is at least a minute and counts from the start of the last run. On the days the clock changes a daily time still comes exactly once: one that is
left out is the first minute after the gap, one that comes twice is the first of the two.

```csharp
public static class ScheduleTimes          // Main.Core.Scheduling
{
    static string? FindProblem(ScheduleConfig schedule);                                  // null: usable
    static ScheduleConfig Clean(ScheduleConfig? schedule);                                // for saving: only the fields of its kind; throws 400
    static DateTime? Next(ScheduleConfig schedule, DateTime afterUtc, TimeZoneInfo zone); // UTC; null: unusable
    static string Describe(ScheduleConfig schedule);                                      // "Every Monday and Thursday at 03:30"
}
```

## Register a background task

A feature does not add and remove tasks. It has a source that makes them from the config each time it is asked (every 5 seconds, so be quick):

```csharp
public sealed class BackupTasks(IConfigStore configStore, BackupService backups) : IBackgroundTaskSource
{
    public IEnumerable<BackgroundTask> GetTasks() => configStore.Config.MysqlTargets.Where(target => target.Backup != null).Select(target =>
        new BackgroundTask($"backup/{target.Name}", $"Backup of {target.Name}", target.Backup!.Schedule, token => backups.RunAsync(target.Name, token))
        {
            Page = "/general/databases", Timeout = TimeSpan.FromHours(2),
            Enabled = target.Backup.Enabled, SetEnabled = on => backups.SetEnabled(target.Name, on),
        });
}
// in the module:
services.AddSingleton<IBackgroundTaskSource, BackupTasks>();
```

```csharp
public sealed record BackgroundTask(string Id, string Title, ScheduleConfig Schedule, Func<CancellationToken, Task<string?>> Run)
{
    string? Description; string? Project; string? Page;
    bool Enabled = true;            // only with SetEnabled: the switch is in the feature's config
    Action<bool>? SetEnabled;       // null: the scheduler remembers the switch
    TimeSpan Timeout = 10 minutes;
    bool RunAtStart;                // also when the app starts and when it is switched on
}

public interface IBackgroundScheduler
{
    bool IsOff { get; }
    IReadOnlyList<BackgroundTaskInfo> List();
    BackgroundTaskInfo? Get(string id);
    BackgroundTaskInfo RunNow(string id);                    // returns at once; also when it is off; 404, 409 while it runs
    BackgroundTaskInfo SetEnabled(string id, bool enabled);
}
// BackgroundTaskInfo: Id, Title, Description, Project, Page, Schedule, ScheduleText, Enabled, RunningSince, NextRun, LastRun
// TaskRun: StartedAt, EndedAt, Result (Succeeded, Failed, TimedOut, Interrupted), Message
```

- `Run` returns what the list shows as the result ("34 online, 1 offline"). An exception is a failed run, its message is shown and stored: no secrets in it.
- **Follow the token.** It is cancelled at the timeout and when the app stops. A task that ignores it counts as timed out and is not started again until it ends.
- A task never overlaps itself; different ones run at the same time and do not wait for each other. Work with output worth keeping should start a job and wait for it (`IJobService.WaitAsync`).
- **Missed runs** (app off, PC asleep) are made up for once. After waking up everything waits 20 seconds for the network. A run that the end of the app interrupted runs again at the next start.
- A new task, a changed schedule and one that is switched on count from that moment: nothing is "missed".
- Kept in `.data/background/tasks.json`: last run, the switch, since when the schedule counts.
- Time: inject `TimeProvider`. In tests `TestClock` (`SchedulerTests.cs`) with `scheduler.Tick()` and `WaitAsync()`; nothing sleeps.

**`DCX_OPS_BACKGROUND=off`** switches all of it off for one instance ("Run now" still works). Set it for a second instance with a copy of a real config, or it checks the real servers.

HTTP: `GET /api/background`, `POST /api/background/run {id}`, `PUT /api/background/enabled {id, enabled}`, `POST /api/background/preview` (a schedule; its words, problem and next three times).

## Status events

```csharp
public interface IStatusMonitor            // Main.Features.Status
{
    IReadOnlyList<StatusCondition> GetStates();
    StatusCondition? Find(string itemId);
    IDisposable OnChange(Action<StatusChange> handler);      // the state is another one than at the last check
    IDisposable OnCheck(Action<StatusCondition> handler);    // after every check that could tell, after OnChange
    IDisposable OnSettled(Action<IReadOnlyList<StatusCondition>> handler);   // when no check runs any more: what was found since the last time, each item once
}

public sealed record StatusCondition(StatusItem Item, EStatusState State, string Reason, EProblem? Problem, DateTime Since, DateTime CheckedAt, int Failures, int? CertificateDays);
    // also CertificateEnds; IsWarning: it works, only its certificate ends soon; IsStarting: a job of the app is starting it

public sealed record StatusChange(StatusItem Item, string? Project, string? Environment, EStatusState? Previous, EStatusState State, string Reason, EProblem? Problem,
    DateTime At, DateTime? PreviousSince, int PreviousFailures, int Failures, int? CertificateDays);   // also ItemId, Kind
```

- Subscribe in the `StartAsync` of a hosted service, before the first round. Item ids: `endpoint/<project>/<environment>/<name>`, `host/<name>`, `mysql/<name>`, `s3`, `service/<project>/<name>`, `docker`, `tool/<name>`.
- Every check counts: the rounds, and those a page asks for.
- **`Previous` is null** at the first check ever, and when the config now says to check something else under this name. On a new PC that is one event for everything; decide what to do with it.
- `Unknown` never comes: the check could not tell, so nothing changed and nothing is counted. `NotConfigured` does.
- `Failures` counts checks in a row that were degraded or offline, 1 at the first. To speak only after several, use `OnCheck` and `Failures == n`; on recovery `PreviousFailures` says whether anybody was told.
- `Project` is null for a host, database or S3 that several projects use, or none: `Item.Projects` has them. `Environment` is also set for databases and services.
- `CertificateDays`: endpoints over https, from the last answer; null while there is none. At fewer than 14 the state is degraded anyway.
- States are kept in `.data/status/states.json`, so what changed while the app was off is one event at the next start.
- A round is one `OnSettled`, so what fails together is seen together.
- `IBackgroundScheduler.WokeAt`: when this PC came back from sleep. Checks in the first 20 seconds after that say little.
- Handlers run on the thread of the check: be quick, `Notify` is. Exceptions are logged. When this PC itself is offline, every remote item goes offline at once.

## Messages about the status

`Features/Notifications/Status`: `StatusWatch` (the rules), `StatusMessages` (the texts), `StatusNotifySettings` (the switches), `Connectivity`. The three numbers are on General / Settings, Notifications
(`notifications.status` in the config: `failures`, `reminderHours`, `certificateDays`).

| Message | When |
|---|---|
| is down, has a problem | after **2** failed checks in a row; ones less than 45 seconds apart are one, because an open page and ↻ check more often than the rounds |
| is still down | every **6** hours while it is; 0: never |
| is back | once, at the first check that works, with how long it was down. Only when somebody was told that it was down |
| certificate ends | once when **14**, **7** and **1** days are left. Found late, once for the smallest that applies. A new certificate begins anew. One that has ended is "down" |

**What counts as failed**: offline, and degraded when something is really wrong: another status code than expected, a refused login, a database that is not there, a container that Docker restarts again and again.
**What does not**: not configured, not deployed, unknown; the app's ssh not set up or the host not trusted yet; a certificate that ends soon (it has its own message); a service that a job of the app is just starting.

- **The first check ever** is silent, and so is everything after it until the item has worked once: a new PC does not send one message for each item it cannot reach. Switching the bell on ends that: what is
  down then is told at the next failed check.
- **One message for what belongs together** in a round. The first layer that fails is the reason: "Host box is down, which affects …" takes the databases on it, and the endpoints of an environment
  with this host; "Docker on this PC" its containers. The host need not have a bell for that. What fails later for the same reason is not told again. When the host is back and something on it is not, that is
  told after 2 more failures. Otherwise what fails at the same time in one project is one message. Different channels, or a mute, make separate ones.
- **This PC without a network**: when something elsewhere does not answer, the app connects to api.telegram.org, discord.com, one.one.one.one and dns.google (port 443, nothing is sent). If none answers, failures
  elsewhere are not counted, the Status page says so, and no message is sent, also not afterwards. What is on this PC (localhost, services) goes on as ever.
- **Sleep, and more than 15 minutes without the app**: counting begins anew, so the first failure after that is the first one. "Since" is then the first failure that was seen after it. For what was told before, the message that it is back
  says when nobody looked.
- **Muted** (everything, the project, or the item with "Mute until…" on its bell): in the list as muted. When the mute ends and it is still down, it is told then. A host or database of several projects is silent when all of them are muted.
- **A refused ssh login** is only tried again after an hour ([status.md](status.md#what-is-checked)), so its message comes that late.
- Remembered in `.data/notifications/status.json`; the dedup key names the outage, so a restart repeats nothing. `DCX_OPS_BACKGROUND=off`: nothing is told.

HTTP: `GET /api/status/notify` (the switches, since when something is down, whether this PC has a network), `PUT` (`{ids, enabled}` for many, which keeps their channels, or `{ids, notify}`; `part: "certificate"`),
`PUT /api/notifications/status-rules`, `GET` and `PUT /api/jobs/{id}/notify` (`{enabled}`).

## Send a notification

```csharp
public interface INotifier                 // Main.Features.Notifications
{
    NotificationEntry Notify(NotificationEvent notification);                            // returns at once, never throws
    NotificationEntry? Notify(NotifyConfig? setting, NotificationEvent notification);    // null: "notify" is off there
    string Mask(string text);
}

public sealed record NotificationEvent(ENotificationSeverity Severity, string Title)     // Problem, Recovered, Info
{
    IReadOnlyList<string> Lines; string? Project; string? Environment; string? Item;
    IReadOnlyList<string> StatusItems;                                                   // ids like "host/box": the lists link to them, and their mutes count
    string? DedupKey; TimeSpan RepeatAfter = 1 hour;
    string? Page;                                                                        // "/projects/shop/status"
    IReadOnlyList<string>? Channels;                                                     // none: all that are on
}
```

- **Plain text only.** It is escaped for each provider (HTML for Telegram, markdown for Discord). The title is one line of at most 200 characters, a phone shows only that. The lines
  are cut after 6000 characters, and split into messages at line ends.
- `Page` becomes `http://localhost:<port>/…` at the end, which works on this PC only: say what happened in the text.
- **DedupKey** says what it is about, not what happened: `status/<item id>`, `backup/<target>`. Same key and severity within `RepeatAfter`: not sent, counted on the first one. Another severity is always sent. A
  message that failed or was muted does not count.
- **Mute** of everything, of the project, or of all `StatusItems`: nothing is sent, the entry is in the list as muted. Do not ask yourself. Mutes are in `.data/notifications/mutes.json` and are not exported.
- Title and lines are masked by themselves: every secret of the config with 6 characters or more, variables whose name says that they are secret, private keys, bot tokens, and what stands behind `password=`, `token:` and
  the like. A password that is also the name of a project, host, database or user is not looked for by itself. `Mask` is for texts that go elsewhere.
- Delivery: a queue of 100 and a worker per channel. Tried 6 times over about 8 minutes when the network, the provider or a rate limit is the reason (`retry_after` is respected); at once given up when the token or chat is wrong. What was waiting when the
  app stopped is sent at the next start, if that is within an hour.
- Kept in `.data/notifications/sent.json`: the newest 500, or about 1 MB. The general log gets ids only, never texts.

HTTP, below `/api/notifications`: `GET sent?limit=`, `POST sent/{id}/again`, `GET` and `PUT mutes` (`{project?, item?, muted, minutes?}`), `PUT channels` and `POST channels/test` (`{original, form}`), `DELETE channels?name=`.

## Settings in the config

```json
"notifications": { "channels": [ { "name": "Phone", "type": "telegram", "enabled": true, "botToken": "…", "chatId": "…" },
                                 { "name": "Team", "type": "discord", "webhookUrl": "…" } ],
                   "status": { "failures": 2, "reminderHours": 6, "certificateDays": [14, 7, 1] } },
"statusChecks": { "schedule": { "kind": "interval", "minutes": 5 } }
```

`botToken` and `webhookUrl` are secrets: masked in `GET /api/config`, and a form that sends null or the mask keeps them. A new channel name is followed in every `notify`; a chosen channel cannot be removed.

**Per item** the shape is always `NotifyConfig`: `"notify": { "enabled": true }` for all channels, or with `"channels": ["Phone"]`. Not there: off. It is where the item is:

| Item | Field | File | Saved by |
|---|---|---|---|
| endpoint | `environments[].endpoints[].notify`, and `certificateNotify` for the end of its certificate; without it, as `notify` | project | the project API ([project-model.md](project-model.md)) |
| service on this PC | `services[].notify` | project | the project API |
| host | `hosts[].notify` | main | `SshHostSettings` |
| MySQL target | `mysqlTargets[].notify` | main | `TargetSettings` |
| scheduled backup | `mysqlTargets[].backup.notify` | main | `BackupSettings`, acted on by `BackupService`: [mysql.md](mysql.md#scheduled-backups) |
| S3 | `s3.notify` | main | `S3Settings` |
| run in `screen` | `scripts[].notifyEnd`: not this shape, but `off`, `on` or `onFailure`, always to all channels | project | the project API |

The bell changes all of them (`StatusNotifySettings`). The forms of a host and of S3 take one too: null keeps the stored one, `{ "enabled": false }` switches it off. The form of a MySQL target keeps it. 
A log alert has its `notify` in `logAlerts[]` of the project, a list of its own because one may be about several logs: [logs-services.md](logs-services.md#alerts).

A list called `channels` that holds texts is renamed with the channel wherever it is, so use the name for nothing else.

## Client pieces

| | Props | |
|---|---|---|
| `components/ScheduleEditor` | `value, onChange, label, error, disabled` | Kind, number or time, days; below it the words and the next times, from the backend. `onChange` gives what goes into the config. While `preview.problem` shows, saving is refused with 400 |
| `components/NotifyToggle` | `value, onChange, label, description, disabled` | `value` is `NotifyConfig` or null; null comes back when it is off. No channel chosen: all. Without any channel it links to the settings |
| `features/notifications/SentLogTable` | `config, filter, empty` | The list of sent messages; `filter={(entry) => entry.project === id}` for a part of it |
| `features/notifications/MuteControl` | `project` or `item` | Mute and unmute, also until a time; without both everything |
| `features/status/NotifyBell` | `id, title, projects, simple, note` | The bell of a status item (`mysql/shop-db`), wherever it is shown. `simple`: only on and off. `note`: what it is not about, where that could be mixed up |
| `features/remote-sessions/NotifyEndField` | `value, onChange, label, description, disabled` | Off, on, or only when it fails; says when nothing would be sent |
| `features/status/NotifyMenu` | `entries, what` | The bell for many |
| `components/useScrollToHash` | `(name, ready)` | For a panel others link to: `/general/settings#notifications` |
| `components/format` | `formatSoon, formatUntil` | "Tue, 3 Jun, 03:30", "in 3 min" |

Tests that write to a real chat: `DCX_OPS_TEST_TELEGRAM="<token>|<chat id>" dotnet test` (three messages). Without it they are skipped.
