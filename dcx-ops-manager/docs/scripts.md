# Scripts and remote runs

Backend `Features/Scripts` and `Features/RemoteSessions`, client `features/scripts` and `features/remote-sessions`.

## What runs where

A script comes from the config: `projects[].scripts`, or `general.scripts` for the General tab. All fields:
`config/example.config.json`.

| `host` | `runner` | Runs as |
|---|---|---|
| this PC | `process` | a job (`kind: script`); ends with the app |
| this PC | `screen` | a screen session on this PC (not on Windows) |
| another | `process` | a job over ssh; cancelling it, or losing the connection, ends the script on the host |
| another | `screen` | a screen session on the host; goes on without the app, the connection and this PC |

- Folder: `workingDirectory`, else the script's own.
- `path` and `workingDirectory` are relative to the project's folder; on another host to the `projectsRoot` of that host (not to the
  project's `rootPath`, which describes this PC). Absolute paths and `~/…` work in both places.
- Program: `bash`; `python3` for `.py` (`python` on Windows). On Windows `windowsPath` wins: a `.cmd` runs directly and refuses
  arguments with `" % & | < > ^ !`; everything else goes through Git Bash.
- There is no terminal for a job, so a script that asks a question needs its `--yes` as an argument of type `fixed`.
  In a screen session it can ask: attach and answer.
- `confirm: true` asks first and shows the command.

## Arguments

| `type` | Field | Passes |
|---|---|---|
| `text` | text | `format` with `{value}` replaced; nothing when empty |
| `choice` | list | the same |
| `flag` | checkbox | `format` when on |
| `extra` | text | several arguments, split like a shell does (quotes work, nothing is expanded); `format` applies to each |
| `fixed` | none | `format`, always |

`{projectsRoot}` in `format`, `default` or `choices`, in what is typed, and in `env` values becomes the projects root of the machine the
script runs on. On another host that needs a `projectsRoot` that starts with `/`: arguments are literal, so `~` would not be expanded.

Order is the order in the config. `POST /api/scripts/preview` builds the command line on the page with the same code that runs it.

## Remote runs

Everything about a run is on its host, in `~/.dcx-ops/runs/<project>-<script>-<yyyyMMdd-HHmmss>/`; the app stores nothing and asks
the host. That is how it finds runs again after a restart.

| File | |
|---|---|
| `info` | title, project, command, start time (JSON) |
| `run.sh`, `screenrc` | what the session runs. The screenrc sets the log file: the screen of macOS (4.00.03) has no `-Logfile` |
| `env` | the script's `env` values; deleted as soon as the script starts |
| `output.log` | everything the session's terminal showed |
| `pid` | of `run.sh`, for stopping |
| `exit` / `stopped` | the exit code / stopped from the app |

- State: `exit` file, else `stopped` file, else "running" when `screen -ls` has the session, else "interrupted" (killed, or the
  host was restarted).
- The script starts through the user's login shell (`$SHELL -lic`), so it has the PATH of a normal terminal.
- Following is a tail that copies the log over ssh and ends with the script's exit code. Closing it leaves the run alone.
  After a lost connection press Reconnect.
- Stop closes the session, which signals the script (SIGHUP); what is still there gets SIGTERM, and
  4 seconds later SIGKILL.
- Attach from a terminal: the copied command, `dcx ssh <host> -t screen -r <session>`. Leave with Ctrl-A D.
- Asked for sessions by itself: only hosts that a script with `runner: screen` uses. Others on request (Remote runs, "Also look on").
- In Jobs only the start of a remote run shows (`kind: remote-start`).

The bash programs are in `SessionScripts.cs`. They go through the input of `bash -s`, so arguments and `env` values are quoted once
and never appear in a process list of ssh.

## API

| | |
|---|---|
| `POST /api/scripts/preview`, `/run` | `{ project, script, args }`; project null = General |
| `GET /api/remote-sessions?host=` | runs and other sessions; empty host = this PC |
| `POST /api/remote-sessions/follow` | `{ host, session, fromStart }`, answers a `TailInfo` |
| `POST /api/remote-sessions/stop`, `/remove` | `{ host, session }`, `{ host, sessions }` |
