using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XpIntrusion.Core.Model
{
    /// <summary>One line of a detail card: what it is about, and what there is to say.</summary>
    public sealed record DetailLine(string Label, string Value);

    /// <summary>The card shown when the pointer rests on a Workspace row's name: everything known about that row, at a glance.</summary>
    public sealed record DetailCard(string Title, IReadOnlyList<DetailLine> Lines);

    /// <summary>What a Workspace row stands for, read from its key.</summary>
    /// <param name="AreaNumber">The area, for an area or a point. Zero otherwise.</param>
    /// <param name="Number">The point, door or output. Zero for a panel, an area or a heading.</param>
    /// <param name="IsDoors">For a heading: true for Doors, false for Outputs or Keypads and Devices.</param>
    /// <param name="IsDevices">For a heading: true for Keypads and Devices.</param>
    public sealed record RowSubject(WorkspaceRowKind Kind, Guid PanelId, int AreaNumber, int Number, bool IsDoors = false, bool IsDevices = false);

    /// <summary>
    /// Works out the detail card for a Workspace row. The list itself stays one pill a row; what else
    /// is known waits here until it is asked for.
    /// </summary>
    public static class WorkspaceDetail
    {
        /// <summary>The most points or doors named one by one on a card. More than this and the card says how many more.</summary>
        public const int MostNamed = 6;

        /// <summary>What a row key written by <see cref="WorkspaceTree"/> stands for, or null when it is not one.</summary>
        public static RowSubject? Subject(string? rowKey)
        {
            if (string.IsNullOrEmpty(rowKey)) return null;
            string[] parts = rowKey!.Split(':');
            if (parts.Length < 2 || !Guid.TryParseExact(parts[1], "N", out Guid panel)) return null;

            switch (parts[0])
            {
                case "p":
                    return parts.Length == 2 ? new RowSubject(WorkspaceRowKind.Panel, panel, 0, 0) : null;
                case "dg":
                case "og":
                    return parts.Length == 2 ? new RowSubject(WorkspaceRowKind.Group, panel, 0, 0, parts[0] == "dg") : null;
                case "vg":
                    return parts.Length == 2 ? new RowSubject(WorkspaceRowKind.Group, panel, 0, 0, IsDevices: true) : null;
                case "v":
                    return parts.Length == 3 && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int device)
                        ? new RowSubject(WorkspaceRowKind.Device, panel, 0, device)
                        : null;
                case "d":
                case "o":
                    return parts.Length == 3 && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                        ? new RowSubject(parts[0] == "d" ? WorkspaceRowKind.Door : WorkspaceRowKind.Output, panel, 0, number)
                        : null;
                case "a":
                    if (parts.Length < 3 || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int area)) return null;
                    if (parts.Length == 3) return new RowSubject(WorkspaceRowKind.Area, panel, area, 0);
                    return parts.Length == 4 && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out int point)
                        ? new RowSubject(WorkspaceRowKind.Point, panel, area, point)
                        : null;
                default:
                    return null;
            }
        }

        /// <summary>The card for a row, or null when the row is no longer there.</summary>
        /// <param name="cameras">How many cameras go with it, when the caller could find out. Null leaves the line out.</param>
        public static DetailCard? For(SiteSnapshot snapshot, string? rowKey, DateTimeOffset now, int? cameras = null)
        {
            if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));

            RowSubject? subject = Subject(rowKey);
            PanelState? panel = subject == null ? null : snapshot.Panels.FirstOrDefault(p => p.Id == subject.PanelId);
            if (subject == null || panel == null) return null;

            var lines = new List<DetailLine>();
            void Line(string label, string value) => lines.Add(new DetailLine(label, value));
            void Cameras()
            {
                if (cameras != null) Line("Cameras", cameras.Value <= 0 ? "None Linked" : cameras.Value.ToString(CultureInfo.InvariantCulture) + " Linked");
            }

            switch (subject.Kind)
            {
                case WorkspaceRowKind.Panel:
                {
                    Line("Connection", panel.Connection.ToString());
                    if (panel.Connection != ConnectionState.Online && panel.Problem.Length > 0) Line("Reason", panel.Problem);
                    Line("Areas", Count(panel.Areas.Count) + " · " + Count(panel.AreasArmed) + " Armed");
                    Line("Points", Count(panel.Areas.Sum(a => a.PointCount)));
                    Line("Not at Rest", ByStatus(panel.Areas.SelectMany(a => a.Points)));
                    if (panel.Doors != null && panel.Doors.Count > 0) Line("Doors", Count(panel.Doors.Count) + DoorsNotLocked(panel.Doors));
                    if (panel.Outputs != null && panel.Outputs.Count > 0)
                    {
                        int on = panel.Outputs.Count(o => o.IsOn);
                        Line("Outputs", Count(panel.Outputs.Count) + (on > 0 ? " · " + Count(on) + " On" : " · All Off"));
                    }

                    if (panel.Devices != null && panel.Devices.Count > 0)
                    {
                        int problems = panel.DevicesWithProblems;
                        Line("Devices", Count(panel.Devices.Count) + (problems > 0 ? " · " + Count(problems) + " With a Problem" : " · All Normal"));
                    }

                    if (panel.Firmware.Length > 0) Line("Firmware", panel.Firmware);

                    Cameras();
                    return new DetailCard(panel.Name + (panel.Model == PanelModel.Unknown ? string.Empty : " · " + panel.Model), lines);
                }

                case WorkspaceRowKind.Area:
                {
                    AreaState? area = panel.Areas.FirstOrDefault(a => a.Number == subject.AreaNumber);
                    if (area == null) return null;

                    Line("Arming", Since(ArmText(area.ArmState), area.LastChange, now));
                    if (area.ReadyToArm != null) Line("Ready to Arm", area.ReadyToArm.Value ? "Yes" : "No");
                    Line("Points", Count(area.PointCount));
                    Line("Not at Rest", ByStatus(area.Points));

                    // The ones that are not at rest, most pressing first, by name.
                    List<PointState> off = area.Points.Where(p => p.Status != PointStatus.Normal).OrderByDescending(p => p.Status).ThenBy(p => p.Number).ToList();
                    foreach (PointState point in off.Take(MostNamed)) Line(UnitNames.PointNumber(point.Number), point.Name + " · " + point.Status);
                    if (off.Count > MostNamed) Line(string.Empty, "And " + Count(off.Count - MostNamed) + " More");

                    Line("Panel", panel.Name);
                    Cameras();
                    return new DetailCard(UnitNames.Area(area.Number, area.Name), lines);
                }

                case WorkspaceRowKind.Point:
                {
                    AreaState? area = panel.Areas.FirstOrDefault(a => a.Number == subject.AreaNumber);
                    PointState? point = area?.Points.FirstOrDefault(p => p.Number == subject.Number);
                    if (area == null || point == null) return null;

                    Line("Status", Since(point.Status.ToString(), point.LastChange, now));
                    Line("Area", UnitNames.Area(area.Number, area.Name) + " · " + ArmText(area.ArmState));
                    Line("Panel", panel.Name);
                    Line("Device Type", PointKinds.Name(point.Kind));
                    Cameras();
                    return new DetailCard(UnitNames.Point(point.Number, point.Name), lines);
                }

                case WorkspaceRowKind.Door:
                {
                    DoorState? door = panel.Doors?.FirstOrDefault(d => d.Number == subject.Number);
                    if (door == null) return null;

                    Line("Status", Since(WorkspaceTree.DoorText(door.Mode), door.LastChange, now));
                    Line("Panel", panel.Name);
                    Cameras();
                    return new DetailCard(UnitNames.Door(door.Number, door.Name), lines);
                }

                case WorkspaceRowKind.Output:
                {
                    OutputState? output = panel.Outputs?.FirstOrDefault(o => o.Number == subject.Number);
                    if (output == null) return null;

                    Line("Status", Since(output.IsOn ? "On" : "Off", output.LastChange, now));
                    Line("Panel", panel.Name);
                    Cameras();
                    return new DetailCard(UnitNames.Output(output.Number, output.Name), lines);
                }

                case WorkspaceRowKind.Device:
                {
                    PanelDevice? device = panel.Devices?.FirstOrDefault(d => d.Number == subject.Number);
                    if (device == null) return null;

                    Line("Status", Since(device.StatusText, device.LastChange, now));
                    Line("Kind", PanelDevice.KindName(device.Kind));
                    Line("Address", Count(device.Address));
                    if (device.Firmware.Length > 0) Line("Firmware", device.Firmware);
                    if (device.Millivolts != null) Line("Voltage", (device.Millivolts.Value / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " V");
                    Line("Panel", panel.Name);
                    return new DetailCard(device.Name, lines);
                }

                default:
                {
                    // The heading a panel's keypads and devices are listed under: the ones with a problem first.
                    if (subject.IsDevices)
                    {
                        IReadOnlyList<PanelDevice> devices = panel.Devices ?? Array.Empty<PanelDevice>();
                        if (devices.Count == 0) return null;
                        List<PanelDevice> shown = devices.OrderByDescending(d => d.HasProblem).Take(MostNamed).ToList();
                        foreach (PanelDevice device in shown) Line(device.Name, device.StatusText);
                        if (devices.Count > MostNamed) Line(string.Empty, "And " + Count(devices.Count - MostNamed) + " More");
                        Line("Panel", panel.Name);
                        return new DetailCard("Keypads and Devices", lines);
                    }

                    // The heading a panel's doors or outputs are listed under: each of them and how it stands.
                    if (subject.IsDoors)
                    {
                        IReadOnlyList<DoorState> doors = panel.Doors ?? Array.Empty<DoorState>();
                        if (doors.Count == 0) return null;
                        foreach (DoorState door in doors.Take(MostNamed)) Line(UnitNames.DoorNumber(door.Number), door.Name + " · " + WorkspaceTree.DoorText(door.Mode));
                        if (doors.Count > MostNamed) Line(string.Empty, "And " + Count(doors.Count - MostNamed) + " More");
                        Line("Panel", panel.Name);
                        return new DetailCard("Doors", lines);
                    }

                    IReadOnlyList<OutputState> outputs = panel.Outputs ?? Array.Empty<OutputState>();
                    if (outputs.Count == 0) return null;
                    foreach (OutputState output in outputs.Take(MostNamed)) Line(UnitNames.OutputNumber(output.Number), output.Name + " · " + (output.IsOn ? "On" : "Off"));
                    if (outputs.Count > MostNamed) Line(string.Empty, "And " + Count(outputs.Count - MostNamed) + " More");
                    Line("Panel", panel.Name);
                    return new DetailCard("Outputs", lines);
                }
            }
        }

        /// <summary>"1 Alarm · 2 Faulted · 1 Bypassed", most pressing first, or "None" when every point is at rest.</summary>
        private static string ByStatus(IEnumerable<PointState> points)
        {
            var parts = points.Where(p => p.Status != PointStatus.Normal)
                .GroupBy(p => p.Status)
                .OrderByDescending(g => g.Key)
                .Select(g => Count(g.Count()) + " " + g.Key)
                .ToList();
            return parts.Count == 0 ? "None" : string.Join(" · ", parts);
        }

        private static string DoorsNotLocked(IReadOnlyList<DoorState> doors)
        {
            var parts = doors.Where(d => d.Mode != DoorMode.Locked)
                .GroupBy(d => d.Mode)
                .OrderByDescending(g => g.Key)
                .Select(g => Count(g.Count()) + " " + WorkspaceTree.DoorText(g.Key))
                .ToList();
            return parts.Count == 0 ? " · All Locked" : " · " + string.Join(" · ", parts);
        }

        private static string ArmText(ArmState state) => state == ArmState.AllOn ? "All On" : state == ArmState.PartOn ? "Part On" : "Disarmed";

        /// <summary>"All On Since 02:14:07", the day as well when it was not today, or just the state when the panel did not say since when.</summary>
        private static string Since(string state, DateTimeOffset? at, DateTimeOffset now)
        {
            if (at == null) return state;
            DateTimeOffset local = at.Value.ToOffset(now.Offset);
            return state + " Since " + (local.Date == now.Date
                ? local.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                : local.ToString("MMM d · HH:mm", CultureInfo.InvariantCulture));
        }

        private static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);
    }
}
