using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Feed;

namespace XpIntrusion.Core.Model
{
    /// <summary>One entry in a row's Actions menu, with the words for the question asked before it is sent.</summary>
    /// <param name="Label">The menu entry.</param>
    /// <param name="Question">What the confirmation asks.</param>
    /// <param name="Detail">One or two plain sentences on what will happen and where.</param>
    /// <param name="ConfirmLabel">The button that sends it.</param>
    public sealed record RowAction(string Label, PanelRequest Request, string Question, string Detail, string ConfirmLabel);

    /// <summary>
    /// Decides what can be done from a Workspace row. Only what makes sense right now is offered:
    /// a disarmed area can be armed, an armed one can be disarmed, a bypassed point can be unbypassed.
    /// Nothing is offered for a panel that is not online.
    /// </summary>
    public static class WorkspaceActions
    {
        private static readonly IReadOnlyList<RowAction> None = Array.Empty<RowAction>();
        private static readonly IReadOnlyList<int> NoNumbers = Array.Empty<int>();

        /// <param name="rowKey">A row key as <see cref="WorkspaceTree"/> writes it.</param>
        public static IReadOnlyList<RowAction> For(SiteSnapshot snapshot, string rowKey)
        {
            if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
            if (rowKey is null) throw new ArgumentNullException(nameof(rowKey));

            // "p:{panel}", "a:{panel}:{area}", "a:{panel}:{area}:{point}", "d:{panel}:{door}" or "o:{panel}:{output}".
            string[] parts = rowKey.Split(':');
            if (parts.Length < 2 || !Guid.TryParseExact(parts[1], "N", out Guid panelId)) return None;

            PanelState? panel = snapshot.Panels.FirstOrDefault(p => p.Id == panelId);
            if (panel is null || panel.Connection != ConnectionState.Online) return None;

            if (parts[0] == "p") return parts.Length == 2 ? ForPanel(panel) : None;
            if (parts[0] == "d" || parts[0] == "o")
            {
                if (parts.Length != 3 || !int.TryParse(parts[2], out int number)) return None;
                if (parts[0] == "d")
                {
                    DoorState? door = panel.Doors?.FirstOrDefault(d => d.Number == number);
                    return door is null ? None : ForDoor(panel, door);
                }

                OutputState? output = panel.Outputs?.FirstOrDefault(o => o.Number == number);
                return output is null ? None : ForOutput(panel, output);
            }

            if (parts[0] != "a" || parts.Length < 3 || !int.TryParse(parts[2], out int areaNumber)) return None;

            AreaState? area = panel.Areas.FirstOrDefault(a => a.Number == areaNumber);
            if (area is null) return None;
            if (parts.Length == 3) return ForArea(panel, area);
            if (parts.Length != 4 || !int.TryParse(parts[3], out int pointNumber)) return None;

            PointState? point = area.Points.FirstOrDefault(p => p.Number == pointNumber);
            return point is null ? None : ForPoint(panel, area, point);
        }

        private static IReadOnlyList<RowAction> ForPanel(PanelState panel)
        {
            var disarmed = panel.Areas.Where(a => !a.IsArmed).Select(a => a.Number).ToList();
            var armed = panel.Areas.Where(a => a.IsArmed).Select(a => a.Number).ToList();
            int all = panel.Areas.Count;
            var actions = new List<RowAction>();

            if (disarmed.Count > 0)
            {
                string detail = disarmed.Count == all
                    ? (all == 1 ? "Its one area goes" : "All " + all + " areas go") + " All On after the exit delay."
                    : (disarmed.Count == 1 ? "The 1 disarmed area goes" : "The " + disarmed.Count + " disarmed areas go")
                      + " All On after the exit delay. Areas that are already armed stay as they are.";
                actions.Add(new RowAction("Arm All Areas", new PanelRequest(panel.Id, PanelAction.AllOnDelay, disarmed, NoNumbers),
                    "Arm All Areas on " + panel.Name + "?", detail, "Arm All Areas"));
            }

            if (armed.Count > 0)
            {
                string detail = armed.Count == all
                    ? (all == 1 ? "Its one area is disarmed." : "All " + all + " areas are disarmed.")
                    : (armed.Count == 1 ? "The 1 armed area is disarmed." : "The " + armed.Count + " armed areas are disarmed.");
                actions.Add(new RowAction("Disarm All Areas", new PanelRequest(panel.Id, PanelAction.Disarm, armed, NoNumbers),
                    "Disarm All Areas on " + panel.Name + "?", detail, "Disarm All Areas"));
            }

            return actions;
        }

        private static IReadOnlyList<RowAction> ForArea(PanelState panel, AreaState area)
        {
            string name = UnitNames.Area(area.Number, area.Name);
            string where = "On " + panel.Name + ".";
            var areas = new[] { area.Number };

            var actions = new List<RowAction>();
            if (area.IsArmed)
            {
                actions.Add(new RowAction("Disarm", new PanelRequest(panel.Id, PanelAction.Disarm, areas, NoNumbers), "Disarm " + name + "?", where, "Disarm"));
            }
            else
            {
                RowAction Arm(string label, PanelAction action, string state, string delay) => new RowAction(
                    label, new PanelRequest(panel.Id, action, areas, NoNumbers), "Turn " + name + " " + state + "?", where + " " + delay, "Turn " + state);

                const string withDelay = "The exit delay runs first.";
                const string noDelay = "There is no exit delay.";
                actions.Add(Arm("All On · Delay", PanelAction.AllOnDelay, "All On", withDelay));
                actions.Add(Arm("All On · Instant", PanelAction.AllOnInstant, "All On", noDelay));
                actions.Add(Arm("Part On · Delay", PanelAction.PartOnDelay, "Part On", withDelay));
                actions.Add(Arm("Part On · Instant", PanelAction.PartOnInstant, "Part On", noDelay));
            }

            // Only while the panel remembers an alarm here, after the area was disarmed.
            if (area.HasAlarmMemory)
            {
                string points = (area.AlarmMemoryPoints.Count == 1 ? "Point " : "Points ") + string.Join(", ", area.AlarmMemoryPoints);
                actions.Add(new RowAction("Clear Alarm Memory", new PanelRequest(panel.Id, PanelAction.ClearAlarmMemory, areas, NoNumbers),
                    "Clear the Alarm Memory in " + name + "?",
                    where + " The keypads stop showing the alarm on " + points + ". Nothing else changes: the area stays disarmed.", "Clear Alarm Memory"));
            }

            // Only while there is something to silence or reset: a point in the area in alarm or in trouble.
            // The menus of quiet areas stay as short as they were.
            if (area.WorstStatus == PointStatus.Alarm || area.Points.Any(p => p.Status == PointStatus.Trouble))
            {
                actions.Add(new RowAction("Silence Bells", new PanelRequest(panel.Id, PanelAction.SilenceBells, areas, NoNumbers),
                    "Silence the Bells in " + name + "?", where + " The sounders stop. Nothing else changes: the area stays armed or disarmed as it is.", "Silence Bells"));
                actions.Add(new RowAction("Reset Sensors", new PanelRequest(panel.Id, PanelAction.ResetSensors, areas, NoNumbers),
                    "Reset the Sensors in " + name + "?", where + " Detectors that stay tripped until they are reset, such as smoke detectors, are reset.", "Reset Sensors"));
            }

            return actions;
        }

        private static IReadOnlyList<RowAction> ForDoor(PanelState panel, DoorState door)
        {
            string name = UnitNames.Door(door.Number, door.Name);
            string where = "On " + panel.Name + ".";

            RowAction Do(string label, PanelAction action, string question, string detail) =>
                new RowAction(label, PanelRequest.ForDoor(panel.Id, door.Number, action), question, where + " " + detail, label);

            RowAction cycle = Do("Cycle", PanelAction.DoorCycle, "Cycle " + name + "?", "The door unlocks for a few seconds, for one person to pass, and locks again by itself.");
            RowAction unlock = Do("Unlock", PanelAction.DoorUnlock, "Unlock " + name + "?", "The door stays unlocked until it is locked again.");
            RowAction secure = Do("Secure", PanelAction.DoorSecure, "Secure " + name + "?", "The door is locked against everyone. Cards do not open it until the secure is ended.");

            switch (door.Mode)
            {
                case DoorMode.Unlocked:
                    return new[] { Do("Lock", PanelAction.DoorLock, "Lock " + name + "?", "The door is locked again. Cards open it as usual."), secure };
                case DoorMode.Secured:
                    return new[] { Do("End Secure", PanelAction.DoorUnsecure, "End the Secure on " + name + "?", "The door stays locked, and cards open it again.") };

                // A door whose controller is not answering cannot be told anything.
                case DoorMode.Trouble:
                    return None;
                case DoorMode.Cycling:
                    return new[] { unlock, secure };
                default:
                    return new[] { cycle, unlock, secure };
            }
        }

        private static IReadOnlyList<RowAction> ForOutput(PanelState panel, OutputState output)
        {
            string name = UnitNames.Output(output.Number, output.Name);
            string label = output.IsOn ? "Turn Off" : "Turn On";
            return new[]
            {
                new RowAction(label, PanelRequest.ForOutput(panel.Id, output.Number, !output.IsOn), label + " " + name + "?",
                    "On " + panel.Name + ". Whatever is wired to this output is switched " + (output.IsOn ? "off." : "on."), label),
            };
        }

        private static IReadOnlyList<RowAction> ForPoint(PanelState panel, AreaState area, PointState point)
        {
            string name = UnitNames.Point(point.Number, point.Name);
            string where = "On " + panel.Name + ", in " + UnitNames.Area(area.Number, area.Name) + ".";
            var points = new[] { point.Number };

            return point.Status == PointStatus.Bypassed
                ? new[]
                {
                    new RowAction("Unbypass", new PanelRequest(panel.Id, PanelAction.Unbypass, NoNumbers, points),
                        "Unbypass " + name + "?", where + " The panel watches this point again.", "Unbypass"),
                }
                : new[]
                {
                    new RowAction("Bypass", new PanelRequest(panel.Id, PanelAction.Bypass, NoNumbers, points),
                        "Bypass " + name + "?", where + " The panel ignores this point while it is bypassed.", "Bypass"),
                };
        }
    }
}
