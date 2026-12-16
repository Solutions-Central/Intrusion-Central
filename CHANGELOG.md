# Changelog

## 1.0.0-beta.2 — unreleased

- Renamed Intrusion Central for XProtect, in line with Alarm Tools for XProtect and Network Central for XProtect:
  in Installed Apps, the setup, the Management Server's download pages and the release title. Upgrading from
  1.0.0-beta.1 replaces its download page entries and their installer folders, and moves the installer kept for
  uninstalling from Program Files\Intrusion Central to Program Files\Intrusion Central for XProtect.

## 1.0.0-beta.1 — 2026-12-16

First version of Intrusion Central, released as a beta until more sites have used it.

- XProtect Access integration for intrusion panels: panels, areas, points, doors, outputs and keypads as access
  control units with state pictures on the Smart Map, right-click commands, events and cardholders.
- Alarm definitions made per panel when it comes online (Alarm, Trouble, Warning), closed only when the panel
  reports the condition over.
- Smart Client: Intrusion tab (Workspace, Activity, Reports) and the Intrusion Workspace, Intrusion Activity and
  Point Video view items, with digital zoom on recordings and live video.
- Management Client: Intrusion Events (Point Events for motion detectors, Recording Rules per event type) and
  Intrusion role permissions.
- Setup that installs, upgrades, repairs and uninstalls on every XProtect machine and carries Alarm Tools for
  XProtect 1.2.1. On the Management Server's computer it puts itself on the Smart Client and administrator download
  pages; uninstalling can also remove its alarm definitions and recording rules, the panels, and Alarm Tools.
- The Intrusion tab keeps its link to the Event Server when XProtect stops delivering the Event Server's answers to
  one client (it asks for them to be sent to every client, marked for it).
