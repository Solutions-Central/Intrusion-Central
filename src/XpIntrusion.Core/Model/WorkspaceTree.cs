using System;
using System.Collections.Generic;
using System.Linq;

namespace XpIntrusion.Core.Model
{
    public enum WorkspaceRowKind
    {
        Panel,
        Area,
        Point,

        /// <summary>The heading a panel's doors or outputs are listed under, beside its areas.</summary>
        Group,
        Door,
        Output,

        /// <summary>A keypad or module on the panel's bus, under the panel's Keypads and Devices heading.</summary>
        Device,
    }

    /// <summary>Which of the status pill colors a row gets. Only <see cref="Alarm"/> is loud.</summary>
    public enum StatusTone
    {
        Normal,
        Quiet,
        Armed,
        Bypassed,
        Trouble,
        Faulted,
        Alarm,
    }

    public enum WorkspaceStatusFilter
    {
        All,
        NeedsAttention,
        Alarm,
        Faulted,
        Trouble,
        Bypassed,
    }

    /// <summary>One line of the Workspace list: a panel, an area inside it, or a point inside that.</summary>
    public sealed record WorkspaceRow(
        string Key,
        WorkspaceRowKind Kind,
        string Number,
        string Name,
        string Detail,
        string StatusText,
        StatusTone Tone,
        DateTimeOffset? LastChange,
        bool CanExpand,
        bool IsExpanded,
        ItemIcon Icon = ItemIcon.None);

    /// <summary>Lays every panel out as Panel, Area, Point rows, applying the filters and what is open or closed.</summary>
    public static class WorkspaceTree
    {
        /// <param name="panelId">Show only this panel, or every panel when null.</param>
        /// <param name="expanded">Rows the operator opened or closed by hand, by row key. Anything not listed uses the default.</param>
        public static IReadOnlyList<WorkspaceRow> Build(SiteSnapshot snapshot, Guid? panelId, WorkspaceStatusFilter filter, IReadOnlyDictionary<string, bool>? expanded = null)
        {
            if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));

            var panels = snapshot.Panels.Where(p => panelId == null || p.Id == panelId).ToList();
            var rows = new List<WorkspaceRow>();
            foreach (PanelState panel in panels) AddPanel(rows, panel, panels.Count == 1, filter, expanded);
            return rows;
        }

        /// <summary>
        /// One panel's rows, exactly as <see cref="Build"/> lays them out for it. A panel's rows depend only
        /// on the panel, on whether it is the only one shown, on the filter and on what is open, so a list of
        /// hundreds of panels can keep the rows of the panels that did not change.
        /// </summary>
        /// <param name="onlyPanel">Whether it is the only panel shown: it then starts open.</param>
        public static IReadOnlyList<WorkspaceRow> BuildPanel(PanelState panel, bool onlyPanel, WorkspaceStatusFilter filter, IReadOnlyDictionary<string, bool>? expanded = null)
        {
            if (panel is null) throw new ArgumentNullException(nameof(panel));
            var rows = new List<WorkspaceRow>();
            AddPanel(rows, panel, onlyPanel, filter, expanded);
            return rows;
        }

        /// <summary>
        /// Whether two readings of a panel hold the same values all the way down, and so lay out the same
        /// rows. A site read afresh is all new objects even where nothing changed; this tells the panels that
        /// did not change from the ones that did, for a small part of the cost of laying them out. Anything
        /// it does not look inside (the panel's programming) must be the very same object, so when in doubt
        /// it answers that the panel changed.
        /// </summary>
        public static bool SameValues(PanelState a, PanelState b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a is null || b is null) return false;

            return SameList(a.Areas, b.Areas, SameValues)
                && SameList(a.Outputs, b.Outputs, (x, y) => x == y)
                && SameList(a.Doors, b.Doors, (x, y) => x == y)
                && SameList(a.Troubles, b.Troubles, (x, y) => x == y)
                && SameList(a.Devices, b.Devices, (x, y) => x == y)
                && a with { Areas = NoAreas, Outputs = null, Doors = null, Troubles = null, Devices = null }
                    == b with { Areas = NoAreas, Outputs = null, Doors = null, Troubles = null, Devices = null };
        }

        private static readonly IReadOnlyList<AreaState> NoAreas = Array.Empty<AreaState>();
        private static readonly IReadOnlyList<PointState> NoPoints = Array.Empty<PointState>();

        private static bool SameValues(AreaState a, AreaState b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a is null || b is null) return false;

            return SameList(a.Points, b.Points, (x, y) => x == y)
                && SameList(a.AlarmMemory, b.AlarmMemory, (x, y) => x == y)
                && a with { Points = NoPoints, AlarmMemory = null } == b with { Points = NoPoints, AlarmMemory = null };
        }

        private static bool SameList<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b, Func<T, T, bool> same)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a is null || b is null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!same(a[i], b[i])) return false;
            }

            return true;
        }

        private static void AddPanel(List<WorkspaceRow> rows, PanelState panel, bool onlyPanel, WorkspaceStatusFilter filter, IReadOnlyDictionary<string, bool>? expanded)
        {
            bool filtering = filter != WorkspaceStatusFilter.All;
            var areas = panel.Areas.Where(a => !filtering || a.Points.Any(p => Matches(filter, p, a))).ToList();

            // Doors and outputs belong to the panel, not to an area, so they are listed after its areas.
            // Of the status filters, only the two that a door in trouble answers to show any of them.
            bool troubleOnly = filter == WorkspaceStatusFilter.Trouble || filter == WorkspaceStatusFilter.NeedsAttention;
            var doors = (panel.Doors ?? Array.Empty<DoorState>()).Where(d => !filtering || (troubleOnly && d.Mode == DoorMode.Trouble)).ToList();
            var outputs = filtering ? new List<OutputState>() : (panel.Outputs ?? Array.Empty<OutputState>()).ToList();
            var devices = (panel.Devices ?? Array.Empty<PanelDevice>()).Where(d => !filtering || (troubleOnly && d.HasProblem)).ToList();
            if (filtering && areas.Count == 0 && doors.Count == 0 && devices.Count == 0) return;

            bool hasAlarm = panel.WorstStatus == PointStatus.Alarm;
            string panelKey = "p:" + panel.Id.ToString("N");

            // A filter opens everything it found. Otherwise a panel starts open when it has an alarm
            // or is the only one, so a single-panel site is not hidden behind one closed row.
            bool panelOpen = filtering || Choice(expanded, panelKey, hasAlarm || onlyPanel);

            (string panelStatus, StatusTone panelTone) =
                panel.Connection == ConnectionState.Offline ? ("Offline", StatusTone.Trouble)
                : panel.Connection == ConnectionState.Connecting ? ("Connecting", StatusTone.Quiet)
                : hasAlarm ? ("Alarm", StatusTone.Alarm)
                : (panel.Troubles != null && panel.Troubles.Count > 0) || panel.DevicesWithProblems > 0 ? ("Trouble", StatusTone.Trouble)
                : ("Normal", StatusTone.Normal);

            string model = panel.Model == PanelModel.Unknown ? string.Empty : " · " + panel.Model;
            int doorCount = panel.Doors?.Count ?? 0, outputCount = panel.Outputs?.Count ?? 0, deviceCount = panel.Devices?.Count ?? 0;
            int deviceProblems = panel.DevicesWithProblems;
            rows.Add(new WorkspaceRow(panelKey, WorkspaceRowKind.Panel, string.Empty, panel.Name + model,
                Count(panel.Areas.Count, "Area", "Areas") + " · " + Count(panel.Areas.Sum(a => a.PointCount), "Point", "Points")
                    + (doorCount > 0 ? " · " + Count(doorCount, "Door", "Doors") : string.Empty)
                    + (outputCount > 0 ? " · " + Count(outputCount, "Output", "Outputs") : string.Empty)
                    + (panel.Troubles != null && panel.Troubles.Count > 0 ? " · " + string.Join(", ", panel.Troubles) : string.Empty)
                    + (deviceProblems > 0 ? " · " + Count(deviceProblems, "Device Trouble", "Device Troubles") : string.Empty),
                panelStatus, panelTone, null, panel.Areas.Count + doorCount + outputCount + deviceCount > 0, panelOpen));

            if (!panelOpen) return;

            foreach (AreaState area in areas)
            {
                bool areaAlarm = area.WorstStatus == PointStatus.Alarm;
                string areaKey = "a:" + panel.Id.ToString("N") + ":" + area.Number;
                bool areaOpen = filtering || Choice(expanded, areaKey, areaAlarm);

                (string areaStatus, StatusTone areaTone) =
                    areaAlarm ? ("Alarm", StatusTone.Alarm)
                    : area.ArmState == ArmState.AllOn ? ("All On", StatusTone.Armed)
                    : area.ArmState == ArmState.PartOn ? ("Part On", StatusTone.Armed)
                    : ("Disarmed", StatusTone.Quiet);

                rows.Add(new WorkspaceRow(areaKey, WorkspaceRowKind.Area, string.Empty, UnitNames.Area(area.Number, area.Name),
                    Count(area.PointCount, "Point", "Points") + (area.ReadyToArm == false ? " · Not Ready to Arm" : string.Empty)
                        + (area.Delay == AreaDelay.Exit ? " · Exit Delay Running" : area.Delay == AreaDelay.Entry ? " · Entry Delay Running" : string.Empty)
                        + (area.HasAlarmMemory ? " · Alarm Memory" : string.Empty),
                    areaStatus, areaTone, area.LastChange, area.Points.Count > 0, areaOpen));

                if (!areaOpen) continue;

                foreach (PointState point in area.Points.Where(p => !filtering || Matches(filter, p, area)))
                {
                    rows.Add(new WorkspaceRow(areaKey + ":" + point.Number, WorkspaceRowKind.Point, UnitNames.PointNumber(point.Number), UnitNames.WithoutCode(point.Name), string.Empty,
                        point.Status.ToString(), ToneFor(point, area), point.LastChange, false, false, PointKinds.Icon(point.Kind)));
                }
            }

            string id = panel.Id.ToString("N");
            if (doors.Count > 0)
            {
                // Closed until asked for, like a quiet area, unless a door needs looking at.
                bool trouble = doors.Any(d => d.Mode == DoorMode.Trouble);
                int unlocked = doors.Count(d => d.Mode == DoorMode.Unlocked);
                string doorsKey = "dg:" + id;
                bool open = filtering || Choice(expanded, doorsKey, trouble);
                rows.Add(new WorkspaceRow(doorsKey, WorkspaceRowKind.Group, string.Empty, "Doors", Count(panel.Doors!.Count, "Door", "Doors"),
                    trouble ? "Trouble" : unlocked > 0 ? unlocked + " Unlocked" : "Locked",
                    trouble ? StatusTone.Trouble : unlocked > 0 ? StatusTone.Bypassed : StatusTone.Quiet, null, true, open));

                if (open)
                {
                    foreach (DoorState door in doors)
                    {
                        rows.Add(new WorkspaceRow("d:" + id + ":" + door.Number, WorkspaceRowKind.Door, UnitNames.DoorNumber(door.Number), UnitNames.WithoutCode(door.Name), string.Empty,
                            DoorText(door.Mode), ToneFor(door.Mode), door.LastChange, false, false, ItemIcon.Door));
                    }
                }
            }

            if (outputs.Count > 0)
            {
                int on = outputs.Count(o => o.IsOn);
                string outputsKey = "og:" + id;
                bool open = Choice(expanded, outputsKey, false);
                rows.Add(new WorkspaceRow(outputsKey, WorkspaceRowKind.Group, string.Empty, "Outputs", Count(outputs.Count, "Output", "Outputs"),
                    on > 0 ? on + " On" : "All Off", on > 0 ? StatusTone.Armed : StatusTone.Quiet, null, true, open));

                if (open)
                {
                    foreach (OutputState output in outputs)
                    {
                        rows.Add(new WorkspaceRow("o:" + id + ":" + output.Number, WorkspaceRowKind.Output, UnitNames.OutputNumber(output.Number), UnitNames.WithoutCode(output.Name), string.Empty,
                            output.IsOn ? "On" : "Off", output.IsOn ? StatusTone.Armed : StatusTone.Quiet, output.LastChange, false, false, ItemIcon.Output));
                    }
                }
            }

            if (devices.Count > 0)
            {
                // Keypads and modules come last: they are the panel's hardware, looked at when one has a problem.
                // Closed until asked for, unless one has a problem.
                int problems = devices.Count(d => d.HasProblem);
                string devicesKey = "vg:" + id;
                bool open = filtering || Choice(expanded, devicesKey, problems > 0);
                rows.Add(new WorkspaceRow(devicesKey, WorkspaceRowKind.Group, string.Empty, "Keypads and Devices", Count(panel.Devices!.Count, "Device", "Devices"),
                    problems > 0 ? "Trouble" : "Normal", problems > 0 ? StatusTone.Trouble : StatusTone.Quiet, null, true, open));

                if (open)
                {
                    foreach (PanelDevice device in devices)
                    {
                        rows.Add(new WorkspaceRow("v:" + id + ":" + device.Number, WorkspaceRowKind.Device, string.Empty, device.Name, string.Empty,
                            device.StatusText, DeviceStatus.ToneFor(device), device.LastChange, false, false,
                            device.Kind == PanelDeviceKind.Keypad ? ItemIcon.Keypad : ItemIcon.Module));
                    }
                }
            }
        }

        /// <summary>The word on a door's status pill.</summary>
        public static string DoorText(DoorMode mode)
        {
            switch (mode)
            {
                case DoorMode.Cycling: return "Cycling";
                case DoorMode.Unlocked: return "Unlocked";
                case DoorMode.Secured: return "Secured";
                case DoorMode.Trouble: return "Trouble";
                default: return "Locked";
            }
        }

        /// <summary>
        /// The color of a door's status pill. A door held unlocked is deliberate and stays quiet, in the
        /// tone a bypassed point has; only a door whose controller is in trouble asks to be looked at.
        /// </summary>
        public static StatusTone ToneFor(DoorMode mode)
        {
            switch (mode)
            {
                case DoorMode.Unlocked: return StatusTone.Bypassed;
                case DoorMode.Secured: return StatusTone.Armed;
                case DoorMode.Trouble: return StatusTone.Trouble;
                case DoorMode.Cycling: return StatusTone.Quiet;
                default: return StatusTone.Normal;
            }
        }

        /// <summary>
        /// Notes which rows are showing open, as if the operator had opened them. A row that opened by
        /// itself because of an alarm then stays open when the alarm ends, so the list does not fold up
        /// under the operator who just dealt with it. Call this only for an unfiltered list: a filter
        /// opens everything it finds, and that should not outlast the filter.
        /// </summary>
        public static void RememberOpen(IReadOnlyList<WorkspaceRow> rows, IDictionary<string, bool> expanded)
        {
            if (rows is null) throw new ArgumentNullException(nameof(rows));
            if (expanded is null) throw new ArgumentNullException(nameof(expanded));

            foreach (WorkspaceRow row in rows)
            {
                if (row.CanExpand && row.IsExpanded && !expanded.ContainsKey(row.Key)) expanded[row.Key] = true;
            }
        }

        /// <summary>"All 3 Panels · 11 Areas · 243 Points", or "1 of 3 Panels · ..." when one is picked.</summary>
        public static string Summary(SiteSnapshot snapshot, Guid? panelId)
        {
            if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));

            if (snapshot.Panels.Count == 0) return "No Panels";

            var shown = snapshot.Panels.Where(p => panelId == null || p.Id == panelId).ToList();
            string panels = shown.Count == snapshot.Panels.Count
                ? (shown.Count == 1 ? "1 Panel" : "All " + shown.Count + " Panels")
                : shown.Count + " of " + snapshot.Panels.Count + " Panels";
            return panels + " · " + Count(shown.Sum(p => p.Areas.Count), "Area", "Areas")
                + " · " + Count(shown.Sum(p => p.Areas.Sum(a => a.PointCount)), "Point", "Points");
        }

        /// <summary>The color of a point's status pill, the same wherever the point is shown.</summary>
        public static StatusTone ToneFor(PointState point, AreaState area)
        {
            switch (point.Status)
            {
                case PointStatus.Alarm: return StatusTone.Alarm;
                case PointStatus.Trouble: return StatusTone.Trouble;
                case PointStatus.Bypassed: return StatusTone.Bypassed;

                // An open door in a disarmed area is ordinary, so it stays quiet. Armed, it stands out.
                case PointStatus.Faulted: return area.IsArmed ? StatusTone.Faulted : StatusTone.Quiet;
                default: return StatusTone.Normal;
            }
        }

        private static bool Matches(WorkspaceStatusFilter filter, PointState point, AreaState area)
        {
            switch (filter)
            {
                case WorkspaceStatusFilter.NeedsAttention: return SiteSummary.NeedsAttention(point, area);
                case WorkspaceStatusFilter.Alarm: return point.Status == PointStatus.Alarm;
                case WorkspaceStatusFilter.Faulted: return point.Status == PointStatus.Faulted;
                case WorkspaceStatusFilter.Trouble: return point.Status == PointStatus.Trouble;
                case WorkspaceStatusFilter.Bypassed: return point.Status == PointStatus.Bypassed;
                default: return true;
            }
        }

        private static bool Choice(IReadOnlyDictionary<string, bool>? expanded, string key, bool fallback)
        {
            return expanded != null && expanded.TryGetValue(key, out bool chosen) ? chosen : fallback;
        }

        private static string Count(int n, string one, string many) => n + " " + (n == 1 ? one : many);
    }
}
