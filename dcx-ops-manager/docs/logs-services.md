# Logs and services

## Logs

Project / Logs and General / Logs (several projects next to each other). Pick sources, each gets a pane. What is open is
remembered in the browser. The tag of a pane says which environment it shows; prod is the only red one. A pane holds a tail: it is stopped when the pane is closed or the page is left.

Sources come from `services[].environments[].logSources` of the project ([project-model.md](project-model.md)). Where one is read follows from its environment:

| Source | On this PC | On another host |
|---|---|---|
| `docker` | `docker logs -f --tail N <container>` | the same over the app's ssh |
| `file` | `FileFollower` (C#, the same on Mac, Linux and Windows) | `tail -n N -F`, after waiting for a file to exist |

- Paths, wildcards and dates: [project-model.md](project-model.md#dates-in-log-paths).
- A local file source also picks up new files that match and the next day's file. A remote one does so only with `newestOnly`; otherwise it keeps the files it started with:
  use the pane's ↻ after midnight.
- Remote hosts need `bash` and a `ps` that knows `-o ppid= -p`. A remote follower ends itself about 5 seconds after
  the connection is gone.
- A docker pane ends when its container is removed or replaced: ↻ opens it again.

The button with the four corners, or a double-click on the title, makes any terminal pane fill the window; Esc or the button
brings it back. The other panes go on underneath. "Whole screen" then also hides the browser.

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
| `POST /api/logs/containers` | `{host}`: what `docker ps -a` lists there, for the form. `{problem, containers: [{name, image, status}]}` |
| `POST /api/logs/test` | is a source there, see [project-model.md](project-model.md#trying-things-out) |
| `GET /api/services/{project}` | states; `modes` are those a service can be started in by itself |
| `POST …/start` | `{mode, service?, args?, ownTerminal?}`, answers a job |
| `POST …/stop` | `{service?, args?}`, answers a job |
| `POST …/preview` | the command lines, see [project-model.md](project-model.md#trying-things-out) |

Each started service is a job of kind `service` with `meta.service`, `meta.mode` and `meta.runsIn` (`Docker`, `Process`); starting and stopping are `service-start` and `service-stop`.
