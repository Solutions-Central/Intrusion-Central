# Intrusion Central for XProtect

> **Beta.** Intrusion Central for XProtect is in beta until more sites have used it. Releases are published as
> pre-releases, and the version carries a beta label (1.0.0-beta.2). Try it on a test system first, and report
> what you find.

Intrusion Central for XProtect brings intrusion panels into Milestone XProtect. Panels, areas, points, doors,
outputs and keypads become XProtect Access units: they show their state on the Smart Map, take commands from a
right-click, raise events for rules and alarms, and have their own tab in the Smart Client. The panel driver in
this release is for Bosch B and G Series panels, reached over their automation interface.

The setup also installs [Alarm Tools for XProtect](https://github.com/Solutions-Central/Alarm-Tools-for-XProtect),
which adds Send To, Hide, Panel and Area columns and filters to the Smart Client's Alarm Manager.

## What it does

- **XProtect Access integration.** Each panel is an access control system integration. Its areas, points,
  doors, outputs and keypads are units with their own pictures (points by device type: window, door contact,
  motion, glass break and more). On the Smart Map a unit's icon follows its state: open, trouble, bypassed,
  armed, and alarm in pulsing red. Right-click commands: arm and disarm areas, bypass and unbypass points, door
  and output commands, silence bells, reset sensors. Every command is checked against the operator's
  permissions and recorded under the operator's name.
- **Events and alarms.** Every change on a panel is recorded and raised on its unit as an XProtect Access event
  (point alarm, trouble, faulted, restored, bypassed; area armed and disarmed; panel online and offline; door,
  output and device events). When a panel comes online, Intrusion Central for XProtect creates three alarm
  definitions for it: Alarm (point alarms, High), Trouble (device, door, panel and point troubles and the panel
  going offline, Medium) and Warning (bypassed points, Low). An alarm is closed only when the panel reports the
  condition over.
- **Intrusion tab in the Smart Client.** Workspace (panels, areas, points, doors and outputs, with their
  actions), Activity (every event, searchable, with the recordings of its cameras and XProtect's timeline) and
  Reports.
- **View items.** Intrusion Workspace, Intrusion Activity and Point Video, a cell that shows the cameras of
  chosen points when they open, close, go into alarm or are bypassed.
- **Management Client.** Rules and Events › Intrusion Events: which motion detectors raise Faulted events, and
  one recording rule per event type (Point Alarm and Point Faulted are on by default). Roles › Intrusion: Arm and
  Disarm, Bypass Points, Control Outputs, Control Doors, Configure.
- **Cardholders.** The panel's users appear as XProtect Access cardholders (read only), so a keypad or card
  event names the person.

## Requirements

- Milestone XProtect 2026 R1 or later, with an XProtect Access base license. Only door units take a door
  license.
- A panel with its automation interface turned on and an automation passcode set (TCP port 7700 by default,
  TLS 1.2).
- Windows on every XProtect machine the setup is run on.

## Install

Run `IntrusionCentral-Setup-<release>.exe` (for example `IntrusionCentral-Setup-1.0.0-beta.2.exe`) as an administrator on the Event Server and on every PC that runs the
Smart Client or the Management Client. It says what it found and what it will do before it does anything. It
asks for open XProtect clients to be closed and never closes them itself, and restarts the Event Server only
when you agree to it. The same file upgrades, repairs and uninstalls (it is listed in Installed Apps).

Unattended use: `/quiet`, `/dry-run`, `/uninstall`, `/restart-event-server`, `/log <file>`; `/?` lists every
option and exit code.

Then, in the Management Client:

1. **Access Control › Create access control system integration › Intrusion Panels.** Enter the panel's name,
   address, port and automation passcode, and accept the configuration it reads. One integration per panel.
2. **Access Control › the integration › Access Control Events.** Check the Event Category column: Point Alarm
   is Alarm; Device, Door, Panel and Point Trouble and Panel Offline are Trouble; Point Bypassed is Warning.
   XProtect's alarm definitions are triggered by these categories. Once this tab has been saved, XProtect keeps
   what it shows rather than the plugin's defaults.
3. New areas or points on a panel appear after an administrator refreshes the integration's configuration.

The passcode is stored encrypted on the Event Server and is never logged.

Logs: `%ProgramData%\XpIntrusion\logs\EventServer.log` on the Event Server, and
`%LocalAppData%\XpIntrusion\logs\SmartClient.log` or `ManagementClient.log` on a client.

## Build from source

Needs Windows and the .NET 10 SDK. The plugin targets .NET Framework 4.8, which XProtect runs on. Milestone's
assemblies come from Milestone's NuGet packages at build time and are never shipped with the plugin.

```powershell
.\build.ps1              # build, run the tests, stage the plugin in artifacts\plugin\XpIntrusion
.\build.ps1 -Installer   # also build artifacts\installer\IntrusionCentral-Setup-<release>.exe with Alarm Tools inside
.\deploy-local.ps1       # copy the staged plugin into this PC's XProtect plugin folder (development)
```

`docs/TESTING.md` describes the test plan and the panel simulator in `tools/XpIntrusion.Simulator`.

| Folder | What it is |
|---|---|
| `src/XpIntrusion.Core` | Panels, events, history, reports and the link between the Event Server and its clients. No XProtect or screen code. |
| `src/XpIntrusion.Drivers.Bosch` | The panel driver. |
| `src/XpIntrusion.Ui` | The screens (WPF), with no XProtect dependency. |
| `src/XpIntrusion.Plugin` | The XProtect plugin: Event Server service, XProtect Access integration, Management Client pages, Smart Client tab and view items. |
| `installer/XpIntrusion.Setup` | The setup. |
| `tests/XpIntrusion.Core.Tests` | Automated tests, including the driver against simulated panels. |
| `tools` | Preview of the screens, panel simulator, probe and load bench for development. |

## Notes

Intrusion Central for XProtect is an independent product. It is not made, endorsed or certified by Bosch or Milestone
Systems, and nothing here claims that it is approved for or compatible with any particular panel. Bosch and
Milestone XProtect are trademarks of their owners.

## License

Copyright (c) 2026 Solutions Central. All rights reserved. See [LICENSE](LICENSE).

The Outfit font in `src/XpIntrusion.Ui/Fonts` is used under the SIL Open Font License 1.1
(`src/XpIntrusion.Ui/Fonts/OFL.txt`).
