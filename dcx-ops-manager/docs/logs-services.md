# Logs and services

## Logs

Project / Logs and General / Logs (several projects next to each other). Pick sources, each gets a pane. What is open is
remembered in the browser. The tag of a pane says which environment it shows; prod is the only red one. A pane holds a tail: it is stopped when the pane is closed or the page is left.

Sources come from `services[].logSources` in the config:

| Source | On this PC | On a remote host (`host`) |
|---|---|---|
| `docker` | `docker logs -f --tail N <container>` | the same over the app's ssh |
| `file` | `FileFollower` (C#, the same on Mac, Linux and Windows) | `tail -n N -F`, after waiting for a file to exist |

- `path` is relative to the project's folder, or to the `projectsRoot` of the host. It may hold `*`, `?` and a leading `~/`; nothing else is expanded. `%DATE%` is today's `yyyyMMdd`, for a remote file by
  the host's clock.
- A local file source also picks up new files that match and the next day's file. A remote one keeps the files it started with:
  use the pane's ↻ after midnight.
- Remote hosts need `bash` and a `ps` that knows `-o ppid= -p`. A remote follower ends itself about 5 seconds after
  the connection is gone.
- A docker pane ends when its container is removed or replaced: ↻ opens it again.

The button with the four corners, or a double-click on the title, makes any terminal pane fill the window; Esc or the button
brings it back. The other panes go on underneath. "Whole screen" then also hides the browser.

### Groups

The sources are grouped by where they run. `LogGroups.cs` decides, from the `host` of the source; there is no field for it:

| `host` of the source | Group |
|---|---|
| none, or a host of kind `local` | `local` |
| any other | the name of the host |

So name the host of an environment like the environment (`prod`, `dev`): upper and lower case do not matter. When one server holds
two environments, list it twice in `hosts`, with two names and two `sshAlias`es.

- `local` is always there, `dev` and `prod` when a host or an environment of the project has that name, other environments
  when the project lists them, and other hosts when the project has a source there.
- Which groups are closed is remembered in the browser per project, the same under General / Logs.
- A group whose logs cannot be opened says why: the host is not filled in, the app's ssh is not set up (asked from the backend on every
  look), or the last status check found the host offline or refusing the login. "Check again" repeats that check. A host
  that was not checked yet can be tried. Panes that are open already stay open.

## Services

Project / Services, this PC only. It uses the scripts with the roles `runDocker`, `runManual` and `stop`.

**Start.** The shared launcher (a run script with `project.sh` or `project.cmd` next to it) is run with `--terminal=none`: it does
its checks and writes one script per service to `.run/`, but opens no windows. The app copies those scripts and runs
each as a job. `LauncherPanes.cs` is the only place that knows their format; it changes three things:

| In the pane script | In the job | Why |
|---|---|---|
| interactive shell at the end | removed | the job ends with the service, with its exit code |
| `trap … kill 0` | removed | it signals the whole process group, which includes DCX Ops |
| `docker compose up` | `up -d`, then `logs -f` | the containers belong to Docker, not to the job |

Any other run script is run as it is, as one job.

**What survives closing DCX Ops**

| Started | Afterwards |
|---|---|
| in Docker | keeps running; follow it again with the Logs button |
| from source | stops with the app |
| in my terminal | not the app's; lives in its window |

**One service.** Starting one also brings up the shared infrastructure (the `infra` pane); a service without a pane of its own, like
mysql, is that infrastructure. When other services run already, the launcher is run with `--dry-run`, because its port check
would refuse. Service names in the config must be those in `project.sh`.

**Stop.** The whole project: the app's jobs first, then the stop script, which leaves the shared database running unless `stop-infra`
is chosen. One service: its job, or `docker stop <container>`.

A run script that is not the shared launcher runs as one job for the whole project. Its services show as "outside the app"; stop them
with the project's Stop or by cancelling the job.

**In my terminal** runs the launcher as from a shell. The app has no keyboard input, so use it for Flutter hot reload.

**State.** Container state from `docker ps`, otherwise the list of listening ports. Ports are never connected to: MySQL counts
such probes as failed logins and blocks the address after a while. "Outside the app" is a process on the port that the app did
not start.

## API

`POST /api/logs/open` `{project, service, source, lines}` returns a tail. `GET /api/logs/groups` gives the groups of every project
and asks no host. `GET /api/services/{project}`,
`POST /api/services/{project}/start` `{mode, service?, args?, ownTerminal?}`, `POST …/stop` `{service?, args?}` return a job; each started service
is a job of kind `service` with `meta.service` and `meta.mode`.
