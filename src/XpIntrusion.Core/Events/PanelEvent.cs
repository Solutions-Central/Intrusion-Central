using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Events
{
    /// <summary>The things that happen on a panel that are worth a line in the history.</summary>
    public enum PanelEventKind
    {
        PanelOnline = 1,
        PanelOffline,
        AreaAllOn,
        AreaPartOn,
        AreaDisarmed,
        PointAlarm,
        PointTrouble,
        PointFaulted,
        PointRestored,
        PointBypassed,
        PointUnbypassed,
        OutputOn,
        OutputOff,

        /// <summary>The door let one person through: it unlocked for a few seconds.</summary>
        DoorCycled,
        DoorUnlocked,

        /// <summary>The door is back to locked, from held unlocked, secured or trouble.</summary>
        DoorLocked,
        DoorSecured,
        DoorTrouble,

        /// <summary>Something is wrong with the panel itself: its mains power, its battery, its phone line. Which, is in the event's point name.</summary>
        PanelTrouble,
        PanelTroubleCleared,

        /// <summary>
        /// A keypad or module on the panel's bus has a problem: it stopped answering, it was tampered
        /// with, or it reports trouble. Its number rides in the point number; which problem, in the
        /// point name ("Keypad 2 · Not Answering").
        /// </summary>
        DeviceTrouble,
        DeviceRestored,
    }

    /// <summary>How much an event asks of the operator. Only <see cref="Alarm"/> is loud on screen.</summary>
    public enum EventLevel
    {
        Routine = 0,
        Attention,
        Alarm,
    }

    /// <summary>One thing that happened, as it is kept and shown.</summary>
    /// <param name="Number">Given by the Event Server, counting up. Zero until the history has taken the event in.</param>
    /// <param name="AreaNumber">The area it happened in, or zero for an event about the panel itself.</param>
    /// <param name="PointNumber">
    /// The point it happened on, or zero for an event about an area or the panel. For an event about
    /// an output or a door, which belong to the panel and not to an area, this is the output's or the
    /// door's number and <paramref name="PointName"/> its name: the kind says which it is.
    /// </param>
    /// <param name="By">
    /// Who did it. The XProtect user who asked for it, when it followed something an operator asked
    /// the panel to do from here. Otherwise who the panel's own log says did it: one of the panel's
    /// users at a keypad or with a card, or "Automation" for another system. Empty when neither is
    /// known: what a panel does by itself has no name. Arming with an exit delay is only written into
    /// the panel's log once the delay has run out, after the event has been recorded; the name is put
    /// on the event then, if it has none.
    /// </param>
    public sealed record PanelEvent(
        long Number,
        DateTimeOffset At,
        PanelEventKind Kind,
        Guid PanelId,
        string PanelName,
        int AreaNumber,
        string AreaName,
        int PointNumber,
        string PointName,
        string By = "")
    {
        /// <summary>
        /// How many events this one stands for. One for an event as it happened. Reports over months are
        /// worked out from the days' rollups, where one stands for all of a kind on the same thing in
        /// the same hour or day (see Reports.ReportRollup). Never sent or saved: only reports read it.
        /// </summary>
        public int Weight { get; init; } = 1;

        /// <summary>What it happened to, most specific first: the point, output or door, else the area, else the panel.</summary>
        public string Subject => PointNumber > 0 ? PointName : AreaNumber > 0 ? AreaName : PointName.Length > 0 ? PointName : PanelName;

        public bool IsAboutOutput => EventCatalog.IsAboutOutput(Kind);

        public bool IsAboutDoor => EventCatalog.IsAboutDoor(Kind);

        public bool IsAboutDevice => EventCatalog.IsAboutDevice(Kind);

        /// <summary>"Point", "Output", "Door" or "Device": what <see cref="PointNumber"/> is the number of. Empty when it is none.</summary>
        public string NumberedAs => PointNumber <= 0 ? string.Empty : IsAboutOutput ? "Output" : IsAboutDoor ? "Door" : IsAboutDevice ? "Device" : "Point";
    }

    /// <summary>The name, level and XProtect id of every kind of event. The ids must never change once released.</summary>
    public static class EventCatalog
    {
        public sealed class Entry
        {
            internal Entry(PanelEventKind kind, string id, string name, EventLevel level)
            {
                Kind = kind;
                Id = new Guid(id);
                Name = name;
                Level = level;
            }

            public PanelEventKind Kind { get; }

            /// <summary>The event type's id in XProtect, which rules and alarm definitions refer to.</summary>
            public Guid Id { get; }

            public string Name { get; }

            public EventLevel Level { get; }
        }

        public static IReadOnlyList<Entry> All { get; } = new[]
        {
            new Entry(PanelEventKind.PointAlarm, "e568ccbb-4310-4648-9bce-d7e11dae238a", "Point Alarm", EventLevel.Alarm),
            new Entry(PanelEventKind.PointTrouble, "44db6d00-a933-4b93-bb48-55694ae7cbfd", "Point Trouble", EventLevel.Attention),
            new Entry(PanelEventKind.PointFaulted, "8b37fced-9a9a-44e1-970c-65c91cda71d7", "Point Faulted", EventLevel.Routine),
            new Entry(PanelEventKind.PointRestored, "48efc46e-0c7b-4def-a913-e2d7b77e8809", "Point Restored", EventLevel.Routine),
            new Entry(PanelEventKind.PointBypassed, "bf7b1ec2-2cda-4f9d-9130-87bd5d235c79", "Point Bypassed", EventLevel.Routine),
            new Entry(PanelEventKind.PointUnbypassed, "a87dccff-8974-46a4-90ee-b65f267e78fc", "Point Unbypassed", EventLevel.Routine),
            new Entry(PanelEventKind.AreaAllOn, "f6f83110-eb61-48f0-a37a-ad5b38d6d2a8", "Area All On", EventLevel.Routine),
            new Entry(PanelEventKind.AreaPartOn, "a293f412-882a-478c-8abb-ded7c023c854", "Area Part On", EventLevel.Routine),
            new Entry(PanelEventKind.AreaDisarmed, "8d1a4c3b-6515-421e-9944-97f974b8c9b3", "Area Disarmed", EventLevel.Routine),
            new Entry(PanelEventKind.PanelOnline, "8188fddf-0017-4af3-ae4f-459f35d6f531", "Panel Online", EventLevel.Routine),
            new Entry(PanelEventKind.PanelOffline, "e40a7bad-62c0-4a8b-995a-6df58bd36981", "Panel Offline", EventLevel.Attention),
            new Entry(PanelEventKind.OutputOn, "eba00d8d-12f9-438c-b205-b090ef045e2e", "Output On", EventLevel.Routine),
            new Entry(PanelEventKind.OutputOff, "fe11bcc7-b021-4898-9ed3-89f80d863c8c", "Output Off", EventLevel.Routine),
            new Entry(PanelEventKind.DoorCycled, "4f5f7570-6ffa-4c01-9d60-16c3c6dee528", "Door Cycled", EventLevel.Routine),
            new Entry(PanelEventKind.DoorUnlocked, "e025716a-73a0-4689-87c8-4338c8c9370f", "Door Unlocked", EventLevel.Routine),
            new Entry(PanelEventKind.DoorLocked, "4d4c14be-2cea-4b1f-b6d2-bdef3cf7bbcd", "Door Locked", EventLevel.Routine),
            new Entry(PanelEventKind.DoorSecured, "d21113d4-d6f5-4629-ada3-9b2811eaf036", "Door Secured", EventLevel.Routine),
            new Entry(PanelEventKind.DoorTrouble, "7dbcb09c-d97c-4673-8c13-8420c55af647", "Door Trouble", EventLevel.Attention),
            new Entry(PanelEventKind.PanelTrouble, "f80a75cf-76ea-4b8d-a934-a527792aab75", "Panel Trouble", EventLevel.Attention),
            new Entry(PanelEventKind.PanelTroubleCleared, "f9851888-82a6-4f5c-ba45-75ee2c9a72ea", "Panel Trouble Cleared", EventLevel.Routine),
            new Entry(PanelEventKind.DeviceTrouble, "3b0f6d52-8e44-4c1e-9a7d-5f2c61b8e0a4", "Device Trouble", EventLevel.Attention),
            new Entry(PanelEventKind.DeviceRestored, "c7a91e08-2d53-4b6f-8e1a-94d0f3b52c17", "Device Restored", EventLevel.Routine),
        };

        public static Entry Of(PanelEventKind kind) => All.First(e => e.Kind == kind);

        public static bool IsAboutDevice(PanelEventKind kind) => kind == PanelEventKind.DeviceTrouble || kind == PanelEventKind.DeviceRestored;

        public static bool IsAboutOutput(PanelEventKind kind) => kind == PanelEventKind.OutputOn || kind == PanelEventKind.OutputOff;

        public static bool IsAboutDoor(PanelEventKind kind) =>
            kind == PanelEventKind.DoorCycled || kind == PanelEventKind.DoorUnlocked || kind == PanelEventKind.DoorLocked
            || kind == PanelEventKind.DoorSecured || kind == PanelEventKind.DoorTrouble;

        /// <summary>The event a door moving into a mode is.</summary>
        public static PanelEventKind OfDoor(DoorMode mode)
        {
            switch (mode)
            {
                case DoorMode.Cycling: return PanelEventKind.DoorCycled;
                case DoorMode.Unlocked: return PanelEventKind.DoorUnlocked;
                case DoorMode.Secured: return PanelEventKind.DoorSecured;
                case DoorMode.Trouble: return PanelEventKind.DoorTrouble;
                default: return PanelEventKind.DoorLocked;
            }
        }
    }

    /// <summary>Works out what happened between two readings of the site.</summary>
    public static class EventDeriver
    {
        /// <summary>
        /// The events that turn <paramref name="before"/> into <paramref name="after"/>. Areas and points are
        /// only compared while the panel was online in both: what a panel shows when it comes back is where
        /// things stand now, not something that happened at that moment.
        /// </summary>
        public static IReadOnlyList<PanelEvent> Between(SiteSnapshot before, SiteSnapshot after, DateTimeOffset at)
        {
            if (before is null) throw new ArgumentNullException(nameof(before));
            if (after is null) throw new ArgumentNullException(nameof(after));

            var events = new List<PanelEvent>();
            Dictionary<Guid, PanelState> olds = ById(before);
            foreach (PanelState panel in after.Panels)
            {
                olds.TryGetValue(panel.Id, out PanelState? old);

                // The hub hands on a panel that has not changed as the very same object: nothing can have happened on it.
                if (ReferenceEquals(old, panel)) continue;
                bool wasOnline = old?.Connection == ConnectionState.Online;
                bool isOnline = panel.Connection == ConnectionState.Online;

                if (isOnline != wasOnline)
                {
                    events.Add(new PanelEvent(0, at, isOnline ? PanelEventKind.PanelOnline : PanelEventKind.PanelOffline,
                        panel.Id, panel.Name, 0, string.Empty, 0, string.Empty));
                    continue;
                }

                if (!isOnline || old == null) continue;

                var oldAreas = new Dictionary<int, AreaState>();
                var oldPoints = new Dictionary<int, PointState>();
                foreach (AreaState area in old.Areas)
                {
                    oldAreas[area.Number] = area;
                    foreach (PointState point in area.Points) oldPoints[point.Number] = point;
                }

                foreach (AreaState area in panel.Areas)
                {
                    if (oldAreas.TryGetValue(area.Number, out AreaState? oldArea) && oldArea.ArmState != area.ArmState)
                    {
                        PanelEventKind kind = area.ArmState == ArmState.AllOn ? PanelEventKind.AreaAllOn
                            : area.ArmState == ArmState.PartOn ? PanelEventKind.AreaPartOn
                            : PanelEventKind.AreaDisarmed;
                        // Who the panel says did it, when it said. The Event Server puts an operator's name over it when the change was asked for from XProtect.
                        events.Add(new PanelEvent(0, at, kind, panel.Id, panel.Name, area.Number, area.Name, 0, string.Empty, area.ChangedBy));
                    }

                    foreach (PointState point in area.Points)
                    {
                        // A point seen for the first time has no earlier state to have changed from.
                        if (!oldPoints.TryGetValue(point.Number, out PointState? oldPoint) || oldPoint.Status == point.Status) continue;

                        PanelEventKind kind = point.Status switch
                        {
                            PointStatus.Alarm => PanelEventKind.PointAlarm,
                            PointStatus.Trouble => PanelEventKind.PointTrouble,
                            PointStatus.Faulted => PanelEventKind.PointFaulted,
                            PointStatus.Bypassed => PanelEventKind.PointBypassed,
                            _ => oldPoint.Status == PointStatus.Bypassed ? PanelEventKind.PointUnbypassed : PanelEventKind.PointRestored,
                        };
                        events.Add(new PanelEvent(0, at, kind, panel.Id, panel.Name, area.Number, area.Name, point.Number, point.Name, point.ChangedBy));
                    }
                }

                // What is wrong with the panel itself. Which trouble it is rides where a point's name would,
                // with no point number: it is about the panel. Nothing is said when the earlier reading had no word on it.
                if (old.Troubles != null && panel.Troubles != null)
                {
                    foreach (string trouble in panel.Troubles.Where(t => !old.Troubles.Contains(t)))
                    {
                        events.Add(new PanelEvent(0, at, PanelEventKind.PanelTrouble, panel.Id, panel.Name, 0, string.Empty, 0, trouble));
                    }

                    foreach (string cleared in old.Troubles.Where(t => !panel.Troubles.Contains(t)))
                    {
                        events.Add(new PanelEvent(0, at, PanelEventKind.PanelTroubleCleared, panel.Id, panel.Name, 0, string.Empty, 0, cleared));
                    }
                }

                // Outputs and doors belong to the panel, not to an area. One seen for the first time has
                // no earlier state to have changed from, and neither has any of them when the earlier
                // reading did not have outputs or doors at all.
                if (old.Outputs != null && panel.Outputs != null)
                {
                    foreach (OutputState output in panel.Outputs)
                    {
                        OutputState? was = old.Outputs.FirstOrDefault(o => o.Number == output.Number);
                        if (was == null || was.IsOn == output.IsOn) continue;
                        events.Add(new PanelEvent(0, at, output.IsOn ? PanelEventKind.OutputOn : PanelEventKind.OutputOff,
                            panel.Id, panel.Name, 0, string.Empty, output.Number, output.Name));
                    }
                }

                if (old.Doors != null && panel.Doors != null)
                {
                    foreach (DoorState door in panel.Doors)
                    {
                        DoorState? was = old.Doors.FirstOrDefault(d => d.Number == door.Number);
                        if (was == null || was.Mode == door.Mode) continue;

                        // A door that has let someone through locks again by itself. That it did is not news.
                        if (was.Mode == DoorMode.Cycling && door.Mode == DoorMode.Locked) continue;
                        events.Add(new PanelEvent(0, at, EventCatalog.OfDoor(door.Mode), panel.Id, panel.Name, 0, string.Empty, door.Number, door.Name, door.ChangedBy));
                    }
                }

                // Keypads and modules. A device seen for the first time, or in a reading that had none, has nothing to compare with.
                if (old.Devices != null && panel.Devices != null)
                {
                    foreach (PanelDevice device in panel.Devices)
                    {
                        PanelDevice? was = old.Devices.FirstOrDefault(d => d.Number == device.Number);
                        if (was == null || was.SameStatus(device)) continue;

                        // One problem giving way to another is still trouble, under its new name.
                        events.Add(device.HasProblem
                            ? new PanelEvent(0, at, PanelEventKind.DeviceTrouble, panel.Id, panel.Name, 0, string.Empty, device.Number, device.Name + " · " + device.StatusText)
                            : new PanelEvent(0, at, PanelEventKind.DeviceRestored, panel.Id, panel.Name, 0, string.Empty, device.Number, device.Name));
                    }
                }
            }

            return events;
        }

        /// <summary>
        /// The names that have come in for changes that were already reported. A panel only writes who
        /// armed an area into its log once the exit delay has run out, a minute or so after the area
        /// was reported armed and the event recorded. So when something stands exactly as it stood and
        /// only now says who put it there, that is not a new event: it is the name for the one there is.
        /// </summary>
        public static IReadOnlyList<EventNaming> Names(SiteSnapshot before, SiteSnapshot after)
        {
            if (before is null) throw new ArgumentNullException(nameof(before));
            if (after is null) throw new ArgumentNullException(nameof(after));

            var names = new List<EventNaming>();
            Dictionary<Guid, PanelState> olds = ById(before);
            foreach (PanelState panel in after.Panels)
            {
                olds.TryGetValue(panel.Id, out PanelState? old);
                if (old == null || ReferenceEquals(old, panel) || old.Connection != ConnectionState.Online || panel.Connection != ConnectionState.Online) continue;

                // Only a name that was not there before, on something that has not changed since.
                bool Came(string was, string now) => was.Length == 0 && now.Length > 0;

                var oldPoints = new Dictionary<int, PointState>();
                foreach (AreaState area in old.Areas)
                {
                    foreach (PointState point in area.Points) oldPoints[point.Number] = point;
                }

                foreach (AreaState area in panel.Areas)
                {
                    AreaState? oldArea = old.Areas.FirstOrDefault(a => a.Number == area.Number);
                    if (oldArea != null && oldArea.ArmState == area.ArmState && Came(oldArea.ChangedBy, area.ChangedBy))
                    {
                        PanelEventKind kind = area.ArmState == ArmState.AllOn ? PanelEventKind.AreaAllOn
                            : area.ArmState == ArmState.PartOn ? PanelEventKind.AreaPartOn
                            : PanelEventKind.AreaDisarmed;
                        names.Add(new EventNaming(panel.Id, kind, area.Number, 0, area.ChangedBy));
                    }

                    foreach (PointState point in area.Points)
                    {
                        if (!oldPoints.TryGetValue(point.Number, out PointState? oldPoint) || oldPoint.Status != point.Status || !Came(oldPoint.ChangedBy, point.ChangedBy)) continue;

                        // A point at rest got there by being restored or by being unbypassed. Which is not known here, so it is left.
                        PanelEventKind? kind = point.Status == PointStatus.Bypassed ? PanelEventKind.PointBypassed
                            : point.Status == PointStatus.Alarm ? PanelEventKind.PointAlarm
                            : point.Status == PointStatus.Trouble ? PanelEventKind.PointTrouble
                            : point.Status == PointStatus.Faulted ? PanelEventKind.PointFaulted
                            : (PanelEventKind?)null;
                        if (kind != null) names.Add(new EventNaming(panel.Id, kind.Value, area.Number, point.Number, point.ChangedBy));
                    }
                }

                if (old.Doors != null && panel.Doors != null)
                {
                    foreach (DoorState door in panel.Doors)
                    {
                        DoorState? was = old.Doors.FirstOrDefault(d => d.Number == door.Number);
                        if (was != null && was.Mode == door.Mode && Came(was.ChangedBy, door.ChangedBy))
                        {
                            names.Add(new EventNaming(panel.Id, EventCatalog.OfDoor(door.Mode), 0, door.Number, door.ChangedBy));
                        }
                    }
                }
            }

            return names;
        }

        /// <summary>The panels of a reading by id; the first, should one ever be listed twice, as a search from the top would find.</summary>
        private static Dictionary<Guid, PanelState> ById(SiteSnapshot site)
        {
            var panels = new Dictionary<Guid, PanelState>(site.Panels.Count);
            foreach (PanelState panel in site.Panels)
            {
                if (!panels.ContainsKey(panel.Id)) panels[panel.Id] = panel;
            }

            return panels;
        }
    }

    /// <summary>
    /// The name of who did something, for an event that was recorded before the panel said who.
    /// It says which event is meant by what the event is about and what kind it is, because whoever
    /// learns the name does not know the number the event was given.
    /// </summary>
    /// <param name="Kind">What the event must be: the change that put the area, point or door in the state it is in now.</param>
    /// <param name="AreaNumber">The area, for an event about an area or a point. Zero for a door.</param>
    /// <param name="PointNumber">The point or door. Zero for an event about an area.</param>
    public sealed record EventNaming(Guid PanelId, PanelEventKind Kind, int AreaNumber, int PointNumber, string By)
    {
        /// <summary>
        /// Whether an event is about the same area, point or door, whatever happened to it. The newest
        /// such event is the change it is in now, which is the only one a late name can be for.
        /// </summary>
        public bool IsAbout(PanelEvent e)
        {
            if (e is null) throw new ArgumentNullException(nameof(e));
            if (e.PanelId != PanelId || Family(e.Kind) != Family(Kind)) return false;
            return Family(Kind) == AreaFamily ? e.AreaNumber == AreaNumber : e.PointNumber == PointNumber;
        }

        private const int AreaFamily = 1;

        private static int Family(PanelEventKind kind) =>
            kind == PanelEventKind.AreaAllOn || kind == PanelEventKind.AreaPartOn || kind == PanelEventKind.AreaDisarmed ? AreaFamily
            : EventCatalog.IsAboutDoor(kind) ? 2
            : EventCatalog.IsAboutOutput(kind) ? 3
            : EventCatalog.IsAboutDevice(kind) ? 6
            : kind == PanelEventKind.PanelOnline || kind == PanelEventKind.PanelOffline ? 4
            : 5;
    }

    /// <summary>The recent history as a screen needs it. Newest last.</summary>
    public interface IEventFeed : IDisposable
    {
        IReadOnlyList<PanelEvent> Events { get; }

        /// <summary>Raised when <see cref="Events"/> has changed. May be raised on any thread.</summary>
        event EventHandler? Changed;

        void Start();
    }
}
