# DCX Ops

A dev-ops tool that runs on your own PC and opens in the browser. It covers the work around your projects that a deployment
platform does not: ssh setup, live logs, starting and stopping services, running project scripts here or on a build machine, and
MySQL dumps and restores.

One local process, no account, no database, no login. It listens on 127.0.0.1 only and answers only its own page.

## Status

In early use on macOS, the only system it has been tested on. Windows and Linux are written for (every script has a `.cmd` twin,
paths and tools are resolved per system) but **have not been run yet**.

## Features

| | |
|---|---|
| **Status** | What is online: deployed endpoints with their certificates, hosts, databases, S3, local services |
| **SSH** | Named keys, a config and known_hosts of its own; your `~/.ssh` is never changed. Create, add and export keys, choose one per host; trust, install and test on the page. `dcx ssh <host>` in your terminal |
| **Projects** | Added, changed and removed on the page: services and how they start, environments, endpoints, log sources, scripts. Commands are shown before anything runs |
| **Logs** | Docker containers and log files, local and remote, live and side by side, with search and pause |
| **Services** | State, start and stop of a project's services on this PC: docker compose, any command, or a launcher script of your own |
| **Scripts** | Your project scripts with a form for their arguments, on this PC or over ssh. Made on the page: switches, dropdowns, numbers, lists and secrets (masked, given as an environment variable, never stored), with the exact command and a test run next to it |
| **Remote runs** | Long builds in a `screen` session on another machine: they go on without the app; follow, attach or stop them later, and answer a script that asks something, also for a password |
| **Database viewer** | Look into every MySQL database, local or over ssh: tables, rows, structure, your own SELECTs, and two databases compared. Read-only, enforced by the server |
| **Databases** | MySQL dump and restore, in a container or installed, local or over ssh. Checked files, a safety dump before a restore, locked production targets |
| **S3** | Dumps in any S3-compatible bucket |
| **Another PC** | Export everything to one file, import it there, and clone all projects with one button |
| **Jobs** | Live output and history of everything that ran |

A tab per project, and a General tab for what belongs to all of them. Dark mode.

## Requirements

| | macOS | Linux | Windows |
|---|---|---|---|
| To build and run | .NET 8 SDK, Node.js 22 or newer | the same | the same |
| `ssh` | built in | OpenSSH client | the optional feature "OpenSSH Client" |
| `bash` | built in | built in | Git for Windows (Git Bash) |
| Docker | Docker Desktop, for containers | Docker | Docker Desktop |
| `mysql`, `mysqldump` | only to dump or restore databases that are not in a container | the same | the same |

Remote hosts need `bash`, and depending on what you use there `docker`, `gzip` and `screen`. General / Settings shows which
programs were found.

## Quick start

1. Start it. The first start builds the app and downloads its packages:

```sh
dcx-ops-manager/tools/run.sh      # macOS, Linux
dcx-ops-manager\tools\run.cmd     # Windows
```

2. The page opens at http://localhost:20700 and leads through the rest: the folder of your projects, a project, its services and logs. No file has to be edited. In words:
   [adding a project](dcx-ops-manager/docs/adding-a-project.md), and the [first run checklist](dcx-ops-manager/docs/first-run.md) for hosts, databases and S3.

Your settings are in `config/local.config.json` and `config/projects/`, git-ignored; a project can also keep its own in its repository. They can be edited by hand:
`config/example.config.json` and `config/example.project.json` explain every field.

Changes to the config are picked up without a restart. `run.sh --help` lists options for another port, config or data folder.

## Layout

| Folder | What |
|---|---|
| `dcx-ops-web/` | Backend, ASP.NET Core on .NET 8. Serves the API and the built client |
| `dcx-ops-client/` | Browser client, React and TypeScript |
| `dcx-ops-manager/` | Documentation and scripts; begin with [introduction.md](dcx-ops-manager/introduction.md) |
| `config/` | Example files, and your own config and projects |
| `.data/` | Job history and dumps (git-ignored) |
