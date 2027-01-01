# Contracts for feature modules

What a feature builds on. The code is the authority; when you change a signature, change it here too. Paths: backend from
`dcx-ops-web/Src/Main/Src/`, client from `dcx-ops-client/src/`.

## 1. Add a backend feature

A folder `Features/<Name>/`: controller, service, request/response records, and one module class. It is found by
reflection; there is no list to edit. Controllers are found by ASP.NET.

```csharp
using Main.Bootstrapper;

namespace Main.Features.Scripts;

public sealed class ScriptsModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<ScriptService>();
    }

    // optional, for endpoints that are not controllers:
    // public void MapEndpoints(IEndpointRouteBuilder endpoints) { }
}

public sealed record RunScriptRequest(string Project, string Script, Dictionary<string, string> Args);

[ApiController]
[Route("api/scripts")]
public sealed class ScriptsController(ScriptService scripts) : ControllerBase
{
    [HttpPost("run")]
    public JobInfo Run(RunScriptRequest request) => scripts.Run(request);
}
```

- Services are singletons: core services are too, and there is no per-request state.
- Do not name a namespace `Main.Features.System`: it hides `System`.
- Errors: `throw ApiException.BadRequest("…")`, `.NotFound`, `.Conflict`, or `new ApiException(status, "…")`
  (`Main.Core.Common`). The client gets that status and `{"error": "…"}`, plus `problem` when `ApiException.Problem` is set (see [status.md](status.md)), and `fields` and
  `usedBy` for a refused change (see [project-model.md](project-model.md#errors)). Any other exception is a 500 with its message.
- JSON is camelCase, enums are camelCase strings. To write files in the same format use `AppJson.Options` / `.Indented`.
- Small state in the data folder: `DataFile.Read<T>(path)` and `.Write(path, value)`: whole file at once, private, one that is damaged is put aside.
- Time: inject `TimeProvider`, so that tests can set it.
- Paths: inject `AppPaths`. `DataDir` is `.data` (use a sub folder of your own); `AppPaths.Expand(path, basePath)`
  resolves `~` and relative paths. For a path **from the config** use `ConfigPaths`, see section 2.
- NuGet packages go to `Main.csproj`, the one shared file you may have to touch.
- A GET must never change anything.

## 2. Config

Two kinds of files: the main one for this PC, and a definition per project. Files, types, the API that changes them and its errors: [project-model.md](project-model.md).

```csharp
namespace Main.Core.Config;

public interface IConfigStore
{
    ConfigSnapshot Current { get; }        // Status, Config (never null), Error, Warnings, ProjectFiles, Issues (by project id)
    AppConfig Config => Current.Config;
    AppConfig Update(Func<string, string> edit, Action<AppConfig>? check = null);   // the main file: text in, text out
    ConfigSnapshot Edit(Action<ConfigDocuments> edit, Action<ConfigSnapshot>? check = null, bool dryRun = false);   // main file and projects
    ConversionReport? LastConversion { get; }
}

public sealed class ConfigDocuments        // the texts, inside Edit
{
    string Main { get; set; }
    IReadOnlyList<Entry> Entries { get; }                          // Entry(Id, File)
    string GetProject(string id);  void SetProject(string id, string text);
    void ChangeProjects(Func<string, string, string> change);      // (id, text) => text, for every definition on this PC
    bool Exists(path);  string Read(path);  void Write(path, text);  void Remove(path);   // Remove: to the backups
}
```

Inject `IConfigStore` and read `Config` on every request; a file is read again when it changed. It holds the **real**
secrets: never return a config object from a controller. `GET /api/config` is the masked version for the client.

`Update` and `Edit` begin with what is on disk, one change at a time. The result is validated, all changed files are written or none, the old ones are kept in `backups/`, and it is in use at once.
Change a text with `ConfigText` (`GetSection`, `SetSection`, `RemoveSection`, `Merge`, `ReplaceValues`, `FindValues`; `ReplaceItems`, `FindItems` for lists of texts), which leaves the rest of the file as the user wrote it; never
serialize a whole config object. A secret that comes back from a form goes through `SecretMask.Restore(sent, stored)`: null or the
mask means "not changed". Examples: `S3Settings`, `SshHostSettings`, `TargetSettings`. Inside a project use `ProjectEditor` (`Features/Projects`), which does all of that and
follows new names; `DraftScript` and `DraftProject` give it with unsaved fields.

`AppConfig`: `ProjectsRoot`, `Hosts`, `Projects`, `General` (cross-project scripts), `MysqlTargets`, `DatabaseViewer`, `S3` and `Notifications` (null when absent), `StatusChecks`, `Ssh`, `Tools`, plus

```csharp
HostConfig? FindHost(string? name);
ProjectConfig? FindProject(string? id);
MysqlTargetConfig? FindMysqlTarget(string? name);
bool IsLocalHost(string? name);                                 // null, empty, a host of kind Local, or "local"
string? HostOf(ProjectConfig? project, ScriptConfig script);    // null = this PC; throws 400 when its environment has no host
string? HostOf(EnvironmentConfig environment);                  // the same
// ProjectConfig: FindEnvironment (any case), FindService, FindMode, FindScript. ServiceConfig: In(environment), Local (never null)
```

Things that are easy to get wrong:

- **Paths**: `ConfigPaths.For(config, project, host)` (project null = General, host null = this PC), then `.Resolve(path)`, `.Root`, and
  `.ExpandToken(text)` for `{projectsRoot}` in arguments. Never combine `RootPath` yourself: it is relative.
- **Where something runs** is `HostOf`, not `script.Host`. An environment's name means nothing; its `Kind` does.
- S3 is shared: a feature uses `S3Storage` only with names in a folder of its own (dumps: `mysql/`, `MysqlNames.CheckInFolder`).
- What removes dumps by itself goes through `BackupOwner.Owns` and `Retention.FindOld` (`Features/Mysql/Backups`): a folder also holds the dumps of others.
- The environment of a MySQL target is `MysqlInspector.EnvironmentOf`, not its field alone: the name of an environment of the projects that list it.
- To read from a database inside a request use `MysqlSessions.ReadAsync` (`Features/Mysql/Viewer`): a read-only session with limits. Statements of
  the user go through `SqlGuard.Check` first. See [mysql.md](mysql.md).
- `HostConfig.Alias` is `SshAlias`, or `Name` when that is empty. Use it for ssh.
- `HostConfig.Label` is a word of the user's for what the machine is. The app concludes nothing from it; it is shown and passed to scripts. In the client a machine to choose is written with `nameWithLabel` (`features/ssh/names.ts`).
- `host` of an argument of the type `hostLabel` is the name of an argument, everywhere else `host` is that of a host. What looks for hosts in the text of the config leaves it out (`exceptType` of `ConfigText.ReplaceValues` and `FindValues`).
- `ScriptArgConfig`: `ScriptArguments.Build` (`Features/Scripts`) turns values into arguments, in list order: use it, never `Format` by itself. A format with a space is several
  arguments (`ArgumentFormat.Words`), and `Multiple` has a value per line (`SplitValues`). An empty value passes nothing; `Default` of a flag is `"true"`/`"false"`. Secrets are not in it: `ScriptArguments.Secrets`
  gives them as variables, for `ScriptCommand.Secrets` (never into `Env`, which is written to a file for `screen`). Give `Build` the `Hosts` of the config: without them every value of the type `host` is refused, and there are no labels; and the `Lists` of the project: an argument with a `List` has no `Choices` of its own, so read them with `ChoicesOf(lists)`, and its name with `LabelOf(lists)`. In the client `withLists` (`features/scripts/api.ts`) fills them in for a form.
- `ScriptConfig.WindowsPath` replaces `Path` on Windows, for local scripts. `WorkingDirectory` defaults to the script's folder.
- The date in a log path is `LogPath` (`Fill`, `FindProblem`).
- `RepoConfig.Folder` is relative to `ProjectsRoot`, not to `RootPath`; compare and check folders with `RepoFolder`. `AppConfig.AllRepos()` has them all.
- Nothing in the core expands or checks those; the feature does.

A new field: add it to `AppConfig.cs` or `ProjectConfig.cs`, the example file, `api/types.ts`, and for a project to `ProjectValidator` and [project-model.md](project-model.md#types). The API takes it by
itself; the entry type of a new list with names needs its key in `FormMerger.Keys`. It is exported by itself; when it can hold
an absolute path of this PC, add it to `ConfigPortability` (`Features/Transfer`), see [transfer.md](transfer.md). A secret one gets
`[Secret]` (works on `string` and `Dictionary<string, string>`) and is then masked automatically.

## 3. Run programs

`Core/Processes`. No shell is involved, so arguments need no quoting.

```csharp
public sealed record ProcessSpec(string Program, IReadOnlyList<string> Args)   // also: new ProcessSpec("docker", "ps", "-a")
{
    string? WorkingDirectory { get; init; }                                    // must exist
    IReadOnlyDictionary<string, string?> Env { get; init; }                    // null value = remove; never displayed
    string? StdinText { get; init; }                                           // never displayed
    string Display { get; }                                                    // command line as text
}

public sealed record ProcessPipeline(IReadOnlyList<ProcessSpec> Stages)        // also: new ProcessPipeline(a, b, c)
{
    string? InputFile { get; init; }                                           // sent after the first stage's StdinText
    bool GunzipInput { get; init; }
    Action<long>? InputProgress { get; init; }                                 // bytes of InputFile read so far
    string? OutputFile { get; init; }                                          // appears only when the exit code is 0
    bool GzipOutput { get; init; }
    string Display { get; }
}
```

- `Program` is a tool name (resolved, see below) or an absolute path.
- A `ProcessSpec` converts to a `ProcessPipeline` by itself.
- Error output of all stages, and the output of the last one, go to the job's log. With `OutputFile` the last output goes
  to the file instead.
- Exit code: 0, or that of the last failed stage ("pipefail").
- Programs have **no terminal and an empty input**. A script that asks a question gets end-of-file, so pass its
  `--yes`-style option. Many programs switch colours off; pass their own option to force them.
- `/opt/homebrew/bin` and `/usr/local/bin` are added to PATH; the app's own `ASPNETCORE_*`, `DCX_OPS_*` and similar are removed.

Example, a dump out of a container without a password on any command line (`-e NAME` without a value passes it on):

```csharp
new ProcessPipeline(new ProcessSpec("docker", "exec", "-e", "MYSQL_PWD", target.Container!, "mysqldump", "-u", target.User, target.Database)
{
    Env = new Dictionary<string, string?> { ["MYSQL_PWD"] = target.Password },
})
{
    OutputFile = file, GzipOutput = true,
}
```

Direct use, for short questions only (`docker ps`, `ssh host screen -ls`); everything else is a job or a tail:

```csharp
public interface IProcessRunner
{
    Task<int> RunAsync(ProcessPipeline pipeline, IOutputWriter output, CancellationToken cancellationToken);   // also with the error output by itself
    Task<CapturedResult> CaptureAsync(ProcessSpec spec, TimeSpan timeout, CancellationToken cancellationToken = default);
    IOpenProgram Open(ProcessSpec spec);   // Input, Output, ErrorText, WaitAsync; you talk to it, and you dispose it
}

public sealed record CapturedResult(int ExitCode, string StdOut, string StdErr, bool TimedOut) { bool Succeeded { get; } }
```

### Tools

```csharp
public interface IToolResolver
{
    string? Find(string name);             // absolute path or null
    string Require(string name);           // throws ToolMissingException (HTTP 424 with an install hint)
    Task<IReadOnlyList<ToolInfo>> DescribeAllAsync(CancellationToken cancellationToken = default);
}

public sealed record ToolDefinition(string Name, string Purpose, string InstallHint, string[] VersionArgs, string[] ExtraDirs);
public sealed record ToolInfo(string Name, bool Found, string? Path, string? Version, string Purpose, string InstallHint);
```

Order: config `tools`, PATH, the tool's usual folders. On Windows `bash` is Git Bash, never WSL's. Defined: `ssh`,
`ssh-keygen`, `ssh-keyscan` (by the SSH feature), `git` (by Repos), `docker`, `bash`, `mysqldump`, `mysql`. Another one that should show on General / Settings: in your module,
`services.AddSingleton(new ToolDefinition(…))`. Tools on remote hosts are not covered.

The runner resolves tools when the program starts, inside the job. Call `Require` first when the user should get the
answer from the request instead of from a failed job.

## 4. Jobs

`Features/Jobs/IJobService.cs`. Inject `IJobService`.

```csharp
public interface IJobService
{
    JobInfo Start(JobRequest request);                         // returns at once
    JobInfo? Get(string id);
    IReadOnlyList<JobInfo> List(JobQuery? query = null);       // newest first
    Task<JobInfo?> CancelAsync(string id);                     // null = no such job; waits until it has ended
    Task<JobInfo> WaitAsync(string id, CancellationToken cancellationToken = default);
}

public sealed record JobRequest(string Kind, string Title)
{
    string? Project { get; init; }                             // project id
    ProcessPipeline? Pipeline { get; init; }                   // either this…
    Func<IJobContext, CancellationToken, Task<int>>? Body { get; init; }   // …or this
    string? CommandLine { get; init; }                         // default: Pipeline.Display
    string? ConcurrencyKey { get; init; }                      // same key = one after the other
    IReadOnlyDictionary<string, string> Meta { get; init; }    // stored with the job
}

public interface IJobContext : IOutputWriter                   // Write(ReadOnlySpan<byte>), WriteLine(string)
{
    string JobId { get; }
    string Directory { get; }                                  // .data/jobs/<id>
    Task<int> RunAsync(ProcessPipeline pipeline, CancellationToken cancellationToken);
    void SetMeta(string key, string value);
}

public sealed record JobInfo(string Id, string Kind, string Title, string? Project, string CommandLine)
{
    ERunState State; int? ExitCode; string? Error; DateTime CreatedAt; DateTime? StartedAt, EndedAt;
    IReadOnlyDictionary<string, string> Meta;
}

public sealed record JobQuery(string? Project = null, string? Kind = null, bool? Active = null, int Limit = 200);
```

- `ERunState` (`Main.Core.Streams`): `Queued`, `Running`, `Succeeded`, `Failed`, `Cancelled`, `Interrupted`; `state.IsFinished()`.
- `Body` returns the exit code; an exception fails the job and its message is shown. `context.RunAsync` returns a non-zero
  code instead of throwing, so check it before the next step. Pass the token on, or cancel will not work.
- `WriteLine` is an extension method (`using Main.Core.Streams`).
- Cancel: SIGTERM to the whole process tree, SIGKILL after 3 seconds (Windows: killed at once). It only reaches processes
  on this PC. Cancelling an `ssh` job does not stop what runs on the remote host.
- A program that ends but leaves background processes behind finishes the job after 2 seconds.
- When the app stops, running jobs are stopped and become `Interrupted`. After a crash they become `Interrupted` at the next
  start; their processes may still be running, nothing looks for them.
- `CommandLine`, `Title`, `Meta` and the output are stored as they are: no secrets.
- Old jobs are removed, see below: a job is no place to keep something, and a job id that is stored somewhere may lead nowhere later.

HTTP: `GET /api/jobs?project=&kind=&active=&limit=`, `GET /api/jobs/{id}`, `POST /api/jobs/{id}/cancel`,
`GET /api/jobs/{id}/output` (download). There is no HTTP start: your feature's own endpoint returns the `JobInfo`.

### Cleanup

`JobCleanup`, daily at 04:40 (background task `job-cleanup`), or "Clean up now" on General / Settings. Limits: `jobHistory` in the main config, `days` [30] since the end, `maxJobs` [2000], `maxMegabytes` [1024].
Over any of them the oldest go. **Never**: a job that runs or waits; one that ended less than a day ago; the last of each kind; the last, and the last good one, of each database that is backed up on a schedule
(`scheduled`, `target` and `database` in its meta). What runs does not count either. When what has to stay is already more than `maxMegabytes`, only the others are measured against it: one huge output of
today does not push out everything else. While the config cannot be read nothing is removed.
HTTP: `GET` and `PUT /api/jobs/history`, `POST /api/jobs/history/preview` (limits that are not saved), `/clean`.

**Other files in the data folder that grow**, and what bounds them:

| | |
|---|---|
| `notifications/sent.json` | 500 messages or about 1 MB |
| `notifications/status.json`, `status/states.json` | an entry for each item; 30 days after its last check it goes |
| `log-alerts/matches.json` | 200 for each rule; rules that are gone go 90 days after their last match |
| `backups/state.json` | the last and the last good run of each target; 90 days after its schedule is gone |
| `background/tasks.json` | the last run of each task; 90 days after the task is gone |
| `remote-runs/notify.json` | runs that still go on |
| `shell-backup/` | one copy of each shell file, never a second |
| `dumps/` | rules of their own, [mysql.md](mysql.md#scheduled-backups) |

A new file with entries needs a limit, too. The output of one job has none while it runs.

## 5. Tails

`Core/Streams/ITailService.cs`: a live stream that is not stored.

```csharp
public interface ITailService
{
    TailInfo Start(TailRequest request);                       // starts at once
    IReadOnlyList<TailInfo> List();
    Task<bool> StopAsync(string id);
}

public sealed record TailRequest(string Title, string? Project = null)
{
    ProcessPipeline? Pipeline { get; init; }                   // e.g. docker logs -f --tail 200 <container>
    Func<IOutputWriter, CancellationToken, Task<int>>? Body { get; init; }   // or C#, e.g. following a file on Windows
    string? CommandLine { get; init; }
}

public sealed record TailInfo(string Id, string Title, string? Project, string CommandLine, ERunState State, int? ExitCode, string? Error, DateTime StartedAt);
```

Your POST endpoint starts the tail and returns the `TailInfo`; the client puts its `id` into a `TerminalPane`. A tail is
stopped and forgotten 30 seconds after the last viewer has left. The last 1 MB is replayed to a viewer that joins or
reloads. HTTP: `GET /api/tails`, `DELETE /api/tails/{id}` (call it when a pane is closed on purpose).

## 6. Stream WebSocket

`WS /api/streams/{id}?tailBytes=N`, for job and tail ids alike. `TerminalPane` speaks it; you should not need to.

- Binary frames: output bytes. Text frames: JSON.
- `{"type":"info", id, kind, title, commandLine, state, exitCode, error}` first,
  `{"type":"skipped", "bytes": n}` where output is left out, `{"type":"end", …same fields}` last;
  or only `{"type":"notFound"}`. Then the server closes.

## 7. Add a client section

A folder `features/<name>/` with a `section.ts`; it is found by a glob import.

```ts
import { lazy } from 'react'
import type { SectionDefinition } from '../../app/sections'

export default {
  scope: 'project',        // 'general' or 'project'
  id: 'logs',              // part of the URL; unique within its scope
  title: 'Logs',
  order: 20,               // position in the menu, see the table
  component: lazy(() => import('./LogsPage')),
} satisfies SectionDefinition
```

A feature with several sections exports an array: `[ {…}, {…} ] satisfies SectionDefinition[]`.

| Scope | Ids in use, with their order | Component props | URL |
|---|---|---|---|
| general | `projects` 3, `status` 5, `hosts` 10, `logs` 15, `databases` 20, `scripts` 25, `remote-runs` 28, `jobs` 30, `background` 32, `notifications` 34, `settings` 40 | `GeneralSectionProps` `{ config }` | `/general/<id>` |
| project | `status` 5, `services` 10, `logs` 20, `scripts` 30, `databases` 40, `environments` 45, `settings` 50 | `ProjectSectionProps` `{ config, project }` | `/projects/<projectId>/<id>` |

The page is the default export of its file and starts with `<Page title="…">`. It may have its own `<Routes>` below its URL
(see `features/jobs/JobsPage.tsx`). A link on such a page works relative to the route it is in. Page state is separate per project. Only one feature may provide a given id.

## 8. Client building blocks

Requests (`api/client.ts`): `api.get<T>('/scripts')`, `.post<T>(path, body)`, `.put`, `.delete`; paths are relative to `/api`.
`get` and `post` take an `AbortSignal` as last argument. They throw `ApiError`, whose `message` can be shown as it is; `fields` and `usedBy` are lists, empty when there is nothing. Use TanStack Query for data; keep a feature's types and hooks in
its folder. Core types are in `api/types.ts`.

Changing projects (`api/projects.ts`): `useProjectChange()`, `fieldError`, see [project-model.md](project-model.md#for-editor-pages). Shared hooks (`api/hooks.ts`): `useConfig()`, `useSystemInfo()`, `useTools()`,
`useJobs({ project, kind, active, limit })` and `useJob(id)` (both poll), `useCancelJob()`, `useRefreshJobs()`.

Components: plain **Mantine** for `Button`, `TextInput`, `Select`, `Switch`, `Badge`, `Modal`, `Group`, `Stack`; compact
default sizes are set in `app/theme.ts`, so do not set sizes per use. Colours come from Mantine, which keeps dark mode working.
On top of that:

| Component | Props | Use |
|---|---|---|
| `components/Page` | `title, actions, fill, children` | Frame of every section. `fill`: exactly window height, for terminals |
| `components/FolderField` | `label, description, placeholder, value, onChange, error, relativeTo, files` | A folder on this PC, or a file: typed or picked from a list. With `relativeTo` (`{base, root}`) the path becomes relative |
| `components/SaveBar`, `FormDialog`, `useUnsavedChanges`, `MoveButtons`, `LinesField`, `VariablesField` | | Forms, see [project-model.md](project-model.md#for-editor-pages) |
| `components/SortableList` | `scope, items, keyOf, nameOf, onMove, onLeave, children, empty` | Entries in an order the user gives them, by drag or arrow keys. `children(item, handle)` places the handle; lists with the same `scope` exchange entries |
| `components/Panel` | `title, hint, actions, flush, children` | Bordered block. `flush` for a table inside |
| `components/CollapsibleGroup` | `title, count, state, actions, opened, onToggle, children` | One part of a list that opens and closes, several in a `<Panel flush>`. The page keeps `opened` |
| `components/EnvironmentTag` | `name, projects, look` | An environment in its colour; only the kind production is filled. Looked up in the config, first in `projects` (ids), or given as `look`. `components/environments`: `findEnvironment`, `useEnvironmentLook`, `colorOf`, `sortEnvironments` |
| `components/DataTable` | `columns, rows, rowKey, onRowClick, empty` | Tables. `Column<T>`: `key, title, render, width, align` |
| `components/ConfirmDialog` | `opened, title, children, confirmLabel, danger, requireText, onConfirm, onClose` | `requireText`: must be typed first. `onConfirm` may return a promise; an error keeps the dialog open and is shown |
| `components/SecretInput` | as `TextInput` | A masked line that no browser or password manager should keep. In the browser keep such a value in component state only: not in a query key, a mutation or the URL |
| `components/TerminalPane` | `streamId, title, height, actions, onEnd, footer, onQuestion` | Live output of a job or tail, with search, pause, clear, reconnect. `log`: it is a log, so it can filter and load older lines ([logs-services.md](logs-services.md#search-and-filter)). Its ⛶ button (or a double-click on the title) fills the window, Esc leaves. Fills its parent unless `height` is set. `footer`: below the output, also in the full window. `onQuestion(line)`: it seems to wait for an answer; null when not |
| `components/PaneGrid` | `children` | Terminal panes side by side, inside `<Page fill>` |
| `components/StateBadge` | `state, exitCode` | State of a job or tail |
| `components/ErrorNote` | `error` | A failed query or mutation; nothing when there is none |
| `features/status/StatusReason` | `message, problem, item, databases, color, size, children` | Why something does not work: message, link to the next step, explanation behind a click |
| `components/EmptyState` | `title, children` | Nothing to show yet |
| `components/ScheduleEditor`, `NotifyToggle` | `value, onChange, label, …` | A schedule, and "notify" with its channels, see [notifications.md](notifications.md#client-pieces) |
| `features/notifications/SentLogTable`, `MuteControl` | | The same |
| `components/format` | `formatTime, formatDuration, formatBytes, formatSoon, formatUntil` | |
| `features/jobs/JobView` | `jobId` | One job with command, cancel and terminal, to embed after a start. Put it in `<Page fill>` |
| `features/jobs/JobsTable` | `jobs, projects, empty` | Job list with cancel; feed it `useJobs({ project, kind })` |
| `features/jobs/CancelJobButton` | `job, compact` | Cancel; asks first for kinds where that does damage (a restore, a service from source). Add yours there |

After starting a job: `navigate('/general/jobs/' + job.id)`, or show `<JobView jobId={job.id} />` in place, and call
`useRefreshJobs()`'s function.

## 9. Background tasks, status events, notifications

Signatures, JSON shapes and rules: [notifications.md](notifications.md). In short:

- **Something on a schedule**: `services.AddSingleton<IBackgroundTaskSource, MyTasks>()`; `GetTasks()` makes `BackgroundTask(id, title, schedule, run)` from the config. No timers and no `BackgroundService` loops of your own. The one exception follows logs without a pause (`LogWatcher`).
- **When something goes down or comes back**: `IStatusMonitor.OnChange`, `OnCheck`, `OnSettled`, `GetStates`.
- **Tell the user**: `INotifier.Notify(setting, event)` with the `NotifyConfig` of the item. It returns at once, never throws, masks secrets, respects mutes.
- **Config**: a schedule is a `ScheduleConfig`, "tell me" is a `NotifyConfig` called `notify`, next to the item it is about.

## 10. Tests

`dcx-ops-web/Src/Main.Tests`. `TestApp` gives a temp folder with real services: `WriteConfig(json)` (a project inside it is converted into a file; an `ssh.dir` below the temp folder is added, unless `asItIs`), `WriteProject(id, json)`, `Config`, `Store`, `NewEditor()`, `NewServiceManager()`, `Tools`, `Runner`,
`Jobs`, `NewJobService()` (as after a restart), `Settings` (background tasks are off in it), `FakeSshDir()` (an `ssh.dir` that looks set up, so that commands for a remote host can be built), `TestApp.Bash(script, args)`, `WaitUntilAsync`, `ReadToEndAsync`. `ApiTests` shows how to go
through HTTP and the WebSocket. Put a feature's tests in its own file.

`DCX_OPS_TEST_DOCKER=1 dotnet test` also runs the viewer's tests against a real MySQL (`[DockerFact]`). They start a container of their own from `mysql:8.0` and
remove it; without the variable they are skipped.

**The ssh folder**: without `ssh.dir` in the config it is `~/.dcx-ops/ssh`, that of the person who runs the tests, and every change of a host rewrites its `config`. So a test begins with the `Settings` of `TestApp`: `DCX_OPS_SSH` in it is the folder for a config that names none.

Several people or agents at once: give each run its own `DCX_OPS_PORT`, `DCX_OPS_DATA` and `DCX_OPS_SSH` (and `DCX_OPS_CLIENT_PORT` with `--dev`).
Building into the same `bin/` folder at the same time can still collide; use separate checkouts for that.
