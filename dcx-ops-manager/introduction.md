# DCX Ops — introduction

Local dev-ops tool: one .NET process on `127.0.0.1:20700`, UI in the browser. Deployment stays in Dokploy.
App number 07; ports 20700 (API and built client) and 20720 (Vite, development only).

**The repo is public:** no host names, addresses, user names, bucket names or keys in committed files. Real values live
only in `config/local.config.json` (git-ignored).

## Layout

```
config/            example.config.json (documented schema), local.config.json (yours), backups/ (its older versions; git-ignored)
.data/             jobs/<id>/{job.json,output.log}, dumps/<target>/; git-ignored
dcx-ops-web/       DcxOps.sln
  Src/Main/Src/Bootstrapper   host setup, automatic feature discovery
  Src/Main/Src/Core           Common, Config, Processes, Streams: used by every feature
  Src/Main/Src/Features       one folder per feature: Config, Jobs, Logs, Mysql, RemoteSessions, Repos, S3, Scripts, Services, Ssh, Status, SystemInfo, Tails, Transfer
  Src/Main/wwwroot            the built client; git-ignored, made by the run scripts
  Src/Main.Tests
dcx-ops-client/    src/app (shell, routes, section registry), src/api, src/components, src/features/<name>
dcx-ops-manager/   this file, docs/, tools/ (run.sh + run.cmd, dcx + dcx.cmd)
```

## Run and test

| What | Command |
|---|---|
| Run | `dcx-ops-manager/tools/run.sh` (`run.cmd` on Windows): builds what changed, starts, opens the browser |
| Develop | `run.sh --dev`: Vite with hot reload on 20720, and the self test buttons |
| Backend tests | `cd dcx-ops-web && dotnet test` (needs bash); `DCX_OPS_TEST_DOCKER=1` adds the ones with a throwaway MySQL |
| Client check | `cd dcx-ops-client && npm run build && npm run lint` |
| Second instance | set `DCX_OPS_PORT`, `DCX_OPS_DATA`, and for `--dev` `DCX_OPS_CLIENT_PORT`; two instances cannot share a data folder |

## Add a feature

1. Backend: a folder `Src/Features/<Name>/` with a controller, a service, its contracts, and one `IFeatureModule` class.
2. Client: a folder `src/features/<name>/` with a `section.ts`.
3. Neither side has a list to edit; both are discovered.

## Docs

| File | About |
|---|---|
| [first-run.md](docs/first-run.md) | Checklist for a new PC: config, ssh key, hosts, `dcx`, first remote build |
| [transfer.md](docs/transfer.md) | A new computer: export, import, and cloning the projects |
| [contracts.md](docs/contracts.md) | What a feature builds on, with exact signatures |
| [ssh.md](docs/ssh.md) | The app's own ssh, commands on hosts, `dcx` |
| [scripts.md](docs/scripts.md) | Scripts, arguments, remote runs in `screen` |
| [logs-services.md](docs/logs-services.md) | Live logs, start and stop |
| [mysql.md](docs/mysql.md) | Targets, the read-only viewer, dumps, restores, S3 |
| [status.md](docs/status.md) | What is online: deployed endpoints, hosts, databases, S3, services |

## Config

`config/example.config.json` documents every field; the C# types are in `Core/Config/AppConfig.cs`.

| Section | Holds |
|---|---|
| `projectsRoot` | the folder on this PC that holds the projects; the only path that differs between PCs |
| `hosts` | name, kind (`local`, `remote`, `git`), sshAlias, address, port, user, key (name of an ssh key), projectsRoot (on that host) |
| `projects` | id, name, rootPath, `services` (container, ports, logSources), `scripts` (path, args, host, runner), `databases` (names from mysqlTargets), `environments` (deployed endpoints for the Status pages), `repos` (git repositories to clone), `sharedRepos` |
| `general` | rootPath, `scripts` and `repos` that belong to no single project |
| `mysqlTargets` | name, mode (`direct`, `container`), host, container or address and port, database, user, password, environment, server (folder of its dumps), protected |
| `databaseViewer` | pageSize, maxRows, timeoutSeconds |
| `s3` | endpoint, region, bucket, accessKey, secretKey, prefix, forcePathStyle |
| `ssh` | dir (default `~/.dcx-ops/ssh`), defaultKey |
| `tools` | optional paths of programs the app does not find by itself |

**Paths are relative.** `projectsRoot`, then a project's `rootPath`, then its script and log paths. For a script or log on another
host: that host's `projectsRoot`, then the path. `{projectsRoot}` inside a script argument or `env` value becomes the root as well.
Absolute paths and `~/…` are taken as they are, for what lies outside the projects folder. `ConfigPaths` resolves all of it.

**Edited in two ways.** By hand, or on the page: projects root and S3 on General / Settings, hosts and keys on General / Hosts / SSH,
MySQL targets on the Databases pages.
The page replaces only the section it changes (comments elsewhere stay), writes the file in one step, and first copies the old one to
`config/backups/` (the newest 20 stay).

The file is re-read when it changes. Broken references and left-over `CHANGE_ME` values show on General / Settings.

## Rules

- Everything that runs a program and should be remembered is a **job**; a live view that should not is a **tail**.
- The database viewer only reads. A statement typed there is the one thing the client may send as it is; it goes through `SqlGuard` into a
  read-only session ([mysql.md](docs/mysql.md)).
- There is no endpoint that runs a command sent by the client. A feature's endpoint takes ids (project, script, target)
  and builds the command from the config.
- A GET never changes anything: the protection against other web pages (`LocalOnlyMiddleware`) relies on it.
- Passwords go to programs through `ProcessSpec.Env` or `StdinText`, never through arguments, titles or meta: those are
  shown and stored.
- Jobs end with the app. Work that must survive it runs in a `screen` session on the host.
