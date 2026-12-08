# Testing Intrusion for XProtect

For developers testing the plugin before it goes further. It covers what to set up, what to run, what
to measure and what to collect. Numbers given as budgets are what the build was tuned to; a run that
misses one is a finding, not a failure of the test.

## What is under test

| Part | Where it runs | What it does |
|---|---|---|
| Event Server plugin | XProtect Event Server | One automation connection per Bosch panel (Mode 2 over TLS); keeps history, reports and settings; serves the Smart Client tab |
| XProtect Access integration | XProtect Event Server (`acplugin.def`, same DLL) | Panels, areas, points, doors, outputs and keypads as access control units: live state pictures on the Smart Map, commands, events, cardholders |
| Intrusion tab | Smart Client | Workspace, Activity, Reports |
| Permissions | Management Client, Roles > Intrusion | Arm and Disarm, Bypass Points, Control Outputs, Control Doors, Configure |

Nothing appears under Devices in the Management Client: panels are added under **Access Control**.

## Environments

- **Functional**: one XProtect 2026 R1 server (Management Server, Event Server, Recording Server), one Smart
  Client, one real Bosch B/G panel with an automation passcode, an XProtect Access base license and one door
  license per door.
- **Scale**: a separate XProtect server (never the production one) and the panel simulator
  (`tools/XpIntrusion.Simulator`) on another machine, able to open a few hundred TCP ports. Five Smart Clients
  on separate machines or VMs.

## Build and install

```
.\build.ps1                 # builds, runs the tests, stages artifacts\plugin\XpIntrusion
.\build.ps1 -Installer      # also builds artifacts\installer\IntrusionCentral-Setup-<version>.exe
```

Install the staged folder as `C:\Program Files\Milestone\MIPPlugins\XpIntrusion` on the Event Server and on
each Smart Client and Management Client, then restart the Event Server. `tools\check-plugin.ps1 -XProtectFolder
<XProtect program folder>` checks that every type and method resolves against that installation.

Adding panels (Management Client > Access Control > create an access control system integration >
**Intrusion Panels**):
- one panel per integration: Panel Name, Address, Port, Automation Passcode;
- many panels per integration: enter any one of them on the wizard's first page, then, in the integration's
  properties, fill **More Panels** with `Name=address[:port]; Name=address[:port]; ...` (they share the Automation
  Passcode; a panel listed twice is taken once).

Accept the configuration the wizard reads (it waits up to 90 s for new panels to connect and be read).

## Automated tests

- `dotnet test tests\XpIntrusion.Core.Tests` (also run by `build.ps1`): model, protocol parts, links, reports,
  XProtect Access model, and benchmark tests with generous time budgets.
- Simulator end-to-end tests: the real driver against simulated panels (sign-in, full read, live changes,
  commands, programming read, log names).
- `tools\XpIntrusion.Bench`: prints the timing table for 100/300/600 synthetic panels (see below).
- Before installing an Access Control change, validate its configuration with Milestone's own
  `ACConfiguration.CreateACConfiguration` (a duplicate element id is refused only at the wizard otherwise).

## The panel simulator

`tools/XpIntrusion.Simulator` plays any number of Bosch B9512G panels, one TLS port each, answering every command
the driver sends and announcing changes. Full usage: run it with `--help`. The commands used
in this plan:

```powershell
$sim = '.\tools\XpIntrusion.Simulator\bin\Release\net10.0\XpIntrusion.Simulator.exe'

# For a test XProtect server: 300 panels on this machine, reachable from the Event Server.
& $sim --panels 300 --base-port 17700 --bind 0.0.0.0 --changes-per-minute 6 --seed 1 --panel-list panels.txt --list-address <this machine>
#   Open TCP 17700-17999 in the firewall. In the Management Client add ONE Access Control integration
#   (Intrusion Panels) with the first simulated panel's address and passcode simulator1, then paste panels.txt
#   into its More Panels property.

# Without XProtect: our own driver against 300 panels at real-panel speed, with timing figures.
& $sim --panels 300 --drive --reply-delay 50 --handshake-delay 10000 --run-for 120 --no-console

# Scenarios (one command a line, "wait <seconds>"): an alarm night; every panel in alarm then all dropped.
& $sim --scenario tools\XpIntrusion.Simulator\scenarios\alarm-night.txt
& $sim --panels 300 --scenario tools\XpIntrusion.Simulator\scenarios\storm.txt --handshake-delay 10000
```

Console commands while it runs: `alarm 12 1 5`, `fault`, `restore`, `trouble`, `arm 12 2 instant`, `disarm`,
`card`, `keypad 12 2 off`, `ac 12 fail`, `battery 12 low`, `drop 12`, `status 12`, `stats`; `*` is every panel.
Always note the `--seed` and scenario in a bug report: the same seed repeats the same run.

Measured on the development PC with `--drive` (driver only, no XProtect): 300 panels with 8 areas, 100 points,
4 doors, 4 keypads, 50 users each, 30 changes a second in all: all online in 10–14 s; a change reaches the
driver in 15 ms median (140 ms at a real panel's reply speed). The simulator does not mimic entry delays, fire
or gas, service bypass, walk test, wireless, older protocol versions, or a passcode lockout; anything new in the
driver still needs a real panel.

## Scale ladder

Run each step with the simulator, five Smart Clients signed in, and changes at the default rate. Record the
results table at the end of this document for each step.

| Step | Panels | Points (approx.) | Units in Access Control |
|---|---|---|---|
| 1 | 1 | 104 | 121 |
| 2 | 50 | 5,200 | 6,050 |
| 3 | 100 | 10,400 | 12,100 |
| 4 | 300 | 31,200 | 36,300 |
| 5 | 600 | 62,400 | 72,600 |

Measure at each step:
- Smart Client sign-in time (from pressing Connect to the main window), with and without the plugin.
- Time until the Intrusion tab's Workspace lists every panel; time until a change on a panel shows there.
- Time until a Smart Map unit's picture changes after the simulator changes it (target: under 2 s).
- Event Server CPU and memory, handle count, threads; network traffic to each Smart Client.
- Management Client: time for the wizard to read and accept the configuration.

Do steps 4 and 5 twice: once with one integration holding every panel (Panels list), once with one
integration per panel. This decides which way large sites should be set up.

## Event storms

At 300 panels, raise the simulator's change rate to 10, 50 and 200 changes per second across all panels, for
10 minutes each.
- No events lost: the simulator's count of changes sent equals the events recorded in
  `%ProgramData%\XpIntrusion\events` for that window.
- Smart Map pictures and the Workspace keep up (no growing delay).
- Alarms: the built-in Point Alarm alarms (no alarm definition needed) appear in the Alarm Manager at the
  rate the simulator sends them, with their cameras; the unit shows XProtect's alarm ring; units in alarm
  pulse red. Note the Event Server's CPU with responses on, and with every line of `responses.txt` set to
  `alarm none, record 0`.
- Recording: cameras linked to busy points start once and stay recording while changes keep coming, then
  stop 30 s (2 min after an alarm) after the last one.

## History, search and reports

The Event Server keeps every event in `%ProgramData%\XpIntrusion\events\events-yyyyMMdd.jsonl` (one file per
UTC day, 90 days), as before. Beside them, in `events\index`, each day has an index (`.idx`, `.names`) and,
once the day is over, a rollup (`.rollup`) for reports. They are made by the Event Server and can be deleted
at any time: they are made again from the day files (in the background at start-up, or when first needed).

- `tools\XpIntrusion.Bench --history 300 --days 90` makes 90 days for 300 synthetic panels (about 19 million
  events, 4 GB) in a folder of its own and measures writing, start-up, searches and every range of reports.
  The numbers it printed for this build are in the table below; compare yours.
- `XPI_HISTORY_PANELS=300` and `XPI_HISTORY_DAYS=7` (environment) run the benchmark test
  `HistoryScaleTests.Writing_searching_and_reporting_keep_up_with_a_large_site` at that size.
- On a test Event Server, copy a large `events` folder from the bench into `%ProgramData%\XpIntrusion\events`
  (with the Event Server stopped) to see the Activity page and Reports against a long, full history.

Check on the scale server, at 300 and 600 panels:
- Activity page: Last 24 Hours / 7 Days with each filter and with words typed; Custom Range over 30 and 90
  days. Each answers in under a second and says how many match in all; new events appear at once.
- Reports: every report over 7, 30 and 90 days, all panels and one panel, in under 2 seconds.
- Upgrade: start the new version on an Event Server that already has weeks of history. The log says
  "History indexed: N day(s)" when the background indexing is done; searches and reports work before that,
  only slower for days not yet indexed.
- Event Server memory stays flat over a day of events (the open day's index grows: about 11 MB a day at 300
  panels).

Measured on a developer laptop (.NET Framework 4.8, SSD). "Before" is the version without indexes, measured
with 3 days of history and scaled to 90 where it says so.

| What (300 panels, 90 days, 19 M events) | Before | Now |
|---|---|---|
| Start-up: newest 2,000 events | 1.4 s (reads all of today's file) | 36 ms |
| Search: one panel's alarms, last 24 hours | 1–2 s the first time, then 64 ms | 3 ms |
| Search: everything, last 24 hours | the same | 15 ms |
| Search: a word, last 7 days | about 8 s the first time | 0.3 s |
| Search: one panel, last 30 days | about 35 s the first time | 0.8 s |
| Report over 7 days (reads 14 days, to compare) | about 16 s the first time, then 1.5 s | 15–60 ms |
| Report over 90 days | about 105 s (scaled) | 0.09–0.55 s |
| Memory for reports and searches | 23 MB for each day read, kept (over 2 GB for 90 days) | 30 MB in all |
| Writing, a few events at a time | 7,300 a second | 3,600 a second (300 panels make 2.4) |
| Upgrade: one day without an index | – | 2.2 s for a 44 MB day, in the background |

## Soak

300 panels for 72 hours at a realistic rate (about 1 change per panel per minute). Watch for steady growth in
Event Server memory, handles or threads; log and history file sizes; the time of 90-day reports at the end;
and that every panel is still Online.

## Failure cases

- A panel unplugged for 5 minutes and plugged back in: shows Offline (Access Control "Not Connected"), comes
  back by itself, no duplicate events.
- Event Server restarted under load: every panel reconnects; clients recover by themselves.
- Wrong passcode: the panel is not retried with it; the wizard and the log say so.
- A slow panel (TLS handshake near 10 s): connects; others are not held up.
- All of a panel's automation connections in use: says so; retries later.
- A Smart Client whose sign-in token expires: the tab says it is out of date and to sign in again.
- An administrator adds areas or points on a panel: they appear in Access Control after "refresh
  configuration" in the Management Client, and in the Intrusion tab at once.

## Functional checks on a real panel

- Arm, disarm, bypass and unbypass from the Workspace, from a Smart Map right-click, and from a rule
  (access control command). Refused commands say why ("Area 2 is already disarmed.").
- Names: actions from XProtect carry the operator's name; actions at a keypad carry the panel user's name
  (arming with an exit delay is named when the delay ends).
- Clear Alarm Memory after an alarm and disarm (not yet verified on a real panel).
- Cameras: set with Settings… in the Workspace; the Activity page plays the recording of an event's cameras.
- Built-in responses (`%ProgramData%\XpIntrusion\responses.txt` on the Event Server, written the first time):
  - A point alarm raises a High alarm in the Alarm Manager with the point's cameras (else its area's, else
    the panel's), its source is the Access Control unit, and the Smart Map marks that unit.
  - Troubles and Panel Offline raise Medium alarms; restores and Panel Online raise none.
  - Any point, area, door or output change makes its cameras record for 30 s (2 min for an alarm), on
    cameras whose recording rule would not record otherwise.
  - Editing a line (for example `PointBypassed = alarm low, record 0`) takes effect on the next event, without
    a restart; a line that is not understood is logged and left at its default.
- Device types: Settings… > Device Type changes the picture on the Smart Map and in the Workspace.
- Permissions: a role without Arm and Disarm is refused (Smart Client and Event Server); a role with only
  Configure can open Settings….
- Cardholders: the panel's users are searchable in the Access Control view; an event done at a keypad names
  the cardholder.

## What to collect

- `%ProgramData%\XpIntrusion\logs\EventServer.log` (Event Server) and `%LocalAppData%\XpIntrusion\logs\SmartClient.log`.
- XProtect's `MIP.log` from the Event Server and Management Client, and the Event Server's
  `logs\AccessControl` folder.
- The simulator's counters.
- The results table:

| Date | Step | Setup (one / per-panel) | Sign-in (s) | Tab complete (s) | Map update (s) | ES CPU % | ES memory (MB) | Notes |
|---|---|---|---|---|---|---|---|---|
| | | | | | | | | |

## Known limits

- XProtect fixes a unit's right-click menu when its configuration is accepted, so it does not change with the
  unit's state; commands that do not apply are refused with a reason.
- New areas or points appear in Access Control only after an administrator refreshes the configuration.
- The Access Control tab lists doors only; other units are on the Smart Map, in alarms and in rules.
- Permissions granted on the old Intrusion Panels items (before this version) do not carry over.
- Bosch's Mode 2 document is confidential; the simulator mirrors what the driver already does and must not
  include text from it. Distribution beyond the licensee's own sites needs Bosch's approval.
