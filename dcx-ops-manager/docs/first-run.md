# First run on a PC

What the app cannot do for you. Everything is in the browser page unless it says terminal.

**Have DCX Ops on another PC already?** Export there, import here: [transfer.md](transfer.md). It replaces steps 1 and 3 to 8.

1. **Config.** Copy `config/example.config.json` to `config/local.config.json` and fill it in. General / Settings lists every value that
   is still `CHANGE_ME`. Check by hand, because the app cannot:
   - scripts with a `host`: their `path` is relative to the `projectsRoot` **of that host**
   - `"protected": true` on every production database
2. **Start.** `dcx-ops-manager/tools/run.sh` (Windows: `run.cmd`).
3. **Projects root.** General / Settings: the folder that holds your projects. The table below it shows what was found there; a missing
   log folder is normal until the service has run once. Repositories below it: **Read from existing folders…** lists the clones you have, for
   another PC; **Set up all missing** clones the ones in the config (needs steps 5 to 7).
4. **S3**, if you want dumps in a bucket: same page. Fill in, **Test connection**, Save. The bucket must exist.
5. **Key.** General / Hosts / SSH, **Add key…**: create a pair, or paste, choose or point to one you have (without a passphrase). It goes to
   `~/.dcx-ops/ssh` under the name you give; `~/.ssh` is not changed.
6. **Hosts.** Same page: **Add host…** or Edit… for address, port, user, key and the projects root there. Then for every server **Set up…**: it asks whether this is the right server (and says
   whether this PC already knows it), installs the app's key, and tests. It must end with "is set up". Installing uses the login this PC already has; without one, the dialog
   shows a command to paste.
7. **GitHub.** **Set up…** too: it shows the public key and the page to add it to. Repositories use the alias:
   `git@<sshAlias>:owner/repo.git`.
8. **`sshf` in the terminal.** Same page, Terminal alias, **Set alias**. Open a new terminal, then `sshf <host>`. For git with the app's keys also `dcx`: run the "Install once" command from the bottom of the same page, then `dcx hosts` and `dcx ssh <host>`.
9. **Databases.** Databases, a line "is deployed to dev, but its database there is not listed" has **Add it…**. The page shows the state of every target;
   a line below one that does not work says why and links to where that is solved. A remote one needs its host to be set up (step 6).
10. **Remote builds.** The host needs `screen` and `bash`. Before a real build, prove the way there with something harmless: add this
   to a project's `scripts` and run it.

   ```json
   { "id": "screen-check", "name": "Screen check", "host": "build-box", "runner": "screen", "path": "~/screen-check.sh" }
   ```

   with `~/screen-check.sh` on the host: `for i in 1 2 3 4 5; do date; sleep 5; done`. The log must run live, still be there after
   DCX Ops was restarted meanwhile, and end with `[exit code 0]`. Then remove both.
11. **iOS builds on a Mac.** Over ssh the keychain is locked, so signing asks for its password. The question appears in the
   log, but it can only be answered in the session: "Copy command to attach", paste into a terminal, type the password, leave with
   Ctrl-A D. The build goes on.
12. **First dump.** Databases, Dump… of a small local database, then restore it under a **new** name. The page of the restore has **Compare with…**. Do this once before you need it.
