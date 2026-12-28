# Demo

DCX Ops with a made-up shop, to try it or to take pictures of it: nothing in it is real, and it does not touch your own instance.

```bash
demo/up.sh      # about a minute; then http://127.0.0.1:20790
demo/down.sh    # stops it and removes everything it made
```

Needs Docker, the .NET 8 SDK, Node.js 22 and OpenSSH, on macOS or Linux; about 2 GB of memory and the ports 20790 to 20799.

| | |
|---|---|
| **Acme Shop** | web, api, worker, mysql and cache, in local, dev and prod; 21 scripts, 3 databases, scheduled backups, log alerts |
| **Acme Blog** | a small second project |
| Hosts `build-mac`, `dev`, `prod` | containers with sshd and `screen` on 127.0.0.1 |
| S3 | a MinIO container with the bucket `acme-backups` |

- **Build the iOS app** (Acme Shop / Scripts) runs in `screen` on `build-mac` for two minutes. Without a keychain password in the form it asks for one: answer anything below its output. `wrong` makes it fail.
- **Rebuild the search index** asks a yes or no question. **End-to-end tests** always fail, and `search` on dev is down, so that there is something red.
- The scripts print what a real one would, and change nothing. Exceptions: *Start everything* starts the containers, *Sales report* asks the database.
- The notification channel is switched off and its token is invented. Nothing is sent.

What it makes is in `demo/.state` (git-ignored), in Docker under names that begin with `dcxdemo-`, and the link `/tmp/dcxdemo`, which keeps your home folder out of the pages. The app
has a home folder of its own, and a `docker` (`box/docker`) that sees only the containers of the demo. `dev` and `prod` get the Docker socket of this PC for that: do not open their ports
to a network.

Changes made in the demo last until `down.sh`. Its config is made from `config/`.
