# Status

General / Status shows everything the config knows. The Status section of a project shows its part of it in the same way, its other
sections have that in one line on top, and a dot on each project tab tells how its deployed parts are. Code: backend `Features/Status`, client `features/status`.

## States

| State | Means |
|---|---|
| online | checked, and as expected |
| degraded | it answers, but not as it should: unexpected status code, a certificate that ends in less than 14 days, a refused login, an open ssh port without a working login, a database that is not there or whose host lets nobody in |
| offline | nobody can use it: no answer, HTTP 5xx, a certificate that browsers refuse, a stopped container, one of a Docker that does not run, a database on a host that does not answer |
| not configured | nothing to check: a placeholder in the config, `"deployed": false`, the app's ssh not set up for a remote database, a missing program |
| unknown | not checked yet, or the check could not tell |

A bell on each line says whether you are told when it goes down; one click switches it on. What is told and when: [notifications.md](notifications.md#messages-about-the-status). A link with
`?item=<id>` shows the line of one item.

## Why it does not work

For hosts and databases the result also has a `problem` (`Core/Common/EProblem.cs`), always the first layer that fails: the config, the way to the
host (offline, no ssh login yet, not trusted, key changed, key refused), Docker, the container, MySQL, its login, the database. The texts come from
`SshFailure` and `TargetFailure`; the ssh tests, the viewer and the dump dialogs use the same ones, and `ApiException.Problem` brings it to the client with an
error.

`StatusReason` shows it: the message, a link to where it is solved (`nextStep`), and **What does this mean?** (`explanations`, both in
`features/status/problems.ts`). A new problem needs an entry in all three: the enum, its twin in `api/client.ts`, and `problems.ts`.

The Databases pages show the state of each target from here, see [mysql.md](mysql.md#state).

## What belongs to a project

Its endpoints and services, the databases it lists, the hosts of its log sources, scripts and databases, and S3 when it is
configured and the project has a database (its dumps go there). `StatusCatalog` decides (`StatusItem.Projects`). "Check all" on a
project's page checks these only. An environment with `"deployed": false` is listed with a note.

## What is checked

| Item | How | Gives up after |
|---|---|---|
| Endpoint, `http` | one GET, redirects not followed, certificate looked at | 4 s to connect, 6 s in all |
| Endpoint, `tcp` | connect and close | 4 s |
| Host | a login with the app's own ssh that runs `true` (a git server: its greeting). Without a key or ssh config yet: connect to the port | 4 s to connect, 10 s in all |
| Database | the config; for a remote one the host as above; then one query with the target's login that also gives the version and whether the database is there, the way dumps reach it. Without the MySQL client tools on this PC, the viewer's way | 8 s after the host |
| S3 | list one key below the prefix | 6 s |
| Service on this PC | the Services feature's state | |
| Docker, programs | `docker version`, and the list of General / Settings | 6 s |

- Everything is read only, and nothing is written to the app's ssh folder. The S3 test in the settings is another one: it also writes.
- A database port is never just connected to: MySQL counts that as a failed login and blocks the address after a while. For the
  same reason do not list a MySQL port as a `tcp` endpoint.
- After a refused ssh login the automatic checks leave that host alone for an hour, because servers block an address that keeps
  being refused. ↻ and "Check all" try it at once, and so does the app after a set-up or a test of that host.
- Checks of one host that start together are one login, so ten databases behind a host that refuses the app do not get it blocked.
- Every check runs by itself in the background, so a dead host delays nothing but its own line.

## When

By the app itself, whether or not a page is open: every 5 minutes, or 1 or 15, or paused. That is one setting for the whole app, chosen on a Status page
(`statusChecks.schedule` in the config takes any schedule, see [notifications.md](notifications.md#schedules)); the page says when the next round is. One round at the start of the app, one when the checks are switched on
again, and one 20 seconds after the PC wakes up. It is the task `status-checks` on General / Background tasks.

An open page adds what costs nothing: what concerns this PC every 15 seconds, and at once what was never checked, e.g. a database that was just added. ↻ and "Check all" check at any time, also while paused.

The pages show the results since the start of the app. What other features hear about changes, and what is remembered across restarts: [notifications.md](notifications.md#status-events).

## Config

`environments` of a project, see [project-model.md](project-model.md#types). Edited on the page Environments of the project; **Test** there makes the same check as here:

| Field | |
|---|---|
| `name` | also the column title |
| `deployed` | default true. false: listed, not checked |
| `endpoints[].name`, `kind` | a label; `http` or `tcp` |
| `endpoints[].url` | for `http`. Prefer a route like `/health` over `/` |
| `endpoints[].expectedStatus` | for `http`; default any 2xx. A WebSocket route answers a plain GET with 400 |
| `endpoints[].address` | for `tcp`: `host:port` |

## API

| Call | |
|---|---|
| `GET /api/status` | the last answers; checks nothing |
| `POST /api/status/test-endpoint` | an endpoint as in the config, saved or not; answers when it is checked |
| `POST /api/status/check` | `{ids?, project?, maxAgeSeconds?, fromPage?}`; starts the checks and returns at once, `checking` tells which run |
| `GET`, `PUT /api/status/rounds` | the checks in the background; `{schedule?, paused?}` |

A new kind of check: a probe that returns a `StatusResult`, and a line in `StatusCatalog`.
