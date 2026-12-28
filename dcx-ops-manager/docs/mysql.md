# MySQL: viewer, dumps, S3

General / Databases shows every target and dump, a project's Databases tab only its own. Code: backend `Features/Mysql` (the viewer
in `Viewer/`) and `Features/S3`, client `features/mysql` (`viewer/`).

## Targets

`mysqlTargets` in the config. **Add target…**, and More / Edit… and Remove… per target, change them on the page:

- **Projects** are the ones that name the target in their `databases`; the form changes that list. Renaming follows there. Dumps stay where they
  are.
- **Environment** (`environment`) is the name of an environment of its projects, and the group it is shown in. Empty: `local` on this PC, else the one that runs on the
  host, else the name of the host. It follows when that environment is renamed.
- **Server name** (`server`) is the first folder of its dumps, see [Dump](#dump). Give the local, dev and prod target of one server the same.
  Empty: the container without `-container` and `-mysql`, else the address, or the host when that is `127.0.0.1`.
- An untouched password stays as it is; the page never gets the stored one.
- **Test** uses the values of the form, saved or not, and only reads. It tries the viewer's way and that of the dumps, which differ.
- **Protected** locks restoring, nothing else.
- Removing takes the target out of the config. The database and its dumps stay.
- A project that is deployed somewhere (`environments`) but has no target there gets a line that says so.

All four combinations work the same way. What runs for a dump:

| Mode | Host | What runs |
|---|---|---|
| `container` | this PC | `docker exec <container> mysqldump …` |
| `container` | remote | the same command there, over ssh |
| `direct` | this PC | `mysqldump --host=<address> --port=<port> …`; needs the MySQL client tools on this PC |
| `direct` | remote | the same command there; needs the client tools on that host |

- `database` is only the default: the dialogs offer every database of the server.
- A remote dump is zipped on the host and streamed; nothing is written there. The remote host needs `bash` and `gzip`.
- The password goes into `MYSQL_PWD`: through the environment here, as the first line of the input over ssh. It is in no command
  line, job file or output.
- `direct` ignores `my.cnf` (`--no-defaults`) and always uses TCP. TLS options cannot be configured.

### State

Every target shows what the [Status](status.md) feature found (the pages have no check of their own): state, time, age, and when it does not work the reason,
a link to where it is solved and **What does this mean?**. ↻ checks one, **Check all** the listed ones, a group's bar says how many are online. Opening the page checks what is
older than the interval of the Status pages, and at once what did not work the last time.

- A target that is known not to work has Browse, Dump and Restore disabled. **Try anyway** enables them for this target until the page is left. Not checked, or a check
  that could not tell, disables nothing.
- A missing database disables nothing either: the others can be browsed, and a restore creates it.
- The lists in Compare and Restore show the state of each target. A target that is down can be chosen; the reason then stands there, and nothing connects before
  **Try anyway**.
- The viewer runs the check next to its first connection and shows whichever reason comes first, after about 5 seconds at most when a host is silent.

## Viewer

**Browse** on a target: its databases, tables, views, triggers, routines and events; rows with paging, sorting and filters; structure
with `SHOW CREATE`; an SQL tab with history (kept in the browser, per target) and CSV or JSON export. Nothing here is a job.

- A click on a value shows all of it, with buttons to copy it or the row; a click on the row number shows the row.
- *NULL* and *empty* are marked; the text `NULL` is not. Numbers arrive as text, so no digit is lost. Binary values are shown as `0x…`, and can be
  filtered like that.
- The Data tab gets at most 16,000 characters of a value, the SQL tab 1,000,000. It says when a value is cut; an export then has the cut one.
- CSV: NULL is an empty field, an empty string is `""`.

**Compare…** puts the tables of two databases next to each other: estimates at once, `COUNT(*)` with **Count rows**, `CHECKSUM TABLE` with
**Compare content**. After a restore, its page has a button that opens this with the database the dump came from. Checksums read every row on
both sides. Equal means equal rows. Different can also come from another MySQL version or row format. Views are only counted;
routines, triggers and indexes are not compared.

### How it connects

A .NET driver (MySqlConnector) in the app, not the `mysql` program: only the protocol tells NULL from `"NULL"` and keeps types and bytes.

| Mode | Host | The driver's way to the server |
|---|---|---|
| `direct` | this PC | straight to `address:port`; no MySQL client needed |
| `container` | this PC | through `docker exec -i <container> bash`, which connects to port 3306 in the container |
| `direct` | remote | through `ssh`, where `bash` connects to `address:port` |
| `container` | remote | through `ssh`, then `docker exec` |

- `MysqlBridge` gives the driver a port on 127.0.0.1 that takes one connection and is closed then. No published port and no ssh forwarding is
  needed. The other side needs `bash` and `dd`; the official MySQL images have both.
- The password goes from the app to the server inside the protocol. No program sees it.
- In a container the login comes from `127.0.0.1`, for a dump from the socket. A user that only exists for `localhost` can therefore be
  refused here although dumps work.
- A connection is kept for a minute after its last use, up to four per server. The first one costs the start of docker or ssh.

### Read-only

Three things, each on its own:

1. **The server refuses.** Every request runs in `START TRANSACTION READ ONLY`, on a connection that was reset before. MySQL answers any
   INSERT, UPDATE, DELETE, DDL, GRANT, LOCK TABLES or `FOR UPDATE` with error 1792, also from inside a function or `EXPLAIN ANALYZE`. The app
   asks the session whether it is read-only and runs nothing when it is not.
2. **Only reading statements are sent.** `SqlGuard` reads the statement like MySQL does (strings, names, comments) and lets one SELECT, WITH …
   SELECT, SHOW, DESCRIBE or EXPLAIN through. This stops what a read-only transaction does *not* refuse: `SET GLOBAL`, `FLUSH`, `RESET`,
   `KILL`, `INTO OUTFILE`, a `CALL` that commits first. `/*! … */`, `GET_LOCK` and hints that lift the time limit are refused too. A column that is called
   like a keyword needs `` `backticks` ``.
3. **Limits.** `databaseViewer` in the config: rows, and a time after which the query is stopped on the server. Leaving the page or **Stop** ends it
   there as well.

What this cannot cover: a function that is already in the database and does something other than writing to tables (a UDF, `SET GLOBAL` in a stored
function) runs when it is selected. And a reading query can still be heavy until its time is up. For a hard guarantee use a login that has only `SELECT`.

MySQL 5.7.20 and newer; tested with 8.0. Not MariaDB, which has other names for the limits.

## Dump

`mysqldump --single-transaction --quick --triggers --routines --events --hex-blob --no-tablespaces`, utf8mb4, without GTIDs. No
`--databases`: the dump names no database and can be restored under any name.

- Named `mysql/<server>/<database>/<database>_<environment>_<yyyyMMdd_HHmmss>Z.sql.gz` (UTC), below `.data/dumps` on this PC and in the bucket
  alike: `mysql/shop/orders/orders_prod_20261231_225900Z.sql.gz`. Local, dev and prod dumps of a database lie next to each other.
  `MysqlNames.DumpName` is the only place that knows this.
- `<dump>.json` next to it has the full origin (target, server, environment, where that was) and server version, sizes, sha256, charset, tables.
- Chosen tables: routines and events are left out.
- The job fails and leaves no file when any stage fails, or when the `-- Dump completed` line is missing at the end.
- A consistent snapshot needs InnoDB; MyISAM tables may change during the dump.
- Nothing deletes old dumps.

A `.sql` or `.sql.gz` copied into `.data/dumps/<any folder>/` shows up in General / Databases and can be restored. So do dumps of earlier versions
(`<target>/<database>_<local time>.sql.gz`): they are not moved. Only what is in `mysql/<server>/<database>/` can go to S3.

## Restore

Any dump into any target and database name. In this order; a failure before step 5 has changed nothing:

1. From S3: download, compare the checksum. The file stays on this PC.
2. Read the whole file: gzip intact, end marker there, checksum as in the details.
3. Check the lock again and look at the destination.
4. Save the destination as a dump, when it is not empty (can be switched off).
5. Create the database if needed, with the charset of the dump. "Drop the whole database first" drops it before that.
6. Load. `mysql` stops at the first error; the destination is then partly restored, and the message names the dump of step 4.

Without "Drop the whole database first", tables that are not in the dump stay.

**Guards**, all checked in the backend:

- The database name must be typed.
- `"protected": true` locks the target for every database name, and also locks the same server and database under another target's
  name. Only the target's own settings can change it. The app cannot tell that a `container` and a `direct` target are the same server.
- MySQL's own databases are refused.

**Dumps that name their database** (made with `--databases`): `CREATE`, `DROP DATABASE` and `USE` lines are left out and
`ALTER DATABASE` gets the new name, so the restore stays in the chosen database, which then has the server's default charset
(tables keep theirs). Files with several databases are refused. Only statements at the start of a line are recognised: enough for
mysqldump, not a guarantee for hand-written SQL.

Views, triggers and routines keep their `DEFINER`; restoring them needs an admin user, such as root.

## S3

`s3` in the config, any S3-compatible server; set and tested on General / Settings (`PUT /api/s3`, `POST /api/s3/test`). Without `endpoint`: Amazon, by `region`. Big files go up in 16 MB parts;
the details are uploaded too, and the sha256 is stored with the object.

- The key is the dump's name: `mysql/<server>/<database>/<file>`. The bucket can be used for other things: the dumps feature lists, reads, writes and
  deletes only `.sql` and `.sql.gz` (with their details) in `mysql/<server>/<database>/`. That is not a setting.
- `prefix` is an optional folder in front of `mysql/`, normally empty. Another feature that stores something takes a folder of its own.
- Objects below the former default prefix `mysql-dumps/` are not looked at.
- The connection test writes and deletes `tmp/dcx-ops-connection-test-<id>`.

## API

Below `/api/mysql`. Starting something returns the `JobInfo`; kinds `mysql-dump`, `mysql-restore`, `s3-upload`, `s3-download`.

| Call | Notes |
|---|---|
| `GET targets` | config only, connects to nothing |
| `POST targets`, `PUT targets/{name}`, `DELETE targets/{name}` | change the config |
| `POST targets/test` | `{original?, form}`: tries it, saves nothing |
| `GET viewer/{target}`, `…/objects?database=`, `…/structure?database=&table=`, `…/routine?database=&kind=&name=` | the viewer |
| `POST viewer/{target}/rows`, `…/count`, `…/checksum`, `…/sql` | reading too; POST because of what they carry |
| `GET targets/{name}/databases`, `…/{database}/tables` | connect to the server |
| `POST dump` | `{target, database?, tables?, schemaOnly, upload}` |
| `POST restore` | `{source: local or s3, file, target, database, confirm, dumpFirst, clean}` |
| `GET dumps`, `DELETE dumps?file=` | this PC |
| `GET bucket`, `GET bucket/dumps`, `DELETE bucket/dumps?file=` | S3 |
| `POST bucket/upload`, `POST bucket/download` | `{file}` |

Jobs on the same server and database run one after the other.
