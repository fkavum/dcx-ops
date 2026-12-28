# DCX Ops

**A local ops tool, not a server tool.** It runs on your own PC, opens in the browser, and reaches your servers over ssh.
Nothing is installed on them.

![A build started in a screen session on a remote build machine, answered when it asks for a password, and still running after leaving the page](docs/media/remote-build.gif)

*A build on a remote machine, inside `screen`: it asks for a password, gets it from the page, and goes on when the page is closed.*

- **Local and server side in one place.** The services on your PC, the dev server and production: same page, same buttons.
- **Live logs from everywhere.** Docker containers and log files, local and remote, side by side.
- **Your scripts, automated.** Every script gets a form. Run it here, over ssh, or as a long build inside `screen` that goes on without you.

A deployment platform (Dokploy, Coolify and the like) puts your app on a server. DCX Ops does the work around that: the ssh setup,
the logs, the build machine, the database dumps, the "is it up?" question.

## Why local

| | |
|---|---|
| **No agent** | Servers only need `ssh` and `bash`; `docker`, `screen` and `gzip` where you use them |
| **No account, no database, no login** | One process on your PC. It listens on 127.0.0.1 only and answers only its own page |
| **Its own ssh** | Keys, config and known_hosts of its own. Your `~/.ssh` is never changed |
| **No file to edit** | Projects, services, logs and scripts are made on the page; the config stays readable JSON |
| **One file to move** | Export everything, import it on another PC, clone all projects with one button |

## Tour

The pictures are from the demo that comes with the repository ([`demo/`](demo/README.md)): a made-up shop with three fake servers.

### Scripts, here or on another machine

A script is a file you already have. DCX Ops gives it a form: switches, dropdowns, numbers, lists, and secrets that are masked,
handed over as an environment variable and never stored. The exact command is shown before anything runs.

![The script editor: the fields of the form on the left, the finished form and its command on the right](docs/media/script-editor.png)

Three ways to run one:

| Runs | Good for |
|---|---|
| on this PC | gates, generators, local tools |
| over ssh | migrations, cache tools, quick server jobs; output is live on the page |
| in `screen` on a remote host | long builds. The run goes on when the app or the connection is gone; follow it, attach to it in a terminal or stop it later |

A script that stops and asks something gets its answer from the page ("Send input", hidden for passwords).
**Notify me when it ends** sends a Telegram or Discord message with the result and the last lines, also when no page is open.

### Logs

Sources are grouped by environment. Open as many as you like next to each other; find in all of them at once, show only errors,
load older lines, fill the window with one.

![Three logs of the same service, local, dev and prod, side by side, with a search over all of them](docs/media/logs.gif)

**Log alerts** follow logs in the background and send a message when lines match, for example three `payment failed` within ten minutes.

![Log alerts: two rules and the logs they watch](docs/media/log-alerts.png)

### Status

What is online, checked in the background: deployed endpoints with their certificates, hosts, databases, S3 and the services on this PC.
Ring the bell on a row and you get a message when it goes down and when it is back.

![The status page: every project and environment, with endpoints, latency and certificates](docs/media/status.png)

### Services on this PC

Start and stop a project's services: docker compose, any command, or a launcher script of your own. One click to their logs.

![The services of a project with their state, ports and a live log](docs/media/services.png)

### SSH

Named keys, one per host if you like. **Set up…** does it in order: trust the server, install the key there, test the login.
`sshf <host>` in your own terminal uses the same config (macOS, Linux, Windows).

![Hosts and keys: three hosts, trusted, login works](docs/media/ssh.png)

### Databases

MySQL dump and restore, in a container or installed, local or over ssh, to a folder or to any S3-compatible bucket.
A safety dump before every restore, production restore locked, scheduled backups with keep rules (last, days, weeks, months).

![Database targets by environment with their state and backup schedule](docs/media/databases.png)

A read-only viewer for every database, also the remote ones: tables, rows, structure, your own SELECTs, and two databases compared.
Read-only is enforced by the server, not by the page.

![The database viewer showing the rows of a table](docs/media/db-viewer.png)

## An example

A project is one JSON file, written by the page. This is a service with two log sources on the dev server, and a build that runs
in `screen` on a build machine:

```json
{
  "id": "acme-shop",
  "environments": [
    { "name": "local", "kind": "local" },
    { "name": "dev", "kind": "development", "host": "dev",
      "endpoints": [{ "name": "api", "kind": "http", "url": "https://dev.example.com/api/health" }] }
  ],
  "services": [
    { "name": "api",
      "environments": [
        { "environment": "dev", "container": "shop-api",
          "logSources": [
            { "name": "docker", "type": "docker" },
            { "name": "file", "type": "file", "path": "acme-shop/logs/api-%DATE:yyyy-MM-dd%.log" }
          ] }
      ] }
  ],
  "scripts": [
    { "id": "ios-build", "name": "Build the iOS app",
      "path": "acme-shop/tools/ios-build.sh",
      "host": "build-mac", "runner": "screen", "notifyEnd": "on",
      "args": [
        { "name": "Version", "type": "text", "format": "--version={value}", "required": true },
        { "name": "Lane", "type": "choice", "format": "--lane={value}", "choices": ["testflight", "adhoc"] },
        { "name": "Keychain password", "type": "secret", "variable": "KEYCHAIN_PASSWORD" },
        { "name": "Clean build", "type": "flag", "format": "--clean" }
      ] }
  ]
}
```

And in a terminal, with the app's keys and hosts, whether the app runs or not:

```sh
sshf dev                          # ssh -F <the app's config> dev
sshf -t build-mac screen -r       # attach to a running build
dcx ssh dev docker ps             # the same through the dcx wrapper
```

## Try it

**The demo**, with nothing of yours in it (needs Docker, macOS or Linux):

```sh
demo/up.sh      # then http://127.0.0.1:20790
demo/down.sh    # removes everything it made
```

**For real:**

```sh
dcx-ops-manager/tools/run.sh      # macOS, Linux
dcx-ops-manager\tools\run.cmd     # Windows
```

The first start builds the app. The page opens at http://localhost:20700 and leads through the rest: the folder of your projects,
a project, its services and logs. In words: [adding a project](dcx-ops-manager/docs/adding-a-project.md),
[adding a script](dcx-ops-manager/docs/adding-a-script.md) and the [first run checklist](dcx-ops-manager/docs/first-run.md).

Your settings are in `config/local.config.json` and `config/projects/`, both git-ignored. `config/example.config.json` and
`config/example.project.json` explain every field. Changes are picked up without a restart.

## Requirements

| | macOS | Linux | Windows |
|---|---|---|---|
| To build and run | .NET 8 SDK, Node.js 22 or newer | the same | the same |
| `ssh` | built in | OpenSSH client | the optional feature "OpenSSH Client" |
| `bash` | built in | built in | Git for Windows (Git Bash) |
| Docker | Docker Desktop, for containers | Docker | Docker Desktop |
| `mysql`, `mysqldump` | only for databases that are not in a container | the same | the same |

General / Settings shows which programs were found.

## Status

In daily use on macOS, the only system it has been tested on. Windows and Linux are written for (every script has a `.cmd` twin,
paths and tools are resolved per system) but **have not been run yet**.

## Everything it does

| | |
|---|---|
| **Projects** | Added, changed and removed on the page: services and how they start, environments, endpoints, log sources, scripts |
| **Status** | Endpoints with certificates, hosts, databases, S3, local services; checked in the background |
| **Notifications** | Telegram and Discord: something went down or came back, a certificate runs out, a backup failed, a run ended, a log alert matched |
| **SSH** | Named keys, own config and known_hosts; create, add, export; trust, install and test on the page; `sshf` and `dcx` in a terminal |
| **Logs** | Docker and files, local and remote, side by side; search, filters, older lines; alerts on matching lines |
| **Services** | State, start and stop on this PC: docker compose, a command, or your launcher script |
| **Scripts** | A form per script, the exact command and a test run; local, over ssh, or in `screen` |
| **Remote runs** | Long runs in `screen`: follow, attach, stop, answer questions, get told when they end |
| **Databases** | MySQL dump and restore, S3, scheduled backups with keep rules, test restore, locked production targets |
| **Database viewer** | Read-only: tables, rows, structure, SELECTs, compare two databases |
| **Another PC** | Export to one file (with or without keys and S3), import by file or paste, clone every project |
| **Jobs** | Live output and history of everything that ran, cleaned up daily |

## Layout

| Folder | What |
|---|---|
| `dcx-ops-web/` | Backend, ASP.NET Core on .NET 8. Serves the API and the built client |
| `dcx-ops-client/` | Browser client, React and TypeScript |
| `dcx-ops-manager/` | Documentation and scripts; begin with [introduction.md](dcx-ops-manager/introduction.md) |
| `demo/` | The demo: a made-up shop, fake servers in containers |
| `config/` | Example files, and your own config and projects |
| `.data/` | Job history and dumps (git-ignored) |
