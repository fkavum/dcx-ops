# Project model

What a project is made of, where it is stored, and the API that changes it. Code: `Core/Config` (types, files, checks, conversion),
`Features/Projects` (changes). Every field with a comment: `config/example.project.json`.

## Files

| File | Holds |
|---|---|
| `config/local.config.json` | this PC: projects root, hosts, MySQL targets, S3, notification channels, ssh, tools, `general` (scripts and repositories of no project), and the list of projects |
| `config/projects/<id>.json` | the definition of one project; git-ignored |
| `<folder>/dcx-ops.project.json` | the same, in a repository of the project: it travels with it |
| `config/backups/` | `local.config.<time>.json`, `project-<id>.<time>.json` (the newest 20 of each); `removed-project-<id>.<time>.json`, `before-conversion-<time>/`, `before-import-<time>/` (never deleted by the app) |

The list in the main file, in the order of the tabs:

```json
"projects": [ { "id": "my-app" }, { "id": "shop", "file": "shop/dcx-ops.project.json" } ]
```

- `file` is relative to `projectsRoot`. Without it: `config/projects/<id>.json`. The id in the main file counts, not the one in the definition.
- While `file` is not there and `config/projects/<id>.json` is, that copy is used and changed (`state: copy`). As soon as the real file exists, it counts.
- A definition that cannot be read hides its own project only. The main file must be readable for anything to work.
- A definition names hosts and MySQL targets of the main file. Another PC needs the same names; a missing one is an issue, not a failure.
- In code: read `IConfigStore.Config` (all projects filled in). Write with `IConfigStore.Edit(files => …)`, see [contracts.md](contracts.md#2-config).

## Types

C#: `Core/Config/ProjectConfig.cs`. TypeScript: `api/types.ts`. Default in brackets; without one it is null or empty.

**ProjectConfig**: `id`, `name` [the id], `description`, `rootPath` (relative to `projectsRoot`), `environments`, `services`, `modes`, `stop`, `lists`, `scripts`, `logAlerts`,
`databases` (names of `mysqlTargets`), `repos`, `sharedRepos` (folders of repositories listed elsewhere).

**EnvironmentConfig**, key `name`

| Field | |
|---|---|
| `name` | unique whatever the case. `local` always exists, also when the file does not have it |
| `kind` [`other`] | `local`, `development`, `staging`, `production`, `other`. Decides colour and warnings; the name decides nothing |
| `color` | one of `gray red pink grape violet indigo blue cyan teal green lime yellow orange`; empty: by kind (gray, blue, violet, red, grape) |
| `host` | name of a host. `"local"`, or a host of kind `local`, is this PC. Empty: not known, then no logs or scripts there. For the environment `local` always this PC |
| `description`, `deployed` [true] | `deployed: false`: endpoints are listed, not checked |
| `endpoints` | **EndpointConfig**, key `name`: `kind` [`http`] (`http`, `tcp`), `url` (http), `expectedStatus` (http; default any 2xx), `address` (tcp, `host:port`), `notify`, `certificateNotify` (https; without it, as `notify`) |

**ServiceConfig**, key `name`: a runnable part (web, client, game server). A launcher calls it by this name.

| Field | |
|---|---|
| `description`, `notify` | `notify`: messages when its state on this PC changes |
| `environments` | **ServiceEnvironmentConfig**, key `environment` (name of an environment): `container`, `ports`, `logSources`. State, start and stop use the one of `local` |
| `environments[].logSources` | **LogSourceConfig**, key `name`: `type` [`docker`] (`docker`, `file`), `container` (docker; empty: the container of the service there), `path` (file), `newestOnly` [false] |
| `start` | **ServiceStartConfig**, key `mode` (id of a mode): `kind` [`command`] (`compose`, `command`), `compose`, `command`, `readyPort`, `readySeconds` [60] |
| `stop` | **ServiceStopConfig**, null = `job`: `kind` (`job`, `composeStop`, `composeDown`, `command`), `compose` (empty: the one of its first compose start), `command`, `freePorts` [false] |

**LogAlertConfig**, key `name` ([logs-services.md](logs-services.md#alerts)): `enabled` [true], `service`, `environment`, `source` (names; empty: all; `source` only with both others), `pattern`, `ignore`, `regex` [false], `matchCase` [false],
`count` [1], `withinMinutes` [1], `cooldownMinutes` [10], `severity` [`problem`] (`problem`, `info`), `notify`.

**ComposeConfig**: `files` (relative to `workingDirectory`), `projectName`, `service` (empty: all), `envFile`, `profiles`, `build` [false], `workingDirectory` (relative to `rootPath`, the default), `env` (secret).

**CommandConfig**: `program` (a name on the PATH, or a path relative to `workingDirectory` when it holds a slash) with `args`, **or** `shell` (a line for bash); `workingDirectory`, `env` (secret).

**StartModeConfig**, key `id`: `name` [the id], `description`, `runsIn` [`process`] (`docker`: containers that go on without the app, `process`: they end with it), `start`: null, or

| `start.` | |
|---|---|
| `kind` [`script`] | `script`: runs as it is, one job for the project. `launcher`: see [below](#the-launcher-contract) |
| `script` | id of a script of this project that runs on this PC |
| `ownTerminal` [false] | offers "In my terminal": the script runs with all its arguments and opens windows itself |
| `omitArgs` | names of arguments of that script which are not in the start form, and not passed when the app runs the services |
| `launcher` | **LauncherConfig**, for `launcher` |

**ProjectStopConfig**, null = `services`: `kind` (`services`: each on its own, containers that other projects use stay; `script`; `command`), `script`, `command`, `freePorts` [false], `note` (shown when asked to stop).

**ScriptConfig**, key `id`

| Field | |
|---|---|
| `name` [the id], `description`, `group` [`Builds` for screen, else `Tools`] | `group` is the heading in the list. The order is that of the list |
| `service` | name of the service it is about; for information |
| `path`, `windowsPath`, `workingDirectory` [folder of the script] | relative to `rootPath`; on another host to its `projectsRoot` |
| `host` or `environment` | where it runs; neither: this PC. Not both. In General only `host` |
| `runner` [`process`] | `process` (a job), `screen` (goes on without the app) |
| `confirm` [false] | ask before running |
| `notifyEnd` [`off`] | for `screen`: whether "Notify me when it ends" is on at first; `off`, `on`, `onFailure`. See [scripts.md](scripts.md#notify-me-when-it-ends) |
| `env` | secret |
| `args` | **ScriptArgConfig**, key `name`, passed in this order |

**ScriptArgConfig**: `name`, `label` [name], `help`, `type` [`text`], `format` [`{value}`], `required`, `default`, `choices`, `choiceLabels`, `multiple` [false], `separator`, `min`, `max`, `variable`, `kinds`, `host`, `list`, `multiline` [false]

| `type` | `format` | |
|---|---|---|
| `text`, `extra` | must hold `{value}` | `extra` is split like a shell does, each word gets the format |
| `number` | must hold `{value}` | `.` for decimals; between `min` and `max` |
| `choice` | must hold `{value}` | `choices` must not be empty, `default` is one of them. Instead of `choices` and `choiceLabels`: `list`, the id of one of the `lists` of the project |
| `host` | must hold `{value}` | the name of one of `hosts` of the main file. `kinds`: a list of `local` and `remote`, only these; empty: both, never `git`. `default` is one of them. See [scripts.md](scripts.md#hosts-as-an-argument) |
| `hostLabel` | must hold `{value}` | no field in the form: the `label` of the machine that is chosen in another argument. `host` is the name of that argument, which is in the same script and of the type `host`; required. Left out when the machine has no label, or none is chosen. No `default`. See [scripts.md](scripts.md#the-label-of-the-chosen-host) |
| `flag` | the argument passed when on | `default` is `"true"` or `"false"` (all values are texts). "Dry run by default" is a flag with default `"true"` |
| `fixed` | always passed | no field in the form |
| `secret` | not used | `variable` is the environment variable that gets the value: a legal name, not one of the shell or this app (`PATH`, `BASH…`, `DCX_OPS_…`), and in no other secret or `env` of the script. No `default`: it is never stored. `multiline`: a text with line breaks. See [scripts.md](scripts.md#secrets) |

**ChoiceListConfig**, in `lists` of a project by its id (lowercase letters, digits, `-`): `label`, `choices`, `choiceLabels`. A dropdown for all scripts of the project, see [scripts.md](scripts.md#lists-a-dropdown-for-several-scripts):

```json
"lists": { "machine-kind": { "label": "Machine kind", "choices": ["dev", "prod"], "choiceLabels": { "dev": "Development" } } },
"scripts": [ { "id": "check", "path": "check.sh", "args": [ { "name": "kind", "type": "choice", "list": "machine-kind", "format": "--kind={value}", "default": "dev" } ] } ]
```

**NotifyConfig** (`notify`; not there: off): `enabled` [false], `channels` (names; none: all), see [notifications.md](notifications.md#settings-in-the-config).

**RepoConfig**, key `folder`: `url`, `branch`, `submodules`, see [transfer.md](transfer.md#repositories-and-set-up).

- **`format` with a space is several arguments**: `--tag {value}` is two. It is split like a shell does, so quotes keep words together: `"--note=By me: {value}"`.
  The value goes in afterwards and never splits. A format without a space is one argument, whatever is in it.
- `choiceLabels`: value to text, e.g. `{"--docker": "In Docker"}`: what the form shows when that is not what is passed.
- `multiple`, for `text`, `number` and `choice`: takes several values. `separator` `","` passes them as one argument (`--only=a,b`); without one the argument comes again for each
  (`--only=a --only=b`). In `default` and in the values of a run each is on a line of its own (`"a\nb"`).

`{projectsRoot}` in arguments, `env`, `shell`, `program`, `files` and `envFile` becomes the projects root of the machine it runs on.

### Dates in log paths

`*` and `?` may be in any part of a path, `~/` in front. `%DATE%` is today as `yyyyMMdd`, `%DATE:yyyy-MM-dd%` another order: `yyyy`, `yy`, `MM`, `dd` and
the characters `- _ .` are allowed. The date is that of the machine the log is on. All matching files are followed, with `newestOnly` the most recently
written one. New files and the next day's file are picked up either way.

### The launcher contract

A launcher is a script that can start all services, normally in terminal windows. The app calls it so that it does its preparations and
**writes one script per service instead of starting it**, then runs a copy of each as a job.

1. It is called with the arguments of the start form (without `omitArgs`) and `runArgs`. When one service is added to others that run, in a mode with `runsIn: process`:
   `addArgs` instead of `runArgs`, if there are any (e.g. without a check for free ports).
2. Exit code 0 means: the scripts are in `outputFolder` (relative to the launcher). It removes older ones itself.
3. Their names are `files` plus the launcher's own extension; `{service}` is the name of the service, `{number}` the order: `docker-{number}-{service}`.
4. In each script, the line equal to `endLine` (`windowsEndLine` for `.cmd`) and all that follows is left out, and lines that begin with one of `dropLines`. A signal handler that ends its process
   group must be dropped: the app is in that group. Without `endLine` the whole script is used.
5. A last line `docker compose … up` becomes `up -d && … logs -f`.
6. `sharedService` is started with every service and left running by Stop: what other projects use too. It need not be a service of the project.
7. `markerFiles`: when none of them is next to the script, it runs as with kind `script`.

## Ids and names

| | Rule |
|---|---|
| project `id` | `^[a-z0-9][a-z0-9-]*$` |
| service `name`, mode `id`, script `id` | `^[A-Za-z0-9][A-Za-z0-9._-]*$` |
| environment, endpoint, log source, log alert, argument `name` | any characters on one line, without `/` and `\` |
| repository `folder` | a path below the projects root |
| names in `env` | `^[A-Za-z_][A-Za-z0-9_]*$` |

Unique within their list; environments whatever the case. An empty or repeated one in a file makes the definition unusable (`state: invalid`).

**A new name is followed**: environment (services, scripts, log alerts, databases of the project), service (`scripts[].service`, log alerts), log source (log alerts), mode (`services[].start`), script (`modes`, `stop`),
argument (`omitArgs`, and `host` of an argument of the type `hostLabel`), repository folder (`sharedRepos` of every project), host (every project, also as the `default` of an argument of the type `host`, General, and MySQL targets), notification channel (every `notify`). A database that another project
with an environment of the same name lists too keeps its environment. A new **project id** renames its file in the config folder; earlier jobs and remote
runs stay under the old id. The id of one of the `lists` is **not** followed: change it in the arguments, too.

**What is in use cannot be removed** (409, `usedBy`): an environment with containers, ports or logs of a service, scripts, log alerts or databases; a service that scripts or log alerts name; a log source that a log alert names; a
mode that services start in; a script that a mode or `stop` runs; an argument whose label another one passes; a repository in `sharedRepos`; a project whose repositories others share; a host. `local` never.

## API

Below `/api`. JSON in camelCase. All answers mask secrets.

### Changing a definition

**The address is the place in the file**, each part encoded with `encodeURIComponent` (`libs%2Fshared`):

```
/api/projects/{project}/services/web/environments/prod/logSources/docker
/api/general/scripts/build/args/version
```

| Lists | Below |
|---|---|
| `environments`, `services`, `modes`, `scripts`, `logAlerts`, `repos` | a project (`scripts`, `repos` also `/api/general`) |
| `endpoints` | `environments/{name}` |
| `environments`, `start` | `services/{name}` |
| `logSources` | `services/{name}/environments/{name}` |
| `args` | `scripts/{id}` |

| Request | Body | |
|---|---|---|
| `POST {list}` | the entry | adds it at the end; its key is required |
| `PUT {list}/{key}` | fields | changes these fields; a new key renames |
| `DELETE {list}/{key}` | | |
| `PUT {list}` | `{"order": ["b", "a"]}` | every key once; of environments with `local`, also when the file does not name it. For `scripts` also `"groups": {"a": "Release", "b": null}`: new groups of some of them, in the same step |
| `POST {list}/{key}/duplicate` | `{"id": "copy", …}` | a copy right behind it; the key and what else is different |
| `PUT` / `DELETE …/stop`, `…/services/{name}/stop`, `…/modes/{id}/start` | fields | objects that are not in a list |
| `PUT /api/projects/{id}`, `PUT /api/general` | fields | of the project itself: `id`, `name`, `description`, `rootPath`, `databases`, `sharedRepos`, `lists` (replaced as a whole); of General: `rootPath` |

- **Of an object only the fields that are sent change.** `null` or `""` removes one, so the default counts. That goes for objects inside (`command`, `launcher`), too.
- **A list that is sent replaces the list** (`args`, `ports`, `choices`). Its entries go over the stored ones with the same key by the rule above: send `null` to clear a field of one.
  Do not rename entries like that: only the addresses above follow a new name. The exception is `args` of a script, which are edited together: send `"was": "old name"` with
  the new `name`, and the entry keeps its other fields and `omitArgs` follows. An argument that is left out goes from `omitArgs`, too.
- The form of a service may hold `newModes`: a list of modes that the project does not have yet. They are added in the same step, or not at all.
- `env` is replaced as a whole. A value that comes back as `********` stays as it is stored.
- `local`, and `environments/{name}` of a service for any environment of the project, can be changed without having been added.
- Unknown fields are refused in a form, and kept in the file.
- `?validateOnly=true` does everything but write.

Answer (`ProjectAnswer`):

```json
{ "saved": true, "project": { … }, "general": null, "file": { "id", "location", "file", "path", "state", "error" }, "issues": [ … ] }
```

`project` is the whole definition as in `config.projects`; for `/api/general` it is null and `general` is set.

### Errors

| Status | When |
|---|---|
| 400 | something in the form is wrong; `fields` |
| 404 | the project or the place is not there |
| 409 | the key is taken (`fields`); it is in use (`usedBy`); the order does not fit; a file cannot be read |

```json
{
  "error": "projects/shop/services/web/local: 70000 is not a port.",
  "problem": null,
  "fields": [ { "field": "environments[0].ports[1]", "where": "projects/shop/services/web/local", "message": "70000 is not a port" } ],
  "usedBy": [ "services/web", "scripts/deploy" ]
}
```

- `fields` and `usedBy` are left out when there are none. `field` is the path **inside what was sent**; `""` is all of it. `null`: the change breaks something elsewhere, `where` says what.
- `where` is empty when the form itself could not be read (wrong type, unknown field).
- `usedBy`: relative to the project for what is inside one, `projects/<id>/…` for hosts, repositories and projects.

`issues` lists what is wrong in the whole project, also from before: `{"severity", "path": "services[0].environments[1].ports[0]", "where": "services/web/local", "message"}`.
`error`: wrong in itself. `reference`: names something that is not there. `warning`: only to know. A change is refused for errors and references in the fields that
were sent, and for new ones anywhere. Old ones elsewhere do not block it.

### Projects

| Request | Body | Answer |
|---|---|---|
| `GET /api/projects` | | `[{id, name, description, file, counts, problems}]`, also the unreadable ones (`counts: null`) |
| `GET /api/projects/{id}`, `GET /api/general` | | `ProjectAnswer`, `saved: false` |
| `POST /api/projects` | `{id, name?, description?, rootPath?, file?}` | `ProjectAnswer`. Begins with the environment `local`; `rootPath` defaults to `.` |
| | `{file, useExisting: true, id?}` | takes the definition that is there, as after pulling a repository that brings one |
| `PUT /api/projects` | `{"order": […]}` | the list |
| `PUT /api/projects/{id}/file` | `{file, useExisting?, keepOld?}` | moves the definition; `file: null` is the config folder. The old file goes to the backups, unless `keepOld` (only for one in a repository) |
| `DELETE /api/projects/{id}` | `?keepFile=`, `?force=true` | the list. Only the definition goes, to the backups; one in a repository stays there unless `keepFile=false`. `force`: although others share its repositories |

`file` may be a folder: `dcx-ops.project.json` in it. The folder must exist. `validateOnly` works on all but the order.

### Trying things out

Nothing is saved, and the values need not be. All are POST. Only the test run does something.

| Request | Body | Answer |
|---|---|---|
| `/api/scripts/preview` | `{project, script?, args, draft?}` | `{commandLine, workingDirectory, problem, host, runner, fields, arguments}`. `project: null` is General; `draft`: fields of a script over the stored one, or a new one without `script`; `args`: name to text, a missing one uses its default. `host: null` is this PC. For a secret send any text, as `********`: only whether there is one counts. `arguments`: for each `{name, text, example, problem}`, what it adds with these values and with an example; `fields`: the problem at the field of the draft |
| `/api/scripts/test-run` | the same, `draft` is required | runs the draft, answers like `/api/scripts/run`. It must pass the checks of saving it (400 and 409 with `fields`) |
| `/api/services/{project}/preview` | `{mode, service?, args?, ownTerminal?}` | `{steps: [{service, commandLine, workingDirectory, note}], problem}` |
| | `{stop: true, service?, args?}` | the same for stopping; `commandLine` may be empty when only the `note` says what happens |
| | plus `project: {stop: …}`, `services: {"web": {start: […]}}`, `modes: {"docker": {…}}` | with these fields over the stored ones; an unknown service or mode counts as a new one |
| `/api/logs/test` | `{project, environment?, source, container?, lines?}` | `{ok, message, where, files, lines}`; `source` is a whole LogSourceConfig, `container` that of the service for a source without one |
| `/api/logs/containers` | `{host?}` | `{problem, containers: [{name, image, status}]}`: what can be chosen as a container. `problem` instead of an error, so that a form goes on without a list |
| `/api/status/test-endpoint` | an EndpointConfig | `{state, message, latencyMs, certificateDays, …}` as on the Status pages |

The previews are built by the code that runs, so what they show is what runs. `/api/scripts/run` takes only names and values, never a draft.

`problem` says why it cannot run like this (400s become that); an unknown project or service is a 404. A draft with a wrong field is a `problem` for a script and a 400 with `fields` for services.

Folders for a form: `GET /api/system/folders?path=&files=true` lists a folder of this PC, with `files` also what is in it. `POST /api/system/folders` `{path}` makes one, only below the projects root.

### Reading

`GET /api/config` has everything the pages show: `config.projects` (complete definitions, masked), `projectFiles` (where each is), `warnings` (all issues as text). `GET /api/config/conversion`: the
last conversion, empty when there was none.

## Conversion of an older config

Up to export version 1, everything was in one file. Such a file, or an import of one, is converted the first time it is read:

| Before | Now |
|---|---|
| a project inside `projects` | its own file; `{"id"}` stays |
| `services[].container`, `ports`, `logSources` without `host` | `services[].environments[]` of `local` |
| `logSources[].host` | the environment with the name of that host, else one that runs there, else a new one named after it |
| environments without `host` | the remote host of the same name, if there is one; `kind` from the name, this one time |
| no `local` | added. Order: by kind |
| `scripts[].role` `runDocker`, `runManual` | the modes `docker` and `source`, which run that script as it is (kind `script`). What was built in for launchers is not in the old file: fill in the [launcher](#the-launcher-contract) of a mode on the page |
| `role: stop` | `stop` |
| roles without a `group` | `Run and stop`, `Repos` |
| MySQL targets on a remote host without `environment` | the name written down |

Unknown fields stay; comments stay in the main file, those inside converted sections are only in the backup. The old file goes to
`config/backups/before-conversion-<time>/` with a `report.json` that counts what each project holds. Doing it again gives the same. When an old file is put back, it wins, and
the newer definitions go to that backup.

## For editor pages

| Use | For |
|---|---|
| `api/projects.ts`: `useProjectChange()`, `sendProjectChange`, `useProjects()`, `useRefreshConfig()` | every request of "Changing a definition", and asking again for what depends on it. `change.mutate({ project, place: ['services', 'web'], do: 'update', form })` |
| `fieldError(error, 'args[1].default')`, `otherErrors(error, shownFields)` | the `error` prop of a Mantine input; what no input shows |
| `api/projectForm.ts`: `useProjectForm({ project, place, isNew, initial, toFields, onSaved })` | the state of a form: `values`, `set`, `errorOf(path)`, `canSave`, `save()`. It is checked with `validateOnly` while it is typed, and sends only what is different, so that the rest of the file stays as it was written (`changedFields`) |
| `useCheckedRequest(request, send)` | the same check for any other request, and for previews |
| `components/SaveBar`, `FormDialog`, `useUnsavedChanges` | the last line of a form; a dialog, and a page, that ask before changes are lost |
| `features/projects/RemoveDialog` | removing: asks first what still needs it, and links there |
| `components/MoveButtons`, `SortableList` | order: up and down in a table; dragged |
| `components/LinesField`, `VariablesField` | a list of texts, one on each line; `env` with its masked values |
| `useConfig()` (`api/hooks.ts`) | the stored values: `config.projects`, `config.general`, `config.hosts`, `config.mysqlTargets` |
| `components/ConfirmDialog` | other questions. An error keeps it open and is shown, so a 409 with its users needs nothing more |
| `components/FolderField` | a folder on this PC, or a file with `files`. `relativeTo={useProjectFolder(id)}` (`features/projects/api.ts`) writes it the way paths in a project are written |
| `components/CollapsibleGroup` in `<Panel flush>` | parts of a list; the page keeps `opened` |
| `components/EnvironmentTag` | `name`, plus `projects` (ids) or `look` (`{kind, color}`, for a form that is not saved). `components/environments`: `findEnvironment`, `colorOf`, `sortEnvironments` |
| `components/ErrorNote`, `DataTable`, `EmptyState`, `Page`, `Panel` | see [contracts.md](contracts.md#8-client-building-blocks) |
| `components/TerminalPane`, `features/jobs/JobView` | output of a run, a start or an opened log |
| `components/SortableList` | entries dragged by a handle or moved with the arrow keys, also between lists of the same `scope` |
| `features/scripts/ArgField` | the input for one argument, by its type |
| `features/scripts/ArgFields` | the run form of a script: `args, values, onChange(name, value)`; `defaultValues(script)` in `features/scripts/api.ts` |
| `features/services/ArgFields` | the same for start and stop dialogs: `args, values, onChange(values)` |
| `features/mysql/TargetDialog`, `features/ssh/HostDialog` | how a form is written here: mounted per opening, one state object, a mutation, `ErrorNote`, Save and Cancel at the bottom right |

- Send only what the form edits, with `null` for what was cleared. A form that shows a whole entry sends all its fields.
- **Secrets** arrive as `********` (`""` when empty). Leave them in the form and send them back: they stay as they are. Show them as "stored; type to replace". A value that is new must be sent as text.
- Sections of the menu: a `section.ts` with an id that is not in use, see [contracts.md](contracts.md#7-add-a-client-section). Settings has routes below its URL already (`settings/import`).
