# DCX Ops — introduction

Local dev-ops tool: one .NET process on `127.0.0.1:20700`, UI in the browser. It does not deploy: that stays with the platform
you use for it. Ports: 20700 (API and built client) and 20720 (Vite, development only).

**The repo is public**, see [below](#the-repo-is-public). Real values live only in `config/local.config.json` and `config/projects/` (git-ignored).

## Layout

```
config/            example.config.json, example.project.json (documented schema); yours, git-ignored: local.config.json, projects/<id>.json, backups/
.data/             jobs/<id>/{job.json,output.log}, dumps/<target>/, background/, status/, notifications/, log-alerts/, remote-runs/, backups/; git-ignored
dcx-ops-web/       DcxOps.sln
  Src/Main/Src/Bootstrapper   host setup, automatic feature discovery
  Src/Main/Src/Core           Common, Config, Processes, Scheduling, Streams: used by every feature
  Src/Main/Src/Features       one folder per feature: Background, Config, Jobs, Logs, Mysql, Notifications, Projects, RemoteSessions, Repos, S3, Scripts, Services, Ssh, Status, SystemInfo, Tails, Transfer
  Src/Main/wwwroot            the built client; git-ignored, made by the run scripts
  Src/Main.Tests
dcx-ops-client/    src/app (shell, routes, section registry), src/api, src/components, src/features/<name>
dcx-ops-manager/   this file, docs/, tools/ (run.sh + run.cmd, dcx + dcx.cmd, check-public.mjs)
```

## Run and test

| What | Command |
|---|---|
| Run | `dcx-ops-manager/tools/run.sh` (`run.cmd` on Windows): builds what changed, starts, opens the browser |
| Develop | `run.sh --dev`: Vite with hot reload on 20720, and the self test buttons |
| Backend tests | `cd dcx-ops-web && dotnet test` (needs bash); `DCX_OPS_TEST_DOCKER=1` adds the ones with a throwaway MySQL |
| Client check | `cd dcx-ops-client && npm run build && npm run lint` |
| Before a commit | `node dcx-ops-manager/tools/check-public.mjs`: nothing of yours in the files git would publish, see [below](#the-repo-is-public) |
| Second instance | set `DCX_OPS_PORT`, `DCX_OPS_DATA`, `DCX_OPS_SSH`, and for `--dev` `DCX_OPS_CLIENT_PORT`; two instances cannot share a data folder. Without `DCX_OPS_SSH`, or with the same `ssh.dir` in its config, it rewrites the ssh config of the first. `DCX_OPS_BACKGROUND=off` when its config names real servers: otherwise it checks them |

## Add a feature

1. Backend: a folder `Src/Features/<Name>/` with a controller, a service, its contracts, and one `IFeatureModule` class.
2. Client: a folder `src/features/<name>/` with a `section.ts`.
3. Neither side has a list to edit; both are discovered.

## Docs

| File | About |
|---|---|
| [first-run.md](docs/first-run.md) | Checklist for a new PC: config, ssh key, hosts, `dcx`, first remote build |
| [adding-a-project.md](docs/adding-a-project.md) | From nothing to a project that runs, on the page |
| [transfer.md](docs/transfer.md) | A new computer: export, import, and cloning the projects |
| [project-model.md](docs/project-model.md) | A project: its file, every field, the API that changes it |
| [contracts.md](docs/contracts.md) | What a feature builds on, with exact signatures |
| [ssh.md](docs/ssh.md) | The app's own ssh, commands on hosts, `dcx` |
| [adding-a-script.md](docs/adding-a-script.md) | From a shell script to a form with dropdowns, step by step |
| [scripts.md](docs/scripts.md) | Scripts, their editor, arguments, remote runs in `screen` |
| [logs-services.md](docs/logs-services.md) | Live logs, search in them, alerts on their lines; start and stop |
| [mysql.md](docs/mysql.md) | Targets, the read-only viewer, dumps, restores, S3 |
| [status.md](docs/status.md) | What is online: deployed endpoints, hosts, databases, S3, services |
| [notifications.md](docs/notifications.md) | Background tasks and schedules, status events, Telegram and Discord |

## Config

`local.config.json` is about this PC, and each project has a file of its own ([project-model.md](docs/project-model.md)): in `config/projects/`, or in a repository of the project.
The two example files document every field; the C# types are in `Core/Config/AppConfig.cs` and `ProjectConfig.cs`. **Nothing in the code is about one project**: no names, hosts or script options.

| Section | Holds |
|---|---|
| `projectsRoot` | the folder on this PC that holds the projects; the only path that differs between PCs |
| `hosts` | name, kind (`local`, `remote`, `git`), label (what this machine is, in a word of your own), sshAlias, address, port, user, key (name of an ssh key), projectsRoot (on that host) |
| `projects` | the id of each, and `file` when its definition is in a repository |
| a definition | rootPath, `environments` (host, kind, endpoints), `services` (container, ports and logs per environment, start, stop), `modes` and `stop` (ways to start and stop all), `scripts` (path, args, host or environment, runner), `logAlerts`, `databases` (names from mysqlTargets), `repos`, `sharedRepos` |
| `general` | rootPath, `scripts` and `repos` that belong to no single project |
| `mysqlTargets` | name, mode (`direct`, `container`), host, container or address and port, database, user, password, environment, server (folder of its dumps), protected, `backup` (its schedule, [mysql.md](docs/mysql.md#scheduled-backups)) |
| `databaseViewer` | pageSize, maxRows, timeoutSeconds |
| `notifications` | `channels`: name, type (`telegram`, `discord`), enabled, botToken and chatId, or webhookUrl; `status`: when something counts as down |
| `statusChecks` | `schedule` of the checks in the background |
| `jobHistory` | how much of the job history is kept: days, maxJobs, maxMegabytes ([contracts.md](docs/contracts.md#cleanup)) |
| `s3` | endpoint, region, bucket, accessKey, secretKey, prefix, forcePathStyle |
| `ssh` | dir (default `~/.dcx-ops/ssh`), defaultKey |
| `tools` | optional paths of programs the app does not find by itself |

**Paths are relative.** `projectsRoot`, then a project's `rootPath`, then its script and log paths. For a script or log on another
host: that host's `projectsRoot`, then the path. `{projectsRoot}` inside a script argument or `env` value becomes the root as well.
Absolute paths and `~/…` are taken as they are, for what lies outside the projects folder. `ConfigPaths` resolves all of it.

**Edited in two ways.** By hand, or on the page: projects root, S3 and notification channels on General / Settings, hosts and keys on General / Hosts / SSH,
MySQL targets on the Databases pages. Projects on General / Projects and on the pages of each project ([adding-a-project.md](docs/adding-a-project.md)).
The app replaces only the section it changes (comments elsewhere stay), writes all files of a change or none, and first copies the old ones to
`config/backups/` (the newest 20 of each stay). A file of the version that had everything in one is converted when it is first read.

The files are re-read when they change. Broken references and left-over `CHANGE_ME` values show on General / Settings.

## The repo is public

No names, hosts, addresses, folders, buckets or keys of anybody in committed files. Examples and tests use made-up ones: `my-app`, `shop`, `box.example.com`, 192.0.2.1.

- **`tools/check-public.mjs`** (Node, the same on every system) is the gate before a commit. It searches the tracked files and the new ones that are not ignored, and ends with 1 on a hit.
  Its words are not in the repo: it takes them, each time, from the local config and all project files (projects, services, containers, scripts, hosts, addresses, databases, bucket,
  repositories, launcher settings, passwords), from this computer (user, home folder, name) and from git. More, e.g. a company name: `config/private-words.local.txt`, one on each line.
- `tools/check-public.allow.txt` holds common words that would be found by mistake. It is committed, so only what says nothing about anybody.
- `PublicFilesTests` needs no config: it refuses home folders, real domains and addresses outside the ranges for documentation.

## Rules

- Everything that runs a program and should be remembered is a **job**; a live view that should not is a **tail**.
- The database viewer only reads. A statement typed there is the one thing the client may send as it is; it goes through `SqlGuard` into a
  read-only session ([mysql.md](docs/mysql.md)).
- There is no endpoint that runs a command sent by the client. A feature's endpoint takes ids (project, script, target)
  and builds the command from the config. The one exception is the test run of the script editor: a definition that is not saved yet, checked as if it were. It allows no more
  than saving and running does.
- A GET never changes anything: the protection against other web pages (`LocalOnlyMiddleware`) relies on it.
- Passwords go to programs through `ProcessSpec.Env` or `StdinText`, never through arguments, titles or meta: those are
  shown and stored.
- What runs by itself is a background task ([notifications.md](docs/notifications.md)), never a timer of its own. Messages go out through `INotifier` only.
- Jobs end with the app. Work that must survive it runs in a `screen` session on the host.
- Whatever is written again and again has a limit: jobs are cleaned up daily, for the other files see [contracts.md](docs/contracts.md#cleanup).
