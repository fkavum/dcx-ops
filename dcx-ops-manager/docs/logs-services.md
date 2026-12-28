# Logs and services

## Logs

Project / Logs and General / Logs (several projects next to each other). Pick sources, each gets a pane. What is open is
remembered in the browser. The tag of a pane says which environment it shows; prod is the only red one. A pane holds a tail: it is stopped when the pane is closed or the page is left.

Sources come from `services[].environments[].logSources` of the project ([project-model.md](project-model.md)). Where one is read follows from its environment:

| Source | On this PC | On another host |
|---|---|---|
| `docker` | `docker logs -f -t --tail N <container>` | the same over the app's ssh |
| `file` | `FileFollower` (C#, the same on Mac, Linux and Windows) | a bash loop that does the same, `LogCommands.RemoteFiles`; looks once a second |

- Paths, wildcards and dates: [project-model.md](project-model.md#dates-in-log-paths).
- New files that match, and the next day's file, are picked up everywhere, from their first line. With `newestOnly` only the one written last is followed.
- Remote hosts need `bash`, `stat`, `tail` and `head`. The command there says something every 15 seconds (behind the sign 30, taken out again by `RemoteOutput.cs`) and ends when nobody listens any more.
- `-t` puts the time in front of each line of a container. The page takes it off, or shows it ("Times"). It is what "Load older" goes by. For a file the stream holds marks with file and position instead (`FileOutput.cs`).
- A docker pane ends when its container is removed or replaced: ↻ opens it again.

The button with the four corners, or a double-click on the title, makes any terminal pane fill the window; Esc or the button
brings it back. The other panes go on underneath. "Whole screen" then also hides the browser.

### Search and filter

Every terminal pane has a search: plain text or an expression (JavaScript's), case, whole words, "12 of 340", Enter and Shift+Enter. It looks at everything that is loaded and marks what is visible.
Code: `components/terminal`.

| | Log panes (`LogView.ts`) | Jobs, remote runs (`RawView.ts`) |
|---|---|---|
| Source of truth | a list of lines, which the terminal only shows | the terminal: progress lines and cursor movements work |
| Search | as lines come | the same; while there is output, once a second |
| Only matching lines (with 0 to 30 around), hide them | yes; the log goes on meanwhile | no |
| Errors, Warnings: ready-made searches | yes | no |
| Load older, 5000 at a time | yes: earlier lines of the container or file, then the file written before it (a date in the path, or `newestOnly`) | no |
| Times, Go to | containers | no |
| Alert… | yes: the search becomes an alert for this log | no |

- With several panes, the field at the top searches all of them; next and previous walk from pane to pane. A pane can be searched by itself afterwards.
- A log pane keeps about 50,000 rows of 100 characters and drops the oldest, up to 100,000 when older ones were loaded. Lines are cut at 10,000 characters. Of escape sequences only colours stay. A line without an end shows after a moment.
- "since …" is the time of the first loaded line, when it has one that can be recognised.
- An expression that would take very long is refused: it is tried on short lines first.
- A link opens a log at a line: `/projects/<id>/logs?service=&environment=&source=&find=` (`logLink`). It looks up to 60,000 lines back.

### Alerts

Project / Logs / **Alerts** (`logs/alerts`, also under General for all projects): a message when a line matches. Also from a search in a pane, and from **Edit sources**. Stored in
[`logAlerts`](project-model.md#types) of the project. Code: `Features/Logs/Alerts`, `features/logs/alerts`.

- **What it is about**: one log, all of a service, of an environment, or of the project; sources that are added later too. Each log is counted by itself.
- **When**: `count` matching lines within `withinMinutes` (1 and 1: every line) send a message with up to 3 lines before and after (those that come within 2 seconds). Then it is silent for `cooldownMinutes` (10); at the
  end one message says how many more there were, if they were at least `count`, and begins the next silence. So an endless stream is one message in each silence. Times are those of reading, not those in the lines.
- **Looks for** text or an expression (.NET's), in the line without colours; the first 16 KB of it. Expressions run without going back, so their time only grows with the line. The few that need that (`(?=`, `(?<=`, `\1`) are tried on
  bad lines when they are saved, and have 100 ms for a line; after 3 times too long the rule is not used on this log any more, and the page says so.
- **Try** in the form uses the same code on the last 500 lines of a log, or on pasted ones. Only lines of containers have times, so only for them it can tell what `count` would have done.
- **Matches**: the newest 200 of each rule (150 that led to nothing), at most 20 a minute from one log, masked. A new name takes them along.
- **Mute** a rule, the project or everything: matches are listed, nothing is sent. After the mute of a rule the next match is told at once. **Pause watching** ends the following itself; what happens meanwhile is not told later.

**Following** (`LogWatcher.cs`, `SourceWatcher.cs`): one follower for each log, however many rules. It begins with what is written from then on.

| Ends | Goes on |
|---|---|
| container stopped, removed, replaced | tried after 2, 5, 10, 30 s, then every minute; from the time of the last line (up to 20,000 lines back) |
| file rotated, new day | at once: position per file; a new file from its first line |
| ssh lost | when the connection is back, from the last line or byte |
| app stopped | files: from the saved position, if that was within a day, up to 5 MB back. Containers: from then on |

**One login for each host** (`HostLink.cs`): all watched logs of a host share one ssh connection (`ControlMaster`), and a pane that is opened meanwhile uses it too. Tried again after 5, 15, 30 s, 1, 2 min, then every 5; not at all while the last
status check says offline (believed for 10 minutes); an hour after a refused login, an untrusted or changed host key. A status check that finds the host online, or "Try again now", ends the wait. sshd allows 10 sessions in one connection
(`MaxSessions`): further logs make their own. Windows cannot share: there each log has a login, but only after one has worked.

`DCX_OPS_BACKGROUND=off`: nothing is followed. State: `.data/log-alerts/` (`matches.json`, `state.json`).

### Editing sources

**Edit sources** on the Logs page of a project (`logs/edit`, `features/logs/edit`): all sources by environment, with add, edit, order and remove. `?add=<environment>&service=<service>` opens the form
for a new one. The containers to choose from come from the host when the field is first used; without a list the name is typed. `dates.ts` is the twin of `LogPath.cs`, and recognises the date in the
name of one day's file. After a new name, open panes follow (`renameOpenLogs`).

### Groups

One for each environment of the project, in the order of its definition, also when it has no logs (`LogGroups.cs`). Two environments may be on one host.

- Which groups are closed is remembered in the browser per project, the same under General / Logs.
- A group whose logs cannot be opened says why: the host is not filled in, the app's ssh is not set up (asked from the backend on every
  look), or the last status check found the host offline or refusing the login. "Check again" repeats that check. A host
  that was not checked yet can be tried. Panes that are open already stay open.

## Services

Project / Services, this PC only: what the service is in the environment `local`. How things start and stop is configured, see
[project-model.md](project-model.md#types); nothing about a project is in the code.

**Editing.** **Edit services** and **Edit** on a line lead to `services/edit` (`features/services/edit`): services, the ways to start (modes) and how the whole project is stopped. The Services page
itself only starts and stops. The form of a service shows the command lines of `…/preview` while it is typed. When a project has no way to start yet, the form offers "In Docker" and "From source".
They are saved together with the service (`newModes`), so a form that is cancelled leaves nothing behind. A mode that nothing uses has no button.

**Start.** A project has modes, each a button. It opens a dialog with the commands that will run and the options of the script, if there is one; nothing starts before **Start** there. A single
service starts from the menu on its line. In a mode the project starts by one script for all (`modes[].start`), by what each service says for itself (`services[].start`), or both: the script first, then the
services with a start of their own, in their order.

| | Runs as |
|---|---|
| launcher | the script writes one script per service, each becomes a job ([contract](project-model.md#the-launcher-contract)). `LauncherScripts.cs` reads them |
| script | one job for the whole project |
| service, `compose` | one job: `docker compose up -d`, then `logs -f` |
| service, `command` | one job: the program |

With a `readyPort` the next service waits until something listens there. `ServiceCommands.cs` builds all command lines, for the run and the preview.

**What survives closing DCX Ops**

| Started | Afterwards |
|---|---|
| in Docker | keeps running; follow it again with the Logs button |
| as a process of a job | stops with the app |
| in my terminal | not the app's; lives in its window |

**One service.** By its own start, or by the launcher, which then also brings up its `sharedService`; a service without a script of its own, like a database, is part of that. A mode with a plain script starts only
the whole project; its services show as "outside the app".

**Stop.** The app's jobs first, except that of a `sharedService`. Then the project's `stop`: a script, a command, or each service on its own, without the containers that other projects use. One
service: its job, then its `stop`, or `docker stop <container>`. `freePorts` ends what still listens on the ports, except Docker's own processes and the app (`PortCleaner.cs`; needs `lsof` on macOS and Linux).

**In my terminal** (`ownTerminal`) runs the script as from a shell. The app has no keyboard input, so use it for hot reload.

**State.** Container state from `docker ps`, otherwise the list of listening ports. Ports are never connected to: MySQL counts
such probes as failed logins and blocks the address after a while. "Outside the app" is a process on the port that the app did
not start. A service with neither a container nor a port runs as long as the process that the app started for it.

## API

| | |
|---|---|
| `GET /api/logs/groups` | the environments of every project with their sources; asks no host |
| `POST /api/logs/open` | `{project, service, environment, source, lines}`, answers a tail |
| `POST /api/logs/older` | `{project, service, environment, source, lines, before?: {stamp?, file?, offset?, have?}}`, answers `{lines, file, offset, atStart}` |
| `GET /api/logs/alerts` | `{paused, isOff, logs: [state of each watched log], rules: [mute, last match]}` |
| `GET …/alerts/matches?project=&rule=` | the matches, newest first |
| `PUT …/alerts/paused`, `PUT …/alerts/mute`, `POST …/alerts/retry` | `{paused}`; `{project, rule, muted, minutes?}`; nothing |
| `POST …/alerts/try` | `{project, rule: {fields}, lines?}` or with `service, environment, source, last?`; sends and saves nothing |
| `POST /api/logs/containers` | `{host}`: what `docker ps -a` lists there, for the form. `{problem, containers: [{name, image, status}]}` |
| `POST /api/logs/test` | is a source there, see [project-model.md](project-model.md#trying-things-out) |
| `GET /api/services/{project}` | states; `modes` are those a service can be started in by itself |
| `POST …/start` | `{mode, service?, args?, ownTerminal?}`, answers a job |
| `POST …/stop` | `{service?, args?}`, answers a job |
| `POST …/preview` | the command lines, see [project-model.md](project-model.md#trying-things-out) |

Each started service is a job of kind `service` with `meta.service`, `meta.mode` and `meta.runsIn` (`Docker`, `Process`); starting and stopping are `service-start` and `service-stop`.
