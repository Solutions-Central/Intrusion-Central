using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Access
{
    /// <summary>A kind of thing in XProtect Access: its id, its name, and what it can be, do and report.</summary>
    /// <param name="IsDoor">
    /// True only for doors. XProtect Access counts a door license for each unit of a type marked as a door,
    /// and for nothing else, so nothing but a door may ever be marked as one.
    /// </param>
    public sealed record AccessUnitType(string Id, string Name, MapItemKind Kind, bool IsDoor,
        IReadOnlyList<AccessStateType> States, IReadOnlyList<AccessCommandType> Commands, IReadOnlyList<PanelEventKind> Events);

    /// <summary>A state a unit can be in, and the picture it shows in.</summary>
    /// <param name="Category">How XProtect treats the state on its maps: "Error", "Warning", "Disabled", a door state category, or empty.</param>
    public sealed record AccessStateType(string Id, string Name, MapLook Look, string Category = "");

    /// <param name="Label">The Workspace action it is carried out as, so the panel is asked exactly what the Workspace would ask.</param>
    public sealed record AccessCommandType(string Id, string Name, string Label, int Order);

    /// <summary>One unit as XProtect Access is told about it.</summary>
    /// <param name="Id">The same as the thing's Workspace row key, so commands can be worked out as the Workspace works them out.</param>
    /// <param name="ParentId">The unit it hangs under, or empty for one directly under the server.</param>
    /// <param name="IconKey">Its own picture where units are listed: a window as a window, a keypad as a keypad.</param>
    /// <param name="Details">The unit's facts, label and value: its own name, its number, its area, its panel.
    /// The unit's Name is what it is called everywhere ("P14 - Loading Dock Door", see Model.UnitNames).</param>
    public sealed record AccessUnit(string Id, string Name, string TypeId, string ParentId, string IconKey = "", IReadOnlyList<KeyValuePair<string, string>>? Details = null);

    /// <summary>How a unit stands now: its state and the key of the picture it shows.</summary>
    public sealed record AccessUnitState(string UnitId, string StateTypeId, string IconKey);

    /// <summary>One thing that happened, on the unit it happened to.</summary>
    /// <param name="CredentialHolderId">The cardholder (one of the panel's users) who did it, when known.</param>
    /// <param name="Details">Where it happened (panel, area, point, who), shown beside the event in XProtect.</param>
    public sealed record AccessEvent(string Id, string EventTypeId, string UnitId, DateTimeOffset At, string Message, string? CredentialHolderId = null,
        IReadOnlyList<KeyValuePair<string, string>>? Details = null);

    /// <summary>
    /// The panels as XProtect Access sees them: the kinds of unit, the units, how each stands, what
    /// happened to them, and what an operator's command asks of a panel. Works from the same site
    /// snapshot as everything else, so the Access Control view, the Smart Map and the Workspace agree.
    /// Pure: nothing here talks to XProtect.
    /// </summary>
    public static class AccessModel
    {
        public const string ServerId = "intrusion";
        public const string ServerTypeId = "intrusion.server";
        public const string ServerName = "Intrusion Panels";
        public const string ConnectedStateId = "server.connected";
        public const string NotConnectedStateId = "server.notconnected";

        /// <summary>A unit whose panel is not connected: nothing is known about it.</summary>
        public const string UnknownStateId = "unknown";

        public static string EventTypeId(PanelEventKind kind) => "event." + kind;

        /// <summary>The key of the picture for a kind of unit in a look, as given to XProtect.</summary>
        public static string IconKey(MapItemKind kind, MapLook look) => "xpi." + kind.ToString().ToLowerInvariant() + "." + look.ToString().ToLowerInvariant();

        /// <summary>A point's picture shows what kind of device it is: a window, a door contact, a motion detector.</summary>
        public static string PointIconKey(PointKind kind, MapLook look) => "xpi.point." + kind.ToString().ToLowerInvariant() + "." + look.ToString().ToLowerInvariant();

        /// <summary>A keypad shows as a keypad; door controllers, input and output modules and the rest as a module.</summary>
        public static string DeviceIconKey(PanelDevice device, MapLook look) =>
            "xpi.device." + (device.Kind == PanelDeviceKind.Keypad ? "keypad" : "module") + "." + look.ToString().ToLowerInvariant();

        /// <summary>
        /// The second picture of a unit in alarm. A map shows a still picture for each state, so a unit in
        /// alarm is shown pulsing by switching between its alarm picture and this one.
        /// </summary>
        public static string PulseKey(string iconKey) => iconKey + ".pulse";

        /// <summary>Whether a unit's state shows in alarm, and so pulses.</summary>
        public static bool Pulses(AccessUnitState state) => state.IconKey.EndsWith(".alarm", StringComparison.Ordinal);

        private static AccessStateType S(string id, string name, MapLook look, string category = "") => new AccessStateType(id, name, look, category);

        // Every id in the configuration must be unique across states, commands, events and types (XProtect refuses it otherwise), so commands have their own prefix.
        private static AccessCommandType C(string id, string name, string label, int order) => new AccessCommandType("command." + id, name, label, order);

        public static IReadOnlyList<AccessUnitType> UnitTypes { get; } = new[]
        {
            new AccessUnitType("intrusion.panel", "Intrusion Panel", MapItemKind.Panel, false,
                new[] { S("panel.normal", "Normal", MapLook.Normal), S("panel.trouble", "Trouble", MapLook.Trouble, "Warning"), S("panel.alarm", "Alarm", MapLook.Alarm, "Error"),
                    S("panel.offline", "Not Connected", MapLook.Trouble, "Warning") },
                new[] { C("panel.armall", "Arm All Areas", "Arm All Areas", 1), C("panel.disarmall", "Disarm All Areas", "Disarm All Areas", 2) },
                new[] { PanelEventKind.PanelOnline, PanelEventKind.PanelOffline, PanelEventKind.PanelTrouble, PanelEventKind.PanelTroubleCleared }),

            new AccessUnitType("intrusion.area", "Intrusion Area", MapItemKind.Area, false,
                new[] { S("area.disarmed", "Disarmed", MapLook.Normal), S("area.parton", "Part On", MapLook.Armed), S("area.allon", "All On", MapLook.Armed),
                    S("area.alarm", "Alarm", MapLook.Alarm, "Error") },
                // A map's menu is the same whatever the area's state (XProtect fixes it with the configuration),
                // so it lists everything an area can be asked; what does not apply now is refused with the reason.
                new[]
                {
                    C("area.disarm", "Disarm", "Disarm", 1), C("area.allon", "All On", "All On · Delay", 2), C("area.parton", "Part On", "Part On · Delay", 3),
                    C("area.alloninstant", "All On · Instant", "All On · Instant", 4), C("area.partoninstant", "Part On · Instant", "Part On · Instant", 5),
                    C("area.silence", "Silence Bells", "Silence Bells", 6), C("area.reset", "Reset Sensors", "Reset Sensors", 7), C("area.clearmemory", "Clear Alarm Memory", "Clear Alarm Memory", 8),
                },
                new[] { PanelEventKind.AreaAllOn, PanelEventKind.AreaPartOn, PanelEventKind.AreaDisarmed }),

            new AccessUnitType("intrusion.point", "Intrusion Point", MapItemKind.Point, false,
                new[] { S("point.normal", "Normal", MapLook.Normal), S("point.faulted", "Faulted", MapLook.Open), S("point.bypassed", "Bypassed", MapLook.Bypassed),
                    S("point.trouble", "Trouble", MapLook.Trouble, "Warning"), S("point.alarm", "Alarm", MapLook.Alarm, "Error") },
                new[] { C("point.bypass", "Bypass", "Bypass", 1), C("point.unbypass", "Unbypass", "Unbypass", 2) },
                new[] { PanelEventKind.PointAlarm, PanelEventKind.PointTrouble, PanelEventKind.PointFaulted, PanelEventKind.PointRestored, PanelEventKind.PointBypassed, PanelEventKind.PointUnbypassed }),

            new AccessUnitType("intrusion.door", "Door", MapItemKind.Door, true,
                new[] { S("door.locked", "Locked", MapLook.Normal, "DoorStateLocked"), S("door.unlocked", "Unlocked", MapLook.Open, "DoorStateUnlocked"),
                    S("door.cycling", "Cycling", MapLook.Open, "DoorStateUnlocked"), S("door.secured", "Secured", MapLook.Armed, "DoorStateLocked"),
                    S("door.trouble", "Trouble", MapLook.Trouble, "Warning") },
                new[] { C("door.cycle", "Cycle", "Cycle", 1), C("door.unlock", "Unlock", "Unlock", 2), C("door.lock", "Lock", "Lock", 3), C("door.secure", "Secure", "Secure", 4),
                    C("door.endsecure", "End Secure", "End Secure", 5) },
                new[] { PanelEventKind.DoorCycled, PanelEventKind.DoorUnlocked, PanelEventKind.DoorLocked, PanelEventKind.DoorSecured, PanelEventKind.DoorTrouble }),

            new AccessUnitType("intrusion.output", "Intrusion Output", MapItemKind.Output, false,
                new[] { S("output.off", "Off", MapLook.Normal), S("output.on", "On", MapLook.Active) },
                new[] { C("output.on", "Turn On", "Turn On", 1), C("output.off", "Turn Off", "Turn Off", 2) },
                new[] { PanelEventKind.OutputOn, PanelEventKind.OutputOff }),

            new AccessUnitType("intrusion.device", "Keypad or Module", MapItemKind.Device, false,
                new[] { S("device.normal", "Normal", MapLook.Normal), S("device.notanswering", "Not Answering", MapLook.Trouble, "Warning"),
                    S("device.tampered", "Tampered", MapLook.Trouble, "Warning"), S("device.trouble", "Trouble", MapLook.Trouble, "Warning") },
                Array.Empty<AccessCommandType>(),
                new[] { PanelEventKind.DeviceTrouble, PanelEventKind.DeviceRestored }),
        };

        /// <summary>The state every kind of unit can also be in: its panel is not connected.</summary>
        public static AccessStateType Unknown { get; } = S(UnknownStateId, "Not Known", MapLook.Normal, "Disabled");

        public static AccessUnitType TypeOf(MapItemKind kind) => UnitTypes.First(t => t.Kind == kind);

        /// <summary>
        /// Every id the configuration for a site holds, in the order it is built: states, commands, events,
        /// unit types, the server's type and the server, then the units. XProtect refuses a configuration
        /// in which any two are the same, whatever kinds of element they are.
        /// </summary>
        public static IReadOnlyList<string> ElementIds(SiteSnapshot snapshot)
        {
            var ids = new List<string> { UnknownStateId, ConnectedStateId, NotConnectedStateId };
            foreach (AccessUnitType type in UnitTypes)
            {
                ids.AddRange(type.States.Select(s => s.Id));
                ids.AddRange(type.Commands.Select(c => c.Id));
                ids.AddRange(type.Events.Select(EventTypeId));
                ids.Add(type.Id);
            }

            ids.Add(ServerTypeId);
            ids.Add(ServerId);
            ids.AddRange(Units(snapshot).Select(u => u.Id));
            return ids;
        }

        /// <summary>Every unit the site has, parents before their children.</summary>
        public static IReadOnlyList<AccessUnit> Units(SiteSnapshot snapshot)
        {
            if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));

            var units = new List<AccessUnit>();
            foreach (PanelState panel in snapshot.Panels)
            {
                string id = panel.Id.ToString("N");
                string panelKey = "p:" + id;
                units.Add(new AccessUnit(panelKey, UnitNames.Panel(panel.Name), TypeOf(MapItemKind.Panel).Id, string.Empty, IconKey(MapItemKind.Panel, MapLook.Normal),
                    Details(("Name", panel.Name), ("Model", panel.Model == PanelModel.Unknown ? string.Empty : panel.Model.ToString()))));

                foreach (AreaState area in panel.Areas)
                {
                    string areaKey = "a:" + id + ":" + area.Number;
                    units.Add(new AccessUnit(areaKey, UnitNames.Area(area.Number, area.Name), TypeOf(MapItemKind.Area).Id, panelKey, IconKey(MapItemKind.Area, MapLook.Normal),
                        Details(("Name", area.Name), ("Area", NumberText(area.Number)), ("Panel", panel.Name))));
                    foreach (PointState point in area.Points)
                    {
                        units.Add(new AccessUnit(areaKey + ":" + point.Number, UnitNames.Point(point.Number, point.Name), TypeOf(MapItemKind.Point).Id, areaKey,
                            PointIconKey(point.Kind, MapLook.Normal),
                            Details(("Name", point.Name), ("Point", NumberText(point.Number)), ("Area", UnitNames.Area(area.Number, area.Name)), ("Device Type", PointKinds.Name(point.Kind)), ("Panel", panel.Name))));
                    }
                }

                foreach (DoorState door in panel.Doors ?? Array.Empty<DoorState>())
                {
                    units.Add(new AccessUnit("d:" + id + ":" + door.Number, UnitNames.Door(door.Number, door.Name), TypeOf(MapItemKind.Door).Id, panelKey, IconKey(MapItemKind.Door, MapLook.Normal),
                        Details(("Name", door.Name), ("Door", NumberText(door.Number)), ("Panel", panel.Name))));
                }

                foreach (OutputState output in panel.Outputs ?? Array.Empty<OutputState>())
                {
                    units.Add(new AccessUnit("o:" + id + ":" + output.Number, UnitNames.Output(output.Number, output.Name), TypeOf(MapItemKind.Output).Id, panelKey, IconKey(MapItemKind.Output, MapLook.Normal),
                        Details(("Name", output.Name), ("Output", NumberText(output.Number)), ("Panel", panel.Name))));
                }

                foreach (PanelDevice device in panel.Devices ?? Array.Empty<PanelDevice>())
                {
                    units.Add(new AccessUnit("v:" + id + ":" + device.Number, device.Name, TypeOf(MapItemKind.Device).Id, panelKey, DeviceIconKey(device, MapLook.Normal),
                        Details(("Name", device.Name), ("Panel", panel.Name))));
                }
            }

            return units;
        }

        /// <summary>A unit's details, leaving out any with nothing to show.</summary>
        private static IReadOnlyList<KeyValuePair<string, string>> Details(params (string Label, string Value)[] details) =>
            details.Where(d => !string.IsNullOrWhiteSpace(d.Value)).Select(d => new KeyValuePair<string, string>(d.Label, d.Value.Trim())).ToList();

        private static string NumberText(int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// The name of the unit an event happened to, as XProtect shows that unit: "P14 - Loading Dock Door",
        /// "A2 - Warehouse", the panel's name. Alarms list it as their source.
        /// </summary>
        public static string UnitName(PanelEvent e) => UnitNames.Of(e);

        private static readonly string[] StateDetailOrder = { "Panel", "Area", "Device Type", "Model" };

        /// <summary>
        /// For each unit, what XProtect's Access Control tab lists beside its state: its panel, a point's
        /// area and kind of device, a panel's model. Its name and number are left out: the tab shows the
        /// unit's name, which holds its number ("P14 - Loading Dock Door"), above them.
        /// </summary>
        public static IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<string, string>>> StateDetails(SiteSnapshot snapshot)
        {
            string areaType = TypeOf(MapItemKind.Area).Id;
            var details = new Dictionary<string, IReadOnlyList<KeyValuePair<string, string>>>();
            foreach (AccessUnit unit in Units(snapshot))
            {
                details[unit.Id] = (unit.Details ?? Array.Empty<KeyValuePair<string, string>>())
                    .Where(d => Array.IndexOf(StateDetailOrder, d.Key) >= 0 && !(d.Key == "Area" && unit.TypeId == areaType))
                    .OrderBy(d => Array.IndexOf(StateDetailOrder, d.Key))
                    .ToList();
            }

            return details;
        }

        /// <summary>How every unit stands now.</summary>
        public static IReadOnlyList<AccessUnitState> States(SiteSnapshot snapshot)
        {
            if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));

            var states = new List<AccessUnitState>();
            AccessUnitState Make(MapItemKind kind, string unitId, string stateId)
            {
                AccessStateType state = TypeOf(kind).States.FirstOrDefault(s => s.Id == stateId) ?? Unknown;
                return new AccessUnitState(unitId, state.Id, IconKey(kind, state.Look));
            }

            foreach (PanelState panel in snapshot.Panels)
            {
                string id = panel.Id.ToString("N");
                bool online = panel.Connection == ConnectionState.Online;
                bool alarm = panel.WorstStatus == PointStatus.Alarm;
                bool trouble = (panel.Troubles?.Count ?? 0) > 0 || panel.DevicesWithProblems > 0;
                states.Add(Make(MapItemKind.Panel, "p:" + id, !online ? "panel.offline" : alarm ? "panel.alarm" : trouble ? "panel.trouble" : "panel.normal"));

                // While the panel is not connected, nobody knows how its parts stand.
                string Or(string known) => online ? known : UnknownStateId;

                foreach (AreaState area in panel.Areas)
                {
                    string areaKey = "a:" + id + ":" + area.Number;
                    states.Add(Make(MapItemKind.Area, areaKey, Or(area.WorstStatus == PointStatus.Alarm ? "area.alarm"
                        : area.ArmState == ArmState.AllOn ? "area.allon" : area.ArmState == ArmState.PartOn ? "area.parton" : "area.disarmed")));

                    foreach (PointState point in area.Points)
                    {
                        string state = point.Status switch
                        {
                            PointStatus.Alarm => "point.alarm",
                            PointStatus.Trouble => "point.trouble",
                            PointStatus.Bypassed => "point.bypassed",
                            PointStatus.Faulted => "point.faulted",
                            _ => "point.normal",
                        };
                        AccessUnitState made = Make(MapItemKind.Point, areaKey + ":" + point.Number, Or(state));
                        AccessStateType shown = TypeOf(MapItemKind.Point).States.FirstOrDefault(s => s.Id == made.StateTypeId) ?? Unknown;
                        states.Add(made with { IconKey = PointIconKey(point.Kind, shown.Look) });
                    }
                }

                foreach (DoorState door in panel.Doors ?? Array.Empty<DoorState>())
                {
                    string state = door.Mode switch
                    {
                        DoorMode.Unlocked => "door.unlocked",
                        DoorMode.Cycling => "door.cycling",
                        DoorMode.Secured => "door.secured",
                        DoorMode.Trouble => "door.trouble",
                        _ => "door.locked",
                    };
                    states.Add(Make(MapItemKind.Door, "d:" + id + ":" + door.Number, Or(state)));
                }

                foreach (OutputState output in panel.Outputs ?? Array.Empty<OutputState>())
                {
                    states.Add(Make(MapItemKind.Output, "o:" + id + ":" + output.Number, Or(output.IsOn ? "output.on" : "output.off")));
                }

                foreach (PanelDevice device in panel.Devices ?? Array.Empty<PanelDevice>())
                {
                    string state = !device.Answering ? "device.notanswering" : device.Tampered ? "device.tampered" : device.Trouble ? "device.trouble" : "device.normal";
                    AccessUnitState made = Make(MapItemKind.Device, "v:" + id + ":" + device.Number, Or(state));
                    AccessStateType shown = TypeOf(MapItemKind.Device).States.FirstOrDefault(s => s.Id == made.StateTypeId) ?? Unknown;
                    states.Add(made with { IconKey = DeviceIconKey(device, shown.Look) });
                }
            }

            return states;
        }

        /// <summary>
        /// The unit an event happened to, and the event as XProtect Access is told it. Null for an
        /// event no unit is listed for.
        /// </summary>
        /// <summary>
        /// The id this plugin gives the access control unit an event happened on: its point ("a:{panel}:{area}:{point}"),
        /// area ("a:{panel}:{area}"), door, output, keypad or module, or the panel ("p:{panel}").
        /// </summary>
        public static string UnitKey(PanelEvent e)
        {
            if (e is null) throw new ArgumentNullException(nameof(e));
            string id = e.PanelId.ToString("N");
            return e.IsAboutDoor ? "d:" + id + ":" + e.PointNumber
                : e.IsAboutOutput ? "o:" + id + ":" + e.PointNumber
                : e.IsAboutDevice ? "v:" + id + ":" + e.PointNumber
                : e.PointNumber > 0 ? "a:" + id + ":" + e.AreaNumber + ":" + e.PointNumber
                : e.AreaNumber > 0 ? "a:" + id + ":" + e.AreaNumber
                : "p:" + id;
        }

        public static AccessEvent? EventFor(PanelEvent e)
        {
            if (e is null) throw new ArgumentNullException(nameof(e));

            string unit = UnitKey(e);

            string what = EventCatalog.Of(e.Kind).Name;
            string message = e.By.Length > 0 ? what + " · By " + e.By : what;

            // The event's own number keeps it apart from every other. One not numbered yet gets a fresh id.
            string eventId = e.Number > 0 ? "e" + e.Number : Guid.NewGuid().ToString("N");
            // Where it happened, beside the event in XProtect: its panel, area and the part itself, named as they are everywhere.
            IReadOnlyList<KeyValuePair<string, string>> details = Details(
                ("Panel", UnitNames.Panel(e.PanelName)),
                ("Area", UnitNames.AreaOf(e)),
                (e.NumberedAs.Length > 0 ? e.NumberedAs : "Point", e.PointNumber > 0 ? UnitNames.Of(e) : string.Empty),
                ("By", e.By));
            return new AccessEvent(eventId, EventTypeId(e.Kind), unit, e.At, message, Details: details);
        }

        /// <summary>
        /// What an operator's command asks of the panel, worked out as the Workspace works out its
        /// actions, from how things stand now. Without a request, the reason it cannot be done.
        /// </summary>
        public static (PanelRequest? Request, string Refusal) Command(SiteSnapshot snapshot, string unitId, string commandTypeId)
        {
            if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));

            AccessCommandType? command = UnitTypes.SelectMany(t => t.Commands).FirstOrDefault(c => c.Id == commandTypeId);
            if (command == null) return (null, "This command is not known.");

            RowAction? action = WorkspaceActions.For(snapshot, unitId ?? string.Empty).FirstOrDefault(a => a.Label == command.Label);
            if (action != null) return (action.Request, string.Empty);

            string[] parts = (unitId ?? string.Empty).Split(':');
            PanelState? panel = parts.Length >= 2 && Guid.TryParseExact(parts[1], "N", out Guid panelId) ? snapshot.Panels.FirstOrDefault(p => p.Id == panelId) : null;
            if (panel == null) return (null, "The panel is not known.");
            if (panel.Connection != ConnectionState.Online) return (null, "The panel is not connected.");
            return (null, Reason(panel, parts, command) ?? command.Name + " does not apply to how it stands now.");
        }

        /// <summary>Why a command from a map's menu does not apply right now, in the words an operator would use.</summary>
        private static string? Reason(PanelState panel, string[] parts, AccessCommandType command)
        {
            int Number(int i) => parts.Length > i && int.TryParse(parts[i], out int n) ? n : 0;
            string id = command.Id.Substring("command.".Length);

            switch (parts[0])
            {
                case "p":
                    return id == "panel.armall" ? "Every area is already armed." : id == "panel.disarmall" ? "Every area is already disarmed." : null;
                case "a" when parts.Length == 3:
                {
                    AreaState? area = panel.Areas.FirstOrDefault(a => a.Number == Number(2));
                    if (area == null) return "The area is not known.";
                    string name = UnitNames.Area(area.Number, area.Name);
                    switch (id)
                    {
                        case "area.disarm": return name + " is already disarmed.";
                        case "area.allon":
                        case "area.parton":
                        case "area.alloninstant":
                        case "area.partoninstant": return name + " is already armed. Disarm it first.";
                        case "area.silence":
                        case "area.reset": return "Nothing in " + name + " is in alarm or trouble.";
                        case "area.clearmemory": return name + " has no alarm memory to clear.";
                        default: return null;
                    }
                }

                case "a":
                {
                    PointState? point = panel.Areas.FirstOrDefault(a => a.Number == Number(2))?.Points.FirstOrDefault(p => p.Number == Number(3));
                    string name = UnitNames.Point(Number(3), point?.Name);
                    return id == "point.bypass" ? name + " is already bypassed." : id == "point.unbypass" ? name + " is not bypassed." : null;
                }

                case "d":
                {
                    DoorState? door = panel.Doors?.FirstOrDefault(d => d.Number == Number(2));
                    if (door == null) return "The door is not known.";
                    string name = UnitNames.Door(door.Number, door.Name);
                    if (door.Mode == DoorMode.Trouble) return name + " is in trouble: its controller is not answering the panel.";
                    return name + " is " + WorkspaceTree.DoorText(door.Mode).ToLowerInvariant() + ".";
                }

                case "o":
                {
                    string name = UnitNames.Output(Number(2), panel.Outputs?.FirstOrDefault(o => o.Number == Number(2))?.Name);
                    return id == "output.on" ? name + " is already on." : id == "output.off" ? name + " is already off." : null;
                }

                default:
                    return null;
            }
        }
    }
}
