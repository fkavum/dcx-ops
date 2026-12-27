# MySQL dumps and S3

General / Databases shows every target and dump, a project's Databases tab only its own. Code: backend `Features/Mysql` and
`Features/S3`, client `features/mysql`.

## Targets

`mysqlTargets` in the config. All four combinations work the same way:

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

## Dump

`mysqldump --single-transaction --quick --triggers --routines --events --hex-blob --no-tablespaces`, utf8mb4, without GTIDs. No
`--databases`: the dump names no database and can be restored under any name.

- Stored as `.data/dumps/<target>/<database>_<yyyyMMdd_HHmmss>.sql.gz` (local time), with `<dump>.json` next to it: server version,
  sizes, sha256, charset, tables.
- Chosen tables: routines and events are left out.
- The job fails and leaves no file when any stage fails, or when the `-- Dump completed` line is missing at the end.
- A consistent snapshot needs InnoDB; MyISAM tables may change during the dump.
- Nothing deletes old dumps.

A `.sql` or `.sql.gz` copied into `.data/dumps/<any folder>/` shows up in General / Databases and can be restored.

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
  name. Only the config file can change it. The app cannot tell that a `container` and a `direct` target are the same server.
- MySQL's own databases are refused.

**Dumps that name their database** (made with `--databases`): `CREATE`, `DROP DATABASE` and `USE` lines are left out and
`ALTER DATABASE` gets the new name, so the restore stays in the chosen database, which then has the server's default charset
(tables keep theirs). Files with several databases are refused. Only statements at the start of a line are recognised: enough for
mysqldump, not a guarantee for hand-written SQL.

Views, triggers and routines keep their `DEFINER`; restoring them needs an admin user, such as root.

## S3

`s3` in the config, any S3-compatible server; set and tested on General / Settings (`PUT /api/s3`, `POST /api/s3/test`). Without `endpoint`: Amazon, by `region`. A dump has the same path below `prefix` as
below `.data/dumps`; its details are uploaded too, and the sha256 is stored with the object. Big files go up in 16 MB parts.
The app sees and deletes only `.sql` and `.sql.gz` (with their details) below `prefix`.

## API

Below `/api/mysql`. Starting something returns the `JobInfo`; kinds `mysql-dump`, `mysql-restore`, `s3-upload`, `s3-download`.

| Call | Notes |
|---|---|
| `GET targets` | config only, connects to nothing |
| `GET targets/{name}/databases`, `…/{database}/tables` | connect to the server |
| `POST dump` | `{target, database?, tables?, schemaOnly, upload}` |
| `POST restore` | `{source: local or s3, file, target, database, confirm, dumpFirst, clean}` |
| `GET dumps`, `DELETE dumps?file=` | this PC |
| `GET bucket`, `GET bucket/dumps`, `DELETE bucket/dumps?file=` | S3 |
| `POST bucket/upload`, `POST bucket/download` | `{file}` |

Jobs on the same server and database run one after the other.
