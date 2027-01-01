# Scripts and remote runs

Backend `Features/Scripts` and `Features/RemoteSessions`, client `features/scripts` and `features/remote-sessions`.

## What runs where

A script comes from `scripts` of its project, or `general.scripts` for the General tab. All fields: [project-model.md](project-model.md#types).

| Host | `runner` | Runs as |
|---|---|---|
| this PC | `process` | a job (`kind: script`); ends with the app |
| this PC | `screen` | a screen session on this PC (not on Windows) |
| another | `process` | a job over ssh; cancelling it, or losing the connection, ends the script on the host |
| another | `screen` | a screen session on the host; goes on without the app, the connection and this PC |

- The host is `host`, or that of `environment`; with neither it is this PC.
- Folder: `workingDirectory`, else the script's own.
- `path` and `workingDirectory` are relative to the project's folder; on another host to the `projectsRoot` of that host (not to the
  project's `rootPath`, which describes this PC). Absolute paths and `~/…` work in both places.
- Program: `bash`; `python3` for `.py` (`python` on Windows). On Windows `windowsPath` wins: a `.cmd` runs directly and refuses
  arguments with `" % & | < > ^ !`; everything else goes through Git Bash.
- **Questions**: a job has no terminal and an empty input. A script that asks something gets end-of-file, and normally stops or takes its default. Give it its `--yes` (or `--non-interactive`, `-y`) as an
  argument that is always passed. In a screen session it can ask: [answer below its output](#answering-a-run), or attach.
- **Dry run**: a switch that is on by default (`"default": "true"`). Together with `confirm` nothing happens by one wrong click.
- `confirm: true` asks first and shows the command.

## The editor

Scripts are added and changed on the page (step by step: [adding-a-script.md](adding-a-script.md)). Below the URL of the section: `-new`, `<id>/edit`, `-list` (an id cannot begin with `-`).

- **Left the definition, right the form as it will be**, with the command for the values in it. The definition is checked while it is typed (`?validateOnly=true`), the command comes from
  `/api/scripts/preview` with the unsaved `draft`: the same code that runs it.
- **Test run** runs the draft before it is saved, in the same way as a real run: as a job, over ssh, or in `screen`. Its title begins with "Test:". With "Ask before it runs" it asks, too.
  Remote runs lists a host by itself only when a saved script uses `screen` on it; before that use "Also look on".
- **JSON** shows the definition as text, to copy it into another project or change much at once. Stored `env` values are not in it: they must be entered again where they are not stored.
- A new argument gets its option from its name (`Dry run`: `--dry-run`). The name of a stored one can change without changing the command; modes that omit it follow.
- **Edit scripts** sorts by drag or arrow keys, also between categories. A category is the `group` of its scripts and no more: it is gone when it is empty.

Only what changed is sent, so everything else in the file stays as it was written. Client: `draft.ts` (what the form works on), `formats.ts` (the usual formats), `order.ts` (categories),
`templates.ts`.

## Arguments

Passed in the order of the list. The form shows switches below the other fields.

| On the page | `type` | Field | `format` | Entered | Passes |
|---|---|---|---|---|---|
| Switch | `flag` | checkbox | `--dry-run` | on | `--dry-run`; nothing when off |
| Text | `text` | text | `--name={value}` | `my app` | `'--name=my app'`; nothing when empty |
| | | | `--name {value}` | `my app` | `--name 'my app'`, two arguments |
| | | | `-n {value}` | `x` | `-n x` |
| | | | `{value}` | `x` | `x` |
| Number | `number` | text | as for text | `3` | refused when it is no number, or not between `min` and `max` |
| Choice | `choice` | dropdown | as for text | | the value; `choiceLabels` says what is shown instead. The values are its own, or [a list](#lists-a-dropdown-for-several-scripts) of the project |
| Host | `host` | dropdown | as for text | | the name of a host, see [below](#hosts-as-an-argument) |
| Label of the host | `hostLabel` | none | as for text | | the label of the machine chosen in an argument of the type `host`, see [below](#the-label-of-the-chosen-host) |
| Always passed | `fixed` | none | `--yes` | | `--yes` |
| Secret | `secret` | masked; with `multiline` a text area | none | | nothing on the command line: an environment variable, see [below](#secrets) |
| Extra arguments | `extra` | text | `{value}` | `-v "x y"` | `-v 'x y'`: split like a shell does, nothing is expanded; the format applies to each word |

**A space in the format separates arguments**, and quotes keep words together: `"--note=By me: {value}"` is one. What is entered never splits (except for `extra`) and is never expanded: `$HOME`,
`*` and quotes arrive in the script as they were typed.

**Several values** (`multiple`; text, number, choice): joined into one argument (`separator`: `--only=a,b`) or the argument again for each (`-f a -f b`).

`{projectsRoot}` in `format`, `default` or `choices`, in what is typed, and in `env` values becomes the projects root of the machine the
script runs on. On another host that needs a `projectsRoot` that starts with `/`: arguments are literal, so `~` would not be expanded.

### Lists: a dropdown for several scripts

A dropdown that more than one script has is defined once, in the file of the project, and named by the arguments:

```json
"lists": { "machine-kind": { "label": "Machine kind", "choices": ["dev", "prod"], "choiceLabels": { "dev": "Development" } } }

{ "name": "kind", "type": "choice", "list": "machine-kind", "format": "--kind={value}" }
```

- **The lists themselves are edited in the file** (`config/projects/<id>.json`, or `dcx-ops.project.json` in a repository); there is no page for them. The editor of a script offers them under "Choices from", as soon as the project has one.
- An argument has either `list` or `choices` and `choiceLabels`, not both. `multiple`, `default`, `format` and the rest are its own. Without a `label` it is called as the list is.
- A changed list counts everywhere at once. A `default` that it no longer has is a problem of that argument.
- A list that is not there (taken out, or under a new id, which is not followed) is listed under the broken references with the script and the argument. Such a script is refused, not started without the argument.
- Only for scripts of a project. General belongs to none, so its scripts have choices of their own.

### Hosts as an argument

The dropdown of the type `host` has the hosts of General / Hosts / SSH, in their order: this PC when it is listed there (kind `local`) and the remote ones, never git servers.
`"kinds": ["remote"]` or `["local"]` offers only these. A new host is there at once, without a change to the script. A host with a [label](ssh.md#labels) shows it beside its name, like `dev-server (prod)`; below it is its description.

- The script gets the **name** and decides what to do with it; it still runs where the script itself says. In the app's ssh config a host is called by its `sshAlias`, which is the name unless another one is set.
- Checked before every run: a name that is no host, or one of another kind, is refused.
- A `default` follows when the host is renamed, and a host that is one cannot be removed. One that is not there is listed under the broken references.

### The label of the chosen host

A script that has to know what a machine is (a test server, the live one) should not conclude that from its name. Give the machine a [label](ssh.md#labels), and pass it on:

```json
{ "name": "machine", "type": "host", "format": "--machine {value}" },
{ "name": "label", "type": "hostLabel", "host": "machine", "format": "--labeled {value}" }
```

With `dev-server` chosen, whose label is `test`, the script gets `--machine dev-server --labeled test`.

- `host` is the **name of the argument** in which the machine is chosen, not that of a machine. It is in the same script, before or after this one; the place in the list is the place on the command line.
- No field in the form; the command below the form shows what is passed. Nothing can be entered for it, so the script gets what General / Hosts / SSH says at that moment.
- **Left out altogether** when the machine has no label, or no machine is chosen. A script that needs to know treats that as "not known".
- A label that was written into the file by hand and cannot be one (with a blank, too long) is a problem: the script is refused.
- A new name of the other argument is followed. It cannot be removed while a label needs it. One that is not there, or not of the type `host`, is a problem of this argument, and the script is refused.
- When a launcher starts without the other argument (`omitArgs`), its label is left out, too.

## Secrets

An argument of the type `secret` reaches the script as the environment variable named in `variable`. Empty: the variable is not set at all, so a script can ask by itself:

```bash
if [ -n "${BUILD_PASSWORD:-}" ]; then use "$BUILD_PASSWORD"; else ask; fi
```

That works both ways: filled in before the run, or answered with "Send input" when the script asks. The value is used exactly as entered; one line, at most 10,000 bytes. More lines: [below](#several-lines).

It is sent once, with the run. The preview gets `********` instead, and the form is cleared after the run: running again asks again. It is in no project file, export, job, log or message; commands
show `BUILD_PASSWORD=********`. How it gets there:

| Runs as | Way |
|---|---|
| a job on this PC | the environment of the process |
| a job over ssh | in the bash program that goes through the input of ssh, as a variable that is not exported; only the process of the script exports it |
| in `screen` | the same up to the host. There a pipe with a name (`secrets` in the run folder, mode 600) takes it from the starter to the process of the script, and is deleted. In it each value ends with a zero byte, so it may have several lines. Not in screen's own environment, which would keep it as long as the session lives |
| starting a project | the environment of the start script, and with a launcher that of the service scripts it writes |

### Several lines

`"multiline": true` is for a private key and the like. The form has a text area and "Choose file…", which puts the text of a file into it. It is drawn as dots, like one line; a browser that cannot do that shows it.

- **It arrives as it is**, on every way of the table above: line breaks, quotes, `$`, `\` and tabs. Nothing is added or taken away at the end either: a key that was pasted without its last line break has none. A script that writes a file adds one, as ssh wants it:
  `printf '%s\n' "$DEPLOY_KEY" > "$file"` (one too many does no harm to a key). Not `echo`, which may take `\n` for a line break.
- A file is taken with the line breaks it has, also `\r\n` of Windows. As soon as the text is edited in the form, the browser makes them `\n`.
- Still at most 10,000 bytes, and text: other control characters are refused, so a binary file is, too.
- "Send input" sends one line. So a script in `screen` can ask for a password, but not for such a text.

Who can still see it: the script and whatever it starts, the same user and root of that machine (environment and memory of these processes), and anything the script itself prints.

## Remote runs

Everything about a run is on its host, in `~/.dcx-ops/runs/<project>-<script>-<yyyyMMdd-HHmmss>/`; the app stores only whose end it
shall tell, and asks the host for the rest. That is how it finds runs again after a restart.

| File | |
|---|---|
| `info` | title, project, command, start time (JSON) |
| `run.sh`, `screenrc` | what the session runs. The screenrc sets the log file: the screen of macOS (4.00.03) has no `-Logfile` |
| `env` | the script's `env` values; deleted as soon as the script starts |
| `output.log` | everything the session's terminal showed |
| `secrets` | a pipe, never a file with content; only while a run with [secrets](#secrets) starts |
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
- Ctrl-C ends the script, and the run has the exit code 130.
- Asked for sessions by itself: only hosts that a script with `runner: screen` uses. Others on request (Remote runs, "Also look on").
- In Jobs only the start of a remote run shows (`kind: remote-start`).

### Answering a run

Below the output of a run that is alive: a line of text, with or without Enter, and the keys Enter, Ctrl-C and Ctrl-D. Only for `screen`: a job has no terminal, so questions often do not even show, and
programs that ask for a password want one. On this PC, too, "Inside screen" is the way to have a script that asks.

- **Hidden** masks the box, and sends only while the terminal does not show what is typed (409 otherwise). What is typed before the question would be in the log for good. Without Hidden it is sent in any case.
- "Waiting for input?" is a guess: no output for 3 seconds, and the last line ends like a question. It switches Hidden on when the line speaks of a password.
- At most 1000 bytes: a terminal of macOS takes no longer line.
- On the host the text is in a file of a private folder in `$TMPDIR` or `/tmp` until screen has read it, normally some milliseconds; then `readreg`, `paste`, and the register is emptied. Not `stuff`: its text
  would be in the process list, and it gives `^`, `\` and `$` a meaning. When the host fails in just that moment, the file stays.

### Notify me when it ends

A switch in the run form (also for a test run), on the page of a run that is alive, and as a bell in the lists. "Only when it fails" leaves out the good ones. What it is at first is
`notifyEnd` of the script (`off`, `on`, `onFailure`), set in the editor below "Inside screen". It is for `screen` only: a job has its own switch while it runs, and ends with the app anyway.

- `RunWatcher` asks the host **once a minute** (background task `run-watch`, there only while something is watched), with no page open. All runs of a host are one question, through the
  connection that the watched logs use too (`HostLink`): one login, and its waits after a host that is off or a login that is refused.
- The list is in `.data/remote-runs/notify.json`. **A run that ended while the app was off** is told at the next start, with the time when it really ended.
- One message: script, host, project, result, how long it took, and the end of the log (3 lines, 8 when it failed), with [secrets taken out](notifications.md#send-a-notification). What the script prints of a
  `secret` argument is not known to be one: the app does not keep the value. The entry is removed before the message goes out, so there is never a second one.
- **Nothing is sent** for a run that is stopped or removed here, or that ends with 130 after Ctrl-C from here.
- **"Broke off"**: no session and no exit code. **"Is watched no more"**: its folder or its host is gone, or the host could not be asked for 7 days. The first two only after a second look.
- **"Seems to wait for input"**, once for a run with the switch fully on: nothing came for 45 seconds, and the last line is not finished and ends with `:`, `?`, `[y/N]` or the like. A guess.

The bash programs are in `SessionScripts.cs`. They go through the input of `bash -s`, so arguments and `env` values are quoted once
and never appear in a process list of ssh.

## API

| | |
|---|---|
| `POST /api/scripts/preview`, `/run` | `{ project, script, args }`; project null = General. The preview also takes a `draft`, see [project-model.md](project-model.md#trying-things-out) |
| `POST /api/scripts/test-run` | the same with a `draft`: runs what is not saved, after the checks of saving it |
| `GET /api/remote-sessions?host=` | runs and other sessions; empty host = this PC |
| `POST /api/remote-sessions/follow` | `{ host, session, fromStart }`, answers a `TailInfo` |
| `POST /api/remote-sessions/input` | `{ host, session, text, enter, hidden }` or `{ host, session, key }` with `enter`, `ctrlC`, `ctrlD`; answers nothing |
| `PUT /api/remote-sessions/notify` | `{ host, session, notify }`; 409 when it has ended. `run` and `test-run` above take a `notify`, too; without it that of the script counts |
| `POST /api/remote-sessions/stop`, `/remove` | `{ host, session }`, `{ host, sessions }` |
