# SSH

The app has its own ssh keys, config and known_hosts. `~/.ssh` is never written, and only `known_hosts` there is read (as a hint when
trusting a host), unless you name a file or folder in it for an import or export.

## Run a command on a host (for other features)

`Features/Ssh/Contracts/ISshCommandBuilder.cs`. Inject `ISshCommandBuilder`.

```csharp
using Main.Features.Ssh.Contracts;

public interface ISshCommandBuilder
{
    bool IsLocal(string? hostName);                                    // true for null/empty and kind "local"
    ProcessSpec BuildCommand(string? hostName, string shellCommand);   // for a job, a tail or CaptureAsync
}

public static class Shell
{
    static string Quote(string value);          // one literal argument
    static string QuotePath(string path);       // the same, but a leading ~/ still means the host's home folder
    static string Join(params string[] args);   // a program with literal arguments
}
```

```csharp
ProcessSpec logs = ssh.BuildCommand(source.Host, $"docker logs -f --tail 200 {Shell.Quote(source.Container!)} 2>&1");
ProcessSpec list = ssh.BuildCommand("build-box", "screen -ls");
```

| Host | Result |
|---|---|
| this PC | `bash -c '<command>'` (Git Bash on Windows) |
| remote | `ssh -F <app config> -o BatchMode=yes <alias> 'PATH="$PATH:/opt/homebrew/bin:/usr/local/bin" bash -c '\''<command>'\'''` |
| unknown, a git server, no address/user in the config, or no ssh config or no such key yet | `ApiException` with a message for the user |

- `shellCommand` is bash text: pipes, `&&`, `$(…)`, globs and several lines work the same on both sides. The host needs `bash`.
  **You quote the values you put into it**; the builder quotes the whole for ssh.
- It returns a `ProcessSpec`, so `with { StdinText = … }` works and it can be a stage of a `ProcessPipeline`. Input and output
  pass through ssh unchanged, binary data too. For a plain local program use a `ProcessSpec` directly, without bash.
- `Env` is not sent to the remote host. A password goes through the input, never into the command:
  `IFS= read -r MYSQL_PWD; export MYSQL_PWD; exec docker exec -i -e MYSQL_PWD …` with the password as the first input line;
  what follows on the input is still there for the program.
- The builder changes nothing and connects to nothing. If this host is not trusted, does not have the key or is not reachable, ssh
  fails with exit code 255 and says why (after 10 seconds when nothing answers). Any other exit code is the command's own.
- There is no terminal, and ending the local ssh does not signal the remote command. One that is quiet
  (`docker logs -f` of an idle container) stays until it next writes something.

## Set up (General / Hosts / SSH)

1. **Add key…**, with a name of your choice: create a pair, or use one you have, as pasted text, a chosen file or a path. The public
   key may be left out; given, it must belong to the private one. The first key becomes the default.
2. **Add host…** / Edit…: address, port, user and which key it uses. The ssh config is written again after every change.
3. Per host, **Set up…** does steps 4 to 6 in order and stops where it needs you. Done steps are recognized, so it can be repeated. Other pages link
   to it with `/general/hosts?setup=<host>` (and `?edit=<host>` to its form).
4. **Trust host key** asks whether this is the right server, and says first what the app can tell itself, see [below](#is-this-the-right-server). Only what you
   confirm is trusted; there is no automatic trust.
5. **Install key**: logs in once with this PC's own ssh and adds the public key to `authorized_keys`. If that is not possible,
   the dialog has a command for a password login and one to run on the server. For GitHub it shows the key and where it goes.
6. **Test**: logs in with the host's key.

When something fails, the message says what it means and names the next step (`SshFailure`, see [status.md](status.md#why-it-does-not-work)). The most common one, "does not have the
app's public key yet": the server is fine, **Install key** is missing; on GitHub the key is pasted on the website.

### Is this the right server?

A server's key proves which machine it is. The app compares what the server shows with this PC's own `~/.ssh/known_hosts` (`PcKnownHosts`; only read): by address, by
`[address]:port`, by the IP addresses of the name, hashed or not, and then whether the same key is there under any other name. The first of these places that has a key decides.

| The dialog says | When | |
|---|---|---|
| Yes: this PC already knows this server | the same key | Trust is the default. Only the keys that this PC confirms are stored: a scan does not prove the others |
| Careful: this does not match the server this PC knows | another key | Cancel is the default |
| This PC has not seen this server before | nothing known | normal for a first connection; shows the command that prints the fingerprint on the server |
| Careful: this server used to show another key | the app trusted another one | Cancel is the default |
| Nothing has changed | the app trusts it already | |

Per key: copy the public key, **Export…** (copies the files, unchanged, to a folder; the private one readable only by you), and under More
make default, rename, delete. Hosts follow a rename. A key that a host uses cannot be deleted. A host that is used in the config
cannot be removed; the message lists where; renaming a host changes those places too (also the default of a script's argument of the type `host`).

### Labels

A host may have a **label** (`label` in `hosts`): a word of your own for what this machine is, for example `test` or `prod`. Letters, digits, `.`, `_`, `-`, at most 32 characters; empty: none.

- Set it in **Add host…** / Edit…; for this PC (an entry of the kind `local`, listed below the servers) with **Label…**, its only setting here.
- It is shown in the list of hosts, and beside the name wherever a machine is chosen: `dev-server (prod)`. What is stored stays the name.
- A script can get it, see [scripts.md](scripts.md#the-label-of-the-chosen-host): so it can work by what a machine is, and the machine can be called anything.
- The app itself does nothing with it, and the ssh config does not have it. It stays when the host is renamed, and goes along to [another computer](transfer.md).

`PUT /api/ssh/hosts/{name}/label` `{ label }` changes it alone, of any host. In `POST /api/ssh/hosts` and `PUT /api/ssh/hosts/{name}` it is a field like the others: without it the host has none.

The files are in `ssh.dir` (default `~/.dcx-ops/ssh`, or what `DCX_OPS_SSH` says when the app starts; `ssh.dir` in the config wins): `config`, `known_hosts`, and `<name>` and `<name>.pub` per key. Names: letters,
digits, `_`, `-`. A pair put there by hand shows up as well; so does `id_dcx_ops`, the only key of earlier versions.
`config` is written from `hosts` in the app config; after editing `hosts` by hand, the page offers "Update ssh config". Do not edit
it by hand.

- Every host has exactly one `IdentityFile`: `hosts[].key`, else the default. Hosts that are not in the config get the default key.
  With no key at all it is `none`, so that ssh does not fall back to `~/.ssh`.
- The default is `ssh.defaultKey`; when that is empty `id_dcx_ops` if it exists, else the only key there is.
- A key with a passphrase is refused: the app runs ssh in the background, where nobody can type it.

## In a terminal: `sshf`

General / Hosts / SSH, **Terminal alias**: **Set alias** makes `sshf` short for `ssh -F <app config>`, with everything after it passed on
(`sshf my-server`, `sshf my-server hostname`, `sshf -t my-server screen -r x`); on request also `scpf` and `sftpf`. The web app does not have to run. The
dialog shows every line and file before it is written, and before it is removed. Name and shells can be chosen.

| Shell | Written to |
|---|---|
| zsh | `.zshrc` in the home folder, or in `ZDOTDIR` |
| bash, Git Bash | `~/.bashrc`, and the login file (first of `.bash_profile`, `.bash_login`, `.profile`; else a new `.bash_profile`) unless that loads `.bashrc` |
| fish | its own file, `~/.config/fish/conf.d/dcx-ops.fish` |
| PowerShell 5 and 7 | `profile.ps1` of each (`$PROFILE.CurrentUserAllHosts`), as a function: a PowerShell alias cannot have arguments |
| cmd.exe | `%LOCALAPPDATA%\Microsoft\WindowsApps\sshf.cmd`; Windows has that folder on the user's PATH, so the PATH is not changed |

- The alias is one block between two marker lines. Nothing outside it changes; removing it gives the file back byte for byte. A file (or
  folder) made for it is deleted again when nothing else is in it. Links are followed. Before its first change a file is copied to
  `.data/shell-backup/`; that copy stays.
- There is no stored state: the page reads the files. When `ssh.dir` changes it says "not up to date", and **Update** corrects it.
- A name that is already an alias, a function or a program is refused. Looked at: the startup files, files they load by a plain path, and the
  PATH. What a plugin manager defines is not seen.
- When the execution policy does not let profiles run (the default of Windows PowerShell 5), no profile is written: PowerShell would show an
  error at every start. It finds `sshf.cmd` instead.
- PowerShell itself changes some arguments of a function: write `-J 'a,b'` with quotes, and `'--'` too.
- WSL is another PC in this respect: not covered.
- Code: `Features/Ssh/Alias`. Tests use `IShellEnvironmentReader` to work in a home folder of their own.

## In a terminal: `dcx`

`dcx-ops-manager/tools/dcx` (`dcx.cmd` on Windows); the Hosts page shows how to install it. The web app does not have to run.

| Command | Does |
|---|---|
| `dcx ssh <host> [command]` | `ssh -F <app config> …` |
| `dcx scp <from> <to>` | the same for scp |
| `dcx git <arguments>` | git with the app's keys, for remotes like `git@github.com-me:owner/repo.git` |
| `dcx git-setup` | prints the `git config core.sshCommand` line that makes plain git in one repository do that |
| `dcx hosts` | lists the hosts |

`DCX_SSH_DIR` tells it the folder when `ssh.dir` is not the default.

## Not covered

- Servers running Windows: installing the key and running commands need `sh` and `bash` there.
- `ssh.dir` inside `~/.ssh` is refused.
