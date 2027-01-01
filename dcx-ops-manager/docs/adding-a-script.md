# Adding a script

From a shell script with options to a form, without opening a config file. Reference: [scripts.md](scripts.md).

The example, `my-app/tools/publish.sh`:

```
publish.sh --version V [--channel beta|stable] [--kind dev|prod] [--only NAME,NAME] [--machine NAME] [--labeled WORD] [--retries N] [--dry-run] [--yes]
```

## 1. Begin

Open the project, **Scripts**, **New script** (or General / Scripts for one that belongs to no project). Fill in the form, or click one of the templates and change it. "A copied definition"
takes the JSON of a script of another project.

- **Name**: "Publish". The id follows; it is part of links and of the names of runs.
- **Category**: the heading in the list. Type a new one or choose one.
- **Description**: what it does, in a few short sentences. Line breaks are shown, so a longer one can be a short list.

## 2. Say where it runs

| Runs on | How | |
|---|---|---|
| This PC | As a job of this app | ends when the app does |
| a host, or the host of an environment | Over ssh | the output is shown here; ends with the connection or the app |
| any of them | Inside screen | goes on without the app and the connection. For long builds |

**Script file**: on this PC, choose it with **Browse…**; it is relative to the folder of the project. On another host, type it: it is relative to the *projects root of that host* (General / Hosts / SSH).

Inside `screen` the log of a run stays on the host, in `~/.dcx-ops/runs/<project>-<script>-<date>-<time>/`. General / Remote runs finds it again, also after a restart. `screen` must be installed there.

## 3. Add the arguments

**Add an argument**, choose what it is, and give it a name. The option is made from the name; check "Written on the command line as" and the sample below it.

| Option | Type | Settings |
|---|---|---|
| `--version V` | Text | written as `--version value`; required; help "e.g. 1.2.0" |
| `--channel` | Choice | `beta` shown as "Testers", `stable` shown as "Everybody"; default `beta` |
| `--kind` | Choice | several scripts have the same dropdown: define it once under `lists` in the file of the project, then choose it at "Choices from". See [scripts.md](scripts.md#lists-a-dropdown-for-several-scripts) |
| `--only` | Choice | the names; "Takes several values", joined by a comma |
| `--machine NAME` | Host | the hosts of General / Hosts / SSH by themselves; "Only remote ones" leaves out this PC |
| `--labeled WORD` | Label of the host | no field: what the chosen machine is, by the label it has in General / Hosts / SSH ("Label of the machine chosen in": `machine`). For a script that is careful on one kind of machine, whatever it is called. Left out for a machine without a label |
| `--retries N` | Number | at least 0, at most 10; default 3 |
| `--dry-run` | Switch | on by default. There is a button for it under Safety |
| `--yes` | Always passed | no field |
| `$PUBLISH_TOKEN` | Secret | a masked field, given as an environment variable. Never stored: every run asks for it |
| `$DEPLOY_KEY` | Secret | "Several lines": a larger field that also reads a file, for a private key |

`--name=value` is one argument and `--name value` two: take what the script reads. For anything unusual type the format yourself; `{value}` stands for what is entered.

Drag an argument by its handle to change the order.

## 4. Make it safe

- **Ask before it runs** shows the command and waits for a click.
- A **dry run that is on by default** makes the first click harmless.
- A script that asks questions gets no answer as a job. Find its option for that (`--yes`, `-y`, `--non-interactive`) and add it as "Always passed".
- One that needs an answer runs **Inside screen**: it waits, and "Send input" below the output answers it.
- For a long one **Inside screen**, switch "Notify me when it ends" on there: then every run begins with it.
- For a password, let the script use a variable when it is set and ask when it is not, and add a **Secret** for that variable. Then it can be filled in before the run or answered during it.
  See [scripts.md](scripts.md#secrets).

## 5. Try it

On the right is the form as it will be. Enter values, with spaces and quotes too, and look at the command: that is what runs. **Test run** really runs it, before anything is saved, and shows the
output below. Then **Add script**.

## Later

- **Edit** next to the name of a script changes it. **Edit scripts** sorts, copies, moves and removes, and renames categories.
- A script that starts or stops the project cannot be removed until the mode is changed; the message says which.
- Working directory, environment variables and another file for Windows are under **More** in the editor.
