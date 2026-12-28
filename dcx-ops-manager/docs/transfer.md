# Moving to another PC

Export / Import on General / Settings, and "Set up", which clones the projects. Backend `Features/Transfer` and `Features/Repos`,
client `features/transfer` and `features/repos`.

## A new computer

1. On the old PC: General / Settings, **Export…**. Take the file with you, or **Copy JSON** and need no file at all. It contains the keys and passwords.
2. On the new one: install git, the .NET 8 SDK and Node.js (see the [README](../../README.md#requirements)), clone DCX Ops, and run
   `dcx-ops-manager/tools/run.sh` (Windows: `run.cmd`).
3. General / Settings, **Import…**: choose the file or paste the text, choose the projects root of this PC, look at what changes, **Import**.
4. On the page that follows: **Set up all missing**. Then see to what "Left to do" lists, e.g. programs that are not installed.

Nothing has to be edited afterwards: the projects' scripts, logs and services are relative to the projects root.

## The export file

One JSON file, plain text, readable only by you when the app writes it.

| Field | Holds |
|---|---|
| `format`, `version` | `dcx-ops-export`, `2`, or `3` when something was left out. A newer version than the app knows is refused. Version 1, with the projects inside `config`, is still imported |
| `exportedAt`, `appVersion`, `source` | when, by what, and from where: `os`, `osDescription`, `computer`, `projectsRoot` |
| `config` | the main config file with its real passwords; fields this version does not know too, comments not |
| `projects` | `id` and `definition` of every project, also of those in a repository |
| `ssh.keys`, `ssh.defaultKey` | `name`, `privateKey`, `publicKey` of every key of the app; the default in effect |
| `ssh.knownHosts` | the trusted host keys |
| `ssh.alias` | `name`, `withCopy`, `shells` of the terminal alias; null without one |
| `omitted` | what was left out: `sshKeys`, `s3`, `notifications`; only then |
| `empty` | `s3` and `notifications` when that PC had none, so that they are not taken for left out |

### Leaving parts out

| Switch in the dialog | Not in the file | Stays in it |
|---|---|---|
| Without SSH keys | `ssh.keys`: every private and public key | hosts with the names of the keys they use, `ssh.defaultKey` (a name), trusted host keys (public keys of the servers), the alias |
| Without S3 settings | the whole `config.s3` | dumps are never in an export |
| Without notification settings | the whole `config.notifications`: channels with their tokens | every `notify`, with the names of the channels it chose; mutes and the list of sent messages are never in an export |

It applies to the written file, the download and Copy / Show JSON alike. When another value of the config or of a project holds one of these keys or tokens, e.g. the
environment of a script that uploads, that value becomes `CHANGE_ME` and the dialog lists the place. Not looked for elsewhere: endpoint,
region, bucket and prefix, which are ordinary words and addresses, and S3 keys shorter than 8 characters.

The ssh config is not in it: it follows from the hosts. The dialog lists what may not fit another PC, mainly absolute paths.

Written to a folder on this PC, downloaded by the browser, copied (**Copy JSON**) or shown to copy by hand (**Show JSON**): the content is the same.

## Import

Three ways to hand the export over; what follows is the same for all:

| | |
|---|---|
| Choose or drop a file | from the PC the browser runs on |
| Paste the text | the whole JSON, from the first `{` to the last `}` |
| Path | a file on the PC where DCX Ops runs |

Windows line ends, a byte order mark and spaces around the text do no harm: the line breaks of the keys are written as `\n` inside the JSON. A
damaged or cut off text is refused with its line and column, never with what stands there. The limit is 20 million characters for a text and 20 MB for a
path (`ImportService.MaxLength`, the same number in `ImportSourcePanel.tsx`); the request itself may have 50 MB, because quotes and line breaks double in it.

### A file without keys, S3 or notifications

Left out, missing and `null` are the same: that part of this PC is not touched. It is the exception to "replaced as a whole".

| Not in the file | On this PC |
|---|---|
| `ssh.keys` | its keys, its `ssh` section (folder, default key) and its trusted host keys stay; trusted keys of hosts it does not know are added. "Keep" and the folder for the keys are not asked for then |
| `ssh.knownHosts` | its trusted host keys stay |
| `config.s3` | its S3 settings stay |
| `config.notifications` | its channels stay; so also with a file from before there were any |

Hosts are imported in any case. One whose key is not here is listed under "Left to do", on Hosts / SSH its key "does not exist", and the status says so; the ssh config
is valid meanwhile. Add a key with that name, or choose another one for the host. On a PC without any key the default key of the
other one is not taken over: the first key added becomes the default.

**On a server without a screen:** DCX Ops answers only on `localhost` of its own machine. Open the page through a tunnel,
`ssh -L 20700:127.0.0.1:20700 <server>`, then http://localhost:20700, and paste.

The preview changes nothing. The import runs these steps, and stops at one that fails:

1. **Backup** of the config file, the definitions and the whole ssh folder to `config/backups/before-import-<time>/`. These are never deleted by the app.
2. **Projects root**: created when you allow it.
3. **Config**: replaced as a whole, with the definitions in the config folder. One that belongs to a repository is written there as a copy, which is used until the
   repository is on this PC; a repository that is here already keeps its own version.
4. **Keys**: written with LF line ends and private access rights. A key with the same name is replaced; one that only this PC has is
   removed, unless you tick "Keep".
5. **Trusted host keys**, 6. **ssh config**, 7. **Terminal alias**: in the shells it was in; coming from another system, in the ones used here.

Every step first looks whether it is done already, so after a failure: correct the cause and **Import again**.

What is made to fit this PC:

| | |
|---|---|
| Projects root | what this PC has, else the same place below the home folder |
| `ssh.dir` | as exported when it starts with `~`; an absolute one becomes this PC's |
| Backup schedules | arrive **switched off**, and "Left to do" names them; one that is on here already for the very same target stays on |
| `tools` | a program path is taken over only when it exists here; this PC's own entries stay |
| `\` in relative paths | becomes `/` on macOS and Linux (`windowsPath` stays) |
| Other absolute paths | stay, and are listed to be checked |

## Repositories and "Set up"

`repos` of a project or of `general` lists `folder` (relative to `projectsRoot`), `url`, `branch`, `submodules`. A repository is listed
once; other projects that need it name its folder in `sharedRepos`, and setting up such a project brings it too.

- **Read from existing folders…** fills the lists from the clones under the projects root, three folders deep. Branch: the one in the config; else the
  one checked out when it is `main`, `master`, `dev` or `develop`; else the server's default. Repositories without `origin` and second
  working copies (git worktree) cannot be listed.
- **Set up** is there for one repository, for one project (on its own tab, while something is missing) and for all. One job each, three at a time.
- A folder is `missing` when it does not exist or is empty. Anything else that is not a clone of that `url` is reported and never touched.
- The clone is made in `.<name>.dcx-ops-part` next to the final folder and renamed when all is done, submodules included. A failed or cancelled
  one leaves nothing.
- Addresses over ssh use the app's ssh config and key. `git@<address>:…` of a host of kind `git` goes through its alias, so that its key is used.
  With two such hosts for one address (two accounts) write the alias into the `url` yourself.
- The clone and its submodules keep `core.sshCommand` and those `url.….insteadOf` rules in their own git config: plain `git pull` works there. After
  moving `ssh.dir`, set `core.sshCommand` again (`dcx git-setup` prints it).
- Before the first job it is checked that the host has a key and is trusted.
