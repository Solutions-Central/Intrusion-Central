using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Alarms
{
    /// <summary>A condition an alarm definition raises an alarm for, on one unit: "point 14 of area 2 is in alarm".</summary>
    /// <param name="UnitId">The unit as the plugin names it to XProtect Access ("a:{panel}:{area}:{point}", "p:{panel}", …).</param>
    public sealed record AlarmCondition(Guid PanelId, string UnitId, PanelEventKind Kind);

    /// <summary>An alarm open in XProtect: only what deciding whether to close it looks at.</summary>
    /// <param name="Name">The alarm's name: for an alarm raised by a definition, the definition's name.</param>
    /// <param name="Message">The event's message: "Point Alarm", or "Point Alarm · By Front Desk".</param>
    /// <param name="SourceId">The XProtect Access unit it is on.</param>
    /// <param name="State">XProtect's alarm state number: 1 New, 4 In progress, 9 On hold, 11 Closed.</param>
    public sealed record OpenAlarm(Guid Id, string Name, string Message, Guid SourceId, int State);

    /// <summary>
    /// When an alarm from the plugin's definitions closes: only when the panel itself reports that very condition
    /// over, on the same unit, as the panel's reported state shows it (the user's rule, 2026-12-08: "Alarms should
    /// never clear themselves unless done so by the panel. When that happens, the alarm in XProtect should close as
    /// well."). Nothing else closes one: no time-outs, no restore of a circuit while the panel still reports alarm,
    /// and XProtect's own auto-close stays off.
    ///   Point Alarm     the point out of Alarm (to any other status)
    ///   Point Trouble   the point out of Trouble
    ///   Point Bypassed  the point no longer bypassed
    ///   Door Trouble    the door out of Trouble
    ///   Device Trouble  the device with nothing wrong
    ///   Panel Trouble   the panel with no trouble left (troubles are not told apart in the alarm, so none closes early)
    ///   Panel Offline   the panel online again
    /// Points, doors, devices and panel troubles are judged only while the panel was online in both readings: a
    /// panel that is not reporting says nothing about them.
    /// </summary>
    public static class AlarmClosing
    {
        public const int ClosedState = 11;

        /// <summary>The conditions the panel reports over between two readings of it. Before may be null (not read yet): nothing is then over.</summary>
        public static IReadOnlyList<AlarmCondition> Ended(PanelState? before, PanelState after)
        {
            if (after is null) throw new ArgumentNullException(nameof(after));
            var ended = new List<AlarmCondition>();
            if (before == null || before.Id != after.Id) return ended;

            string id = after.Id.ToString("N");
            bool wasOnline = before.Connection == ConnectionState.Online;
            bool isOnline = after.Connection == ConnectionState.Online;
            if (!wasOnline && isOnline) ended.Add(new AlarmCondition(after.Id, "p:" + id, PanelEventKind.PanelOffline));
            if (!wasOnline || !isOnline) return ended;

            var oldPoints = new Dictionary<(int Area, int Point), PointStatus>();
            foreach (AreaState area in before.Areas)
            {
                foreach (PointState point in area.Points) oldPoints[(area.Number, point.Number)] = point.Status;
            }

            foreach (AreaState area in after.Areas)
            {
                foreach (PointState point in area.Points)
                {
                    if (!oldPoints.TryGetValue((area.Number, point.Number), out PointStatus was) || was == point.Status) continue;
                    string unit = "a:" + id + ":" + area.Number + ":" + point.Number;
                    if (was == PointStatus.Alarm) ended.Add(new AlarmCondition(after.Id, unit, PanelEventKind.PointAlarm));
                    if (was == PointStatus.Trouble) ended.Add(new AlarmCondition(after.Id, unit, PanelEventKind.PointTrouble));
                    if (was == PointStatus.Bypassed) ended.Add(new AlarmCondition(after.Id, unit, PanelEventKind.PointBypassed));
                }
            }

            if (before.Doors != null && after.Doors != null)
            {
                foreach (DoorState door in after.Doors)
                {
                    DoorState? was = before.Doors.FirstOrDefault(d => d.Number == door.Number);
                    if (was != null && was.Mode == DoorMode.Trouble && door.Mode != DoorMode.Trouble) ended.Add(new AlarmCondition(after.Id, "d:" + id + ":" + door.Number, PanelEventKind.DoorTrouble));
                }
            }

            if (before.Devices != null && after.Devices != null)
            {
                foreach (PanelDevice device in after.Devices)
                {
                    PanelDevice? was = before.Devices.FirstOrDefault(d => d.Number == device.Number);
                    if (was != null && was.HasProblem && !device.HasProblem) ended.Add(new AlarmCondition(after.Id, "v:" + id + ":" + device.Number, PanelEventKind.DeviceTrouble));
                }
            }

            if (before.Troubles != null && after.Troubles != null && before.Troubles.Count > 0 && after.Troubles.Count == 0)
            {
                ended.Add(new AlarmCondition(after.Id, "p:" + id, PanelEventKind.PanelTrouble));
            }

            return ended;
        }

        /// <summary>
        /// Whether this open alarm is the one the condition raised: not closed, raised by the panel's definition for
        /// the condition's category (by its name as it is now), on the condition's unit, for the condition's kind of event.
        /// </summary>
        /// <param name="definitionName">The name the panel's definition for the condition's category has now.</param>
        /// <param name="unitObjectId">XProtect's id for the condition's unit.</param>
        public static bool Closes(AlarmCondition ended, OpenAlarm alarm, string definitionName, Guid unitObjectId)
        {
            if (ended is null) throw new ArgumentNullException(nameof(ended));
            if (alarm is null) throw new ArgumentNullException(nameof(alarm));
            if (alarm.State == ClosedState || unitObjectId == Guid.Empty || alarm.SourceId != unitObjectId) return false;
            if (!string.Equals(alarm.Name, definitionName, StringComparison.Ordinal)) return false;

            string kind = EventCatalog.Of(ended.Kind).Name;
            string message = alarm.Message ?? string.Empty;
            return message == kind || message.StartsWith(kind + " · ", StringComparison.Ordinal);
        }

        /// <summary>What the alarm says when it is closed, so an operator can tell why.</summary>
        public static string Reason(PanelEventKind kind)
        {
            switch (kind)
            {
                case PanelEventKind.PointAlarm: return "Closed by Intrusion: the panel reports the point out of alarm.";
                case PanelEventKind.PointTrouble: return "Closed by Intrusion: the panel reports the point out of trouble.";
                case PanelEventKind.PointBypassed: return "Closed by Intrusion: the panel reports the point unbypassed.";
                case PanelEventKind.DoorTrouble: return "Closed by Intrusion: the panel reports the door out of trouble.";
                case PanelEventKind.DeviceTrouble: return "Closed by Intrusion: the panel reports the device restored.";
                case PanelEventKind.PanelTrouble: return "Closed by Intrusion: the panel reports its troubles cleared.";
                case PanelEventKind.PanelOffline: return "Closed by Intrusion: the panel is online again.";
                default: return "Closed by Intrusion: the panel reports it over.";
            }
        }
    }
}
