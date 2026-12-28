# Adding a project

From an empty app to a project that starts, stops and shows its logs. Everything is on the page; no file has to be opened. General / Projects shows the same steps as
"Getting started" and ticks them off.

The example is a shop in `~/projects/my-shop`: a web server that runs with docker compose, and a client that runs with npm.

## 1. Projects root

General / Settings, **Projects root**: the folder that holds all your projects, here `~/projects`. Every other path is relative to it. "Add project" asks for it too when it is not
set.

## 2. The project

**+ Project** next to the tabs, or **Add project** on General / Projects.

| Step | |
|---|---|
| Name | the title of the tab. The id is made from it (`my-shop`); it is in web addresses and file names |
| Folder | picked, typed, or made with **Create the folder**. Scripts, logs and services start from here |
| Settings kept in | **the app's config folder**: only on this PC. **The project's repository**: a file `dcx-ops.project.json` next to the code, so that everybody who pulls it has the project. Can be changed later |
| Repositories | optional: **Read from existing folders…** lists the clones you have, **Add repository…** takes an address. On another PC one button then clones them |

Does the repository bring a `dcx-ops.project.json` already? **Adopt an existing definition file…** on General / Projects.

## 3. Services

A service is one part that can be started. **Add the first service**, later Services / **Edit services** / **Add service**.

1. **Name**: `web`.
2. **How it starts**: the first time, click **In Docker** or **From source**. Saved with the service, it becomes a Start button for the whole project; other services tick the same one. Then
   - **Docker compose**: the folder of the compose file, the file (found ones are offered), and the name of the service in it.
   - **A command**: a program with its arguments, one on each line (`npm`, `run`, `dev`), or a line as in a terminal (`npm install && npm run dev`), and the folder to run it in.

   **This runs** below shows the exact command line while you type.
3. **Where it runs**: the container and the ports on this PC. That is how the app sees that it runs. The container is its name in `docker ps`; after the first start it can be picked.
4. **How it stops**: usually nothing to do. Stop ends its process, or stops its container.

A message at a field says what is wrong with it; the button at the bottom can be used when nothing is. Back on Services: **Start …** shows what will run and asks.

"More" and "Advanced" can be left alone. The advanced part of a way to start is for a project that already has a script of its own which starts everything
([launcher](project-model.md#the-launcher-contract)).

## 4. Servers

Environments / **Add environment…** for each place the project is deployed to, for example `dev` and `prod`. `local` is this PC; it is always there.

- **Kind** decides the colour. Production is the red one.
- **Host** is the server. **Add a host…** makes a new one without leaving the form; before its logs can be read, it needs **Set up…** once on General / Hosts / SSH ([ssh.md](ssh.md)).
- **Add endpoint…**: an address that is checked on the Status pages. **Test** shows what it answers now.

## 5. Logs

Logs / **Edit sources** / **Add log source**: whose log it is, and where.

- **Output of a container**: empty is the container of the service there, otherwise pick one.
- **A log file**: Browse, and choose one. If its name holds a date, the form offers to follow the file of every day (`logs/web-2026-05-30.log` becomes `logs/web-%DATE:yyyy-MM-dd%.log`). The
  buttons with today's date put it in by hand; the line below shows what the path is today. `*` stands for any text.
- **Follow the newest matching file**: when several files match and only the last one matters.

**Test** says whether it is there and shows the last lines. "No file matches now" is fine before the service has run for the first time.

## 6. Scripts

A button for what you run often, with a form for its arguments: [scripts.md](scripts.md).

## Later

| | |
|---|---|
| Name, folder, repositories, where the settings are kept | the project's Settings |
| Order of the tabs | General / Projects |
| A new name for a service, an environment, a script | in its form; what refers to it follows |
| Remove something | refused while something needs it, with a list of what and links to it |
| Remove the project | its Settings, or General / Projects. No folders, repositories, containers or data are deleted; its definition goes to `config/backups/`, or stays in its repository |
