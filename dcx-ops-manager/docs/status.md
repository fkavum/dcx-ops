# Status

General / Status shows everything the config knows. The Status section of a project shows its part of it in the same way, its other
sections have that in one line on top, and a dot on each project tab tells how its deployed parts are. Code: backend `Features/Status`, client `features/status`.

## States

| State | Means |
|---|---|
| online | checked, and as expected |
| degraded | it answers, but not as it should: unexpected status code, a certificate that ends in less than 14 days, a refused login, an open ssh port without a working login |
| offline | nobody can use it: no answer, HTTP 5xx, a certificate that browsers refuse, a stopped container |
| not configured | nothing to check: a placeholder in the config, `"deployed": false`, the app's ssh not set up for a remote database |
| unknown | not checked yet, or the check could not tell (e.g. a database behind a host that lets nobody in) |

## What belongs to a project

Its endpoints and services, the databases it lists, the hosts that its log sources, scripts and databases name, and S3 when it is
configured and the project has a database (its dumps go there). `StatusCatalog` decides (`StatusItem.Projects`). "Check all" on a
project's page checks these only. An environment with `"deployed": false` is listed with a note.

## What is checked

| Item | How | Gives up after |
|---|---|---|
| Endpoint, `http` | one GET, redirects not followed, certificate looked at | 4 s to connect, 6 s in all |
| Endpoint, `tcp` | connect and close | 4 s |
| Host | a login with the app's own ssh that runs `true` (a git server: its greeting). Without a key or ssh config yet: connect to the port | 4 s to connect, 10 s in all |
| Database | `SELECT 1` with the target's login, the way dumps reach it | 10 s |
| S3 | list one key below the prefix | 6 s |
| Service on this PC | the Services feature's state | |
| Docker, programs | `docker version`, and the list of General / Settings | 6 s |

- Everything is read only, and nothing is written to the app's ssh folder. The S3 test in the settings is another one: it also writes.
- A database port is never just connected to: MySQL counts that as a failed login and blocks the address after a while. For the
  same reason do not list a MySQL port as a `tcp` endpoint.
- After a refused ssh login the automatic checks leave that host alone for an hour, because servers block an address that keeps
  being refused. ↻ and "Check all" try it at once.
- Every check runs by itself in the background, so a dead host delays nothing but its own line.

## When

While a page with a status on it is visible: every 5 minutes, or 1 or 15, or paused (chosen on a Status page, the same for all, kept in
the browser). More open tabs do not mean more checks: the backend skips what is recent. What only concerns this PC is
looked at every 15 seconds. With no page open nothing is checked, and nothing is stored: after a restart all is unknown.

## Config

`environments` of a project, see `config/example.config.json`:

| Field | |
|---|---|
| `name` | `prod`, `dev`, … ; also the column title |
| `deployed` | default true. false: listed, not checked |
| `endpoints[].name`, `kind` | a label; `http` or `tcp` |
| `endpoints[].url` | for `http`. Prefer a route like `/health` over `/` |
| `endpoints[].expectedStatus` | for `http`; default any 2xx. A WebSocket route answers a plain GET with 400 |
| `endpoints[].address` | for `tcp`: `host:port` |

## API

| Call | |
|---|---|
| `GET /api/status` | the last answers; checks nothing |
| `POST /api/status/check` | `{ids?, project?, maxAgeSeconds?}`; starts the checks and returns at once, `checking` tells which run |

A new kind of check: a probe that returns a `StatusResult`, and a line in `StatusCatalog`.
