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
3. Per host, **Trust host key**: shows the fingerprints, and whether this PC's own known_hosts has the same key. Only what you
   confirm is trusted; there is no automatic trust.
4. **Install key**: logs in once with this PC's own ssh and adds the public key to `authorized_keys`. If that is not possible,
   the dialog has a command for a password login and one to run on the server. For GitHub it shows the key and where it goes.
5. **Test**: logs in with the host's key.

Per key: copy the public key, **Export…** (copies the files, unchanged, to a folder; the private one readable only by you), and under More
make default, rename, delete. Hosts follow a rename. A key that a host uses cannot be deleted. A host that is used in the config
cannot be removed; the message lists where; renaming a host changes those places too.

The files are in `ssh.dir` (default `~/.dcx-ops/ssh`): `config`, `known_hosts`, and `<name>` and `<name>.pub` per key. Names: letters,
digits, `_`, `-`. A pair put there by hand shows up as well; so does `id_dcx_ops`, the only key of earlier versions.
`config` is written from `hosts` in the app config; after editing `hosts` by hand, the page offers "Update ssh config". Do not edit
it by hand.

- Every host has exactly one `IdentityFile`: `hosts[].key`, else the default. Hosts that are not in the config get the default key.
  With no key at all it is `none`, so that ssh does not fall back to `~/.ssh`.
- The default is `ssh.defaultKey`; when that is empty `id_dcx_ops` if it exists, else the only key there is.
- A key with a passphrase is refused: the app runs ssh in the background, where nobody can type it.

## In a terminal: `sshf`

General / Hosts / SSH, **Terminal alias**: **Set alias** makes `sshf` short for `ssh -F <app config>`, with everything after it passed on
(`sshf mini`, `sshf mini hostname`, `sshf -t mini screen -r x`); on request also `scpf` and `sftpf`. The web app does not have to run. The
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
