# Product review: the Machines project and the General tab

Reviewed on 2026-12-31 as a product manager and as a customer. Basis: the running app (every General page, every
section of the Machines project, all 20 script forms, one finished Validate run), the project file of Machines, its
README and `run.sh`, and the docs in this folder. Nothing was run and nothing was changed.

## The short version

**Verdict.** The engine is better than the cockpit. The safety model of the Machines scripts and the Status page are
the two best things in the product. The Scripts page hides both behind walls of text and a list of 20 near-duplicates.

**Do these five first.** Each one is explained below with its evidence.

| # | Change | Why | Rough size |
|---|---|---|---|
| 1 | Stop printing the private key into job output ([M9](#m9-a-private-key-is-in-six-job-logs)) | 6 job logs on this PC hold one today | 30 minutes in the script |
| 2 | Cut each description to one line plus sections ([M1](#m1-descriptions-are-walls-of-text)) | 5,903 words on 20 forms; the word DELETES is small grey text | 1 day in the app, 2 hours of rewriting |
| 3 | Pick the machine first, let it decide the kind ([M2](#m2-the-category-is-a-hidden-argument)) | 3 of the last 4 Validate runs were a wrong pair of machine and kind | 2 to 3 days |
| 4 | Show the result, not the exit code ([M3](#m3-red-means-nothing)) | every Validate of the dev server is red; `failed (101)` means "refused" | 1 to 2 days |
| 5 | Count "not started on this PC" apart from "offline" ([G1](#g1-14-offline-is-13-services-that-are-just-not-started)) | 13 of the 14 red "offline" are local services nobody started | half a day |

---

## Part 1: the Machines project, Scripts side

### What is good

1. **The safety model is the best part of the product.** Dry run is on by default. `apply` only adds. A typed host name
   guards every change, a typed sentence guards the reset, protected hosts cannot be reset at all, and a change of
   keys rolls itself back after 60 seconds without a second login. A customer can hand this to a junior and sleep.
2. **The command is shown before it runs.** `run.sh dev check --kind dev` under the form builds trust: nothing is hidden.
3. **The Machine dropdown comes from Hosts / SSH.** A new host shows up with no edit to any script.
4. **The output has a small fixed vocabulary** (OK, FAIL, WARN, MANUAL, EXTRA) and a "By hand:" command for most repairs.
   That is a report a person can act on.
5. **Secrets are handled properly.** Never on a command line, never in a log, the field is cleared after the run.

Also good: 28 test files, a README that states its rules, and a definition file that travels with the repository.

### What needs improvement

#### M1. Descriptions are walls of text

- The 20 descriptions hold **5,903 words, 295 on average**. The longest are 482 (DefineSshKeyFromMachine) and 472
  (resetToMinimum).
- The page draws each as one grey paragraph of about 11 px next to the title: up to 12 lines with no break.
- In resetToMinimum the word **DELETES** has the same size and colour as the rest. The most dangerous script in the
  product looks exactly like the read-only Validate.
- One paragraph ("Machine, chosen in the form, … a machine that is known to be of another kind …") is repeated in
  **13 of 20** scripts.
- The same full text is also the hover tooltip of every item in the script list.

Nobody reads this before pressing Run, which defeats its purpose: the text exists to prevent mistakes.

**Change.** Give a script a one-line `summary` and a few fixed sections, collapsed by default:

```
resetToMinimum                                                    [ DELETES DATA ]
Empties an Ubuntu server so it can be set up again. Cannot be undone.

▸ What it deletes      ▸ What it never touches      ▸ Refuses when      ▸ Before you run
```

Text that is true for every script of the project (how a machine is chosen) belongs to the project once, not to each script.

#### M2. The category is a hidden argument

The categories dev, prod, mini and local are not groups: each one fixes `--kind`. So four actions exist eight times
(Validate, Adopt, Apply, Switch ssh login for dev and for prod), and Validate exists four times under one name.

The Machine dropdown inside the category dev still offers every remote host. Evidence from today's job history, four
Validate runs within 30 seconds:

| Chosen | Category | Result | What a user sees |
|---|---|---|---|
| prod | dev | refused, exit code 101 | `failed (101)` |
| the second name of the Mac mini | dev | **ran**: Ubuntu checks against a Mac, 15 FAIL | `failed (15)` |
| dev | dev | the real answer: 3 FAIL | `failed (3)` |
| dev | prod | refused, exit code 101 | `failed (101)` |

The second row is the serious one. A host without a file in `hosts/` is believed to be whatever the category says, so
the report is wrong and nothing says so. That run also printed "marker: none", and by rule 4 of the README `adopt` believes
the kind it is given: Adopt in that category would mark that Mac as a dev server.

**Change.** Turn it around: the user picks a machine, the machine knows its kind, and the page offers the actions that
fit it. That takes one new thing in the product: **a role on a host** in Hosts / SSH (`dev`, `prod`, `mini`, `local`), and
a `host` argument that can filter by it (`"roles": ["dev"]`). 20 scripts become about 11, and a wrong pair cannot be chosen.

Related: the Mac mini has two entries in Hosts / SSH, one per network. The README has to explain that they are one
machine. One host with **two addresses** (try the first, then the second) removes that trap everywhere.

#### M3. Red means nothing

- The exit code of `check` is the number of FAIL lines, and the app prints it in the badge: `failed (3)`.
- 101 is "refused or wrong usage". `failed (101)` reads as 101 failures.
- All 7 Validate runs of the dev server in the history are red. A badge that is always red is not read any more.
- The real result is the last of 103 lines: `SUMMARY  dev check  OK=75 FAIL=3 WARN=15 MANUAL=0 EXTRA=5`.

**Change.** Let a script hand a result to the app, for example one marked last line, and show it as chips in every
list of runs: `75 OK · 3 FAIL · 15 WARN`. Give "refused" its own grey state. Keep the exit code out of the badge.

#### M4. Runs cannot be told apart

The list says `Validate` four times. Which machine? Which category? The job keeps the command line, but its title is
only the name of the script, and both lists (Recent runs, Jobs) show no argument.

**Change.** A title format on the script (`"title": "Validate · {machine}"`), or the non-secret values as small chips in
the row. Add "Run again with these values".

#### M5. The output is a grey block of 100 lines

- OK, FAIL and WARN have the same colour. The 3 FAIL lines sit in the middle of 75 OK lines.
- A "By hand:" command wraps over two lines and breaks the columns. It cannot be copied with one click.
- Opening a run from a project jumps to General / Jobs. The project tab and the script are gone; the way back is the
  browser's Back.

**Change, small:** colour the first word of a line, add the filters "FAIL", "WARN", "all", and keep a run inside its
project. **Change, large:** a result table (state, part, item, finding, copy button for the repair).

#### M6. The form makes the user do the product's work

| Today | Should be |
|---|---|
| "Type the name of the machine" is a hand-made text field in 8 scripts | part of "Ask before it runs": `"confirm": "type-host"` |
| DefineSshKey shows 4 key fields, 1 or 2 of them apply. "Leave the others empty, or the script refuses" | fields that show only for one choice: `"showWhen": { "source": "text" }` |
| Parts: "take All of them out first: both together are refused" | empty means all, or a real "all" value |
| Help under a field is 3 to 5 lines at about 10 px, in a 200 px column | one short line, the rest behind "more" |
| Only the first problem is named ("Machine is required."), Run is disabled | mark every field that is missing |
| 5 fields in one row, each with a paragraph above it | one column, or two; inputs line up |

#### M7. Names and risk

- Five naming styles in one list: `Validate all`, `GetDefinedSshKey`, `rustFS-backup`, `resetToMinimum`,
  `Back up service volumes`. Pick one: plain words, verb first.
- The category **All** reads like a filter ("all scripts"). It means "for every kind, runs on this PC". Call it "Keys and publish".
- Nothing in the list shows what a script does to the world. **Add a risk level** to a script: reads, changes, deletes.
  Show it as a mark in the list and as the colour of the Run button.

#### M8. The flows end in the terminal

- A new server is: bootstrap, apply, check, mark-live. A reset is: export, list, delete, change kind, apply, check,
  mark-live. The page shows 20 scripts in no order.
- **`bootstrap` and `mark-live` have no script on the page at all**, although three descriptions name Bootstrap. After a
  reset and "Change environment" the server stays in the state `installing`, and the page offers no way out of it.
- Validate says "3 FAIL" (three missing packages that Apply can add) but offers no step to Apply.

**Change, small:** add the two missing scripts, and a "Next: Apply (dry run)" link when a check has FAIL lines.
**Change, large:** runbooks, see [F5](#feature-suggestions).

#### M9. A private key is in six job logs

GetDefinedSshKey prints the private key "in full", by design, and the app keeps the output of every job. **6 output files
in the job history hold a private key right now**, and "Download output" offers them.

- **Now:** make the private half opt-in (`--show-private`, off by default), then remove those jobs on Settings, Job history.
- **Product:** a switch on a script, "do not keep the output".

Separately, PublishChanges commits those keys and the Dokploy exports with their passwords to a remote repository. It is
documented and the repository is private, but everything then depends on one visibility setting. Encrypting `secrets/` and
`exports/` in the repository (age, sops, git-crypt) would end that.

#### M10. Five of seven sections are empty

For Machines, Status says "Nothing in the config to check", and Services, Logs, Databases and Environments are empty
states. The project opens on the empty Status page. The project whose whole subject is the health of machines shows
nothing on the page named Status.

**Change.** Hide sections with nothing in them, or open a project on its first section that has content. Better: feed
the last Validate result of each machine into Status (see [F1](#feature-suggestions)).

#### M11. Smaller things

1. Two answers to one question. For the same address, Status says "degraded: answers 302, expected 2xx" and the smoke
   check of Validate says OK. One rule, or a link between the two.
2. "An older build drops the whole project" when it meets an unknown field type. An unknown type should break one
   script, with a message, not make a project vanish.
3. `lists` can only be edited in the file. Everything else has a page.

### Redesign: a Machines page instead of 20 scripts

```
Machines                                                    [ Validate all ]

  dev          dev server      75 OK   3 FAIL  15 WARN     checked 2 h ago    ›
  prod         prod server     81 OK   0 FAIL   4 WARN     checked 2 h ago    ›
  mini         build Mac       96 OK   0 FAIL   2 WARN     checked 2 h ago    ›
  this PC      dev MacBook     60 OK   1 FAIL   0 WARN     checked 2 h ago    ›

dev ─ dev server ─ live, protected ───────────────────────────────────────────
  [ Validate ]  [ Apply… ]  [ Switch ssh login… ]  [ Back up ▾ ]  [ More ▾ ]

  FAIL  apt-base   unzip      missing                          Apply can add it
  FAIL  apt-base   zip        missing                          Apply can add it
  WARN  system     swap       none, wanted 2 GB                [ copy command ]
  ▸ 75 OK   ▸ 5 EXTRA
```

The line of dev is today's real result; the other three are example numbers. The scripts stay as they are. The page is a
second way in: the machine first, its last result, then the actions that
fit its role and its state. Reset and change of kind sit behind "More", in red, and only for hosts that are not protected.

---

## Part 2: the General tab and the app as a whole

### What is good

1. **Status is the best page.** Counts on top, one row per project, and results in plain words: "The certificate is for
   another name. Apps and browsers refuse it." Latency, days left on the certificate and a bell per row.
2. **Hosts / SSH solves a real pain.** Its own keys, "Set up…" in one go, "Login works." in green, and `dcx ssh` for the terminal.
3. **The app explains itself.** Every empty state says what the thing is and has one button. Tools that are missing come
   with the install command.
4. **Moving to a new PC was thought through.** One projects root, export and import, repositories that clone themselves,
   "134 found, 1 missing".
5. **Careful with data.** Prod databases are protected, config files are backed up before a change, GET changes nothing.

Also good: switching the project keeps the section, and the wording is consistent everywhere.

### What needs improvement

#### G1. "14 offline" is 13 services that are just not started

The red chip on Status says **14 offline**. The table below it: 13 of them are services on this PC that nobody started
today. One is a real problem on a server. A laptop that does not run seven backends at once is normal, not an incident.

- Count "This PC" apart: a neutral "stopped", not a red "offline".
- The chip on top should count deployed things only: **1 offline, 2 degraded**.
- 16 "not configured" rows ("Not deployed yet, says the config") fill a third of the Deployed table. Fold them into one line.

#### G2. General is three things in one flat menu

Eleven items, no grouping: Projects, Status, Hosts / SSH, Logs, Databases, Scripts, Remote runs, Jobs, Background tasks,
Notifications, Settings. They are three different jobs:

| Group | Pages | Question it answers |
|---|---|---|
| Overview | Status, Activity (Jobs + Remote runs + Background tasks), Notifications | what is going on? |
| Across projects | Logs, Databases, Scripts | do one thing for any project |
| Setup | Projects, Hosts / SSH, Settings | change how the app is set up |

Three headings in the menu cost an hour and make it scannable. "General" could then be called "Overview".

#### G3. Three pages for "what ran"

Jobs, Remote runs and Background tasks each hold a part. The "1 running" badge in the header counts jobs only, so a
20-minute build in `screen` on the build Mac does not show there. Remote runs lists one host until "Also look on" is pressed.

**Change.** One Activity page with a type filter, and a header badge that counts everything that runs.

Jobs itself needs: a search box, a filter "failed", the arguments in the row ([M4](#m4-runs-cannot-be-told-apart)), and
"Run again". The Kind column says "script" in almost every row and can go.

#### G4. Settings is one scroll of nine panels

Config, Converted from an earlier version, Export / Import, Projects root, Repositories, S3, Notifications, Job
history, Tools. The table of 21 repositories sits in the middle and pushes S3, the channels and the tools more than two screens down.

- Tabs or a side list inside Settings.
- Repositories is a page of its own, or part of Projects.
- "Converted from an earlier version" is news from three days ago. Let it be dismissed.
- Notification channels are on Settings, the sent messages on Notifications. One place.

#### G5. Hosts / SSH shows the setup forever

Each host row has four buttons (Set up…, Check host key, Install key, Test). All five hosts are trusted and working, and
the buttons still fill the row. Show the state ("Login works, 2 min ago"), keep "Test", move the rest behind a menu, and
bring them back when something is wrong.

Missing on a host: a **role** and a **second address** ([M2](#m2-the-category-is-a-hidden-argument)), and "copy the ssh command".

#### G6. Small text in pale grey

Descriptions, help under fields and sub-lines are about 10 to 11 px in light grey. On Scripts that is most of the text
on the page. Raise help text to 12 or 13 px and darken the grey. This is the cheapest change in this document.

#### G7. Smaller things

1. The tab bar holds 8 projects plus General plus "+ Project". Around 12 projects it overflows. "+ Project" is used
   a few times a year and is already on General / Projects.
2. On Projects, a red "Remove…" stands next to "Settings" in every row. Move it behind the project's own Settings.
3. General / Scripts cannot use `lists`. A rule that differs between General and a project has to be remembered.

---

## Feature suggestions

Ranked by value for the effort. The sizes are guesses for someone who knows the code.

| # | Feature | What it gives | Size |
|---|---|---|---|
| F1 | **Machines as a first-class view**: a role on each host, the last check per host, actions per host | the redesign above; ends M2 and M10 | 1 week |
| F2 | **Results from scripts**: a marked summary line becomes chips; coloured lines; filters | ends M3 and half of M5; useful for every project's checks and tests | 2 days |
| F3 | **Schedules for scripts**: run one with fixed values on a schedule, message when it fails. Only for scripts that read, without secrets | Validate all every night; the Dokploy export and the storage backup weekly. Today Validate *warns* when the export is older than 14 days: a reminder for a chore the app could do | 2 to 3 days, the scheduler exists |
| F4 | **Form rules**: `showWhen`, `confirm: "type-host"`, a risk level, summary and sections | ends M1, M6, M7 | 3 days |
| F5 | **Runbooks**: an ordered list of scripts with values carried from step to step, and a state per step | "New server" and "Reset a server" become two guided flows; ends M8 | 1 week |
| F6 | **Go to anything** (Cmd+K): scripts, hosts, projects, pages | 123 scripts in 8 projects and General are too many to click to | 1 to 2 days |
| F7 | **Run titles, chips, "Run again"** | ends M4 | 1 day |
| F8 | **"Do not keep the output"** on a script | ends M9 on the product side | half a day |
| F9 | **Pinned scripts** on top of a project and on Overview | the five scripts used daily, one click away | 1 day |
| F10 | **A "needs you" block** on top of Status: real failures, certificates that end, runs that wait for input, the last failed run | one page to open in the morning | 2 days |

## Suggested order

1. **This week, about 2 days:** M9 (key in logs), G1 (offline count), G6 (text size), the two missing scripts of M8,
   names and the category "All" from M7.
2. **Next, about 1 week:** F4 (form rules and short descriptions), F2 (results), F7 (run titles).
3. **Then, about 2 weeks:** F1 (the Machines view with host roles), F3 (schedules).
4. **Later:** F5, F6, the Activity page of G3, the Settings split of G4.

## Not checked

- No script was run, so nothing here is about speed, about errors while running, or about the confirm dialog.
- Dark mode, small windows and Windows were not looked at.
- The pages of the other projects (Services, Logs, the database viewer) were only seen through General.
