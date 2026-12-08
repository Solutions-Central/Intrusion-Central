using System;
using System.Collections.Generic;
using System.Linq;

namespace XpIntrusion.Core.Model
{
    public enum PanelModel
    {
        Unknown = 0,
        B6512,
        B8512G,
        B9512G,
    }

    public enum ConnectionState
    {
        Offline = 0,
        Connecting,
        Online,
    }

    public enum ArmState
    {
        Disarmed = 0,
        PartOn,
        AllOn,
    }

    /// <summary>A delay an armed area is counting down, if any.</summary>
    public enum AreaDelay
    {
        None = 0,

        /// <summary>Just armed: time to leave before the area is watched.</summary>
        Exit,

        /// <summary>Someone came in: time to disarm before the alarm sounds.</summary>
        Entry,
    }

    /// <summary>What a point is reporting. Ordered by how much attention it needs, lowest first.</summary>
    public enum PointStatus
    {
        Normal = 0,
        Bypassed = 1,
        Trouble = 2,
        Faulted = 3,
        Alarm = 4,
    }

    public enum PointKind
    {
        Other = 0,
        DoorContact,
        OverheadDoor,
        Motion,
        GlassBreak,
        Panic,
        Smoke,
        Water,
        Temperature,

        /// <summary>Added later, so it comes last: kinds are kept by name and the numbers stay as they were.</summary>
        Window,
    }

    /// <param name="LastChange">When the status last changed, or null when that is not known (the panel does not say how long a point has been in its state).</param>
    /// <param name="ChangedBy">
    /// Who the panel says put the point in the state it is in: the user who bypassed it at a keypad.
    /// Empty when the panel did not say, which is most of the time. See <see cref="AreaState"/>.
    /// </param>
    /// <param name="Profile">
    /// The number of the point profile the panel's programming gives the point (on a Bosch panel its "point index"),
    /// or zero when it is not known. Points that do the same job share one, so it helps tell what a point is
    /// (see <see cref="PointRecognition"/>).
    /// </param>
    public sealed record PointState(int Number, string Name, PointKind Kind, PointStatus Status, DateTimeOffset? LastChange, string ChangedBy = "", int Profile = 0);

    /// <param name="PointCount">Points assigned to the area on the panel. Can be more than <paramref name="Points"/> holds.</param>
    /// <param name="LastChange">When the arming state last changed, or null when that is not known.</param>
    /// <param name="ReadyToArm">
    /// What the panel says about arming a disarmed area: true when it is ready, false when it is not.
    /// Null when that is not known, and for an area that is armed. It is the panel's own judgement:
    /// only the panel knows which of its points count for arming.
    /// </param>
    /// <param name="ChangedBy">
    /// Who the panel says armed or disarmed the area last: the name of one of the panel's own users,
    /// or "Automation" or "Keyswitch". Read from the panel's own log, which is the only place it tells.
    /// Empty until the panel says: arming with an exit delay is only written into that log once the
    /// delay has run out, so the name can appear a minute after the area was armed, with nothing else
    /// about the area changing. It names the change the area is in now, and is kept on the Event
    /// Server; it reaches the clients as the name on the event.
    /// </param>
    public sealed record AreaState(int Number, string Name, ArmState ArmState, int PointCount, IReadOnlyList<PointState> Points, DateTimeOffset? LastChange,
        bool? ReadyToArm = null, string ChangedBy = "", AreaDelay Delay = AreaDelay.None, IReadOnlyList<int>? AlarmMemory = null)
    {
        public bool IsArmed => ArmState != ArmState.Disarmed;

        /// <summary>
        /// The points the panel still remembers an alarm on, after the area was disarmed. The keypads show
        /// it until it is cleared or the area is armed again. They are not in alarm now and do not show as such.
        /// </summary>
        public IReadOnlyList<int> AlarmMemoryPoints => AlarmMemory ?? Array.Empty<int>();

        public bool HasAlarmMemory => AlarmMemoryPoints.Count > 0;

        public PointStatus WorstStatus => Points.Count == 0 ? PointStatus.Normal : Points.Max(p => p.Status);
    }

    /// <summary>One of the panel's outputs: a relay or other switched thing the panel turns on and off.</summary>
    public sealed record OutputState(int Number, string Name, bool IsOn, DateTimeOffset? LastChange);

    /// <summary>What a door the panel controls is doing. Locked is a door at rest.</summary>
    public enum DoorMode
    {
        Locked = 0,

        /// <summary>Open for one person to pass, then it locks again by itself.</summary>
        Cycling,

        /// <summary>Held unlocked until someone locks it.</summary>
        Unlocked,

        /// <summary>Locked against everyone, cards included.</summary>
        Secured,

        /// <summary>The door's controller is not answering the panel, or is being set up or tested.</summary>
        Trouble,
    }

    /// <param name="ChangedBy">Who the panel says cycled, unlocked, locked or secured the door last. Empty when it did not say. See <see cref="AreaState"/>.</param>
    public sealed record DoorState(int Number, string Name, DoorMode Mode, DateTimeOffset? LastChange, string ChangedBy = "");

    /// <param name="Problem">Why the panel is not connected, in plain words. Empty while it is online.</param>
    /// <param name="Outputs">The panel's outputs. Null when they have not been read, which is also what an older server sends.</param>
    /// <param name="Doors">The doors the panel controls. Null when they have not been read.</param>
    /// <param name="Programming">
    /// How the panel is set up: its devices, users, groups, authority levels and schedules. Kept on the
    /// Event Server, where XProtect's items are made from it. It is not sent to clients with the site.
    /// </param>
    /// <param name="Troubles">
    /// What is wrong with the panel itself right now, each in a few plain words: its mains power, its
    /// battery, its phone line. Empty when nothing is. Null when the panel has not said.
    /// </param>
    /// <param name="Firmware">The panel's firmware version, or empty when it is not known.</param>
    /// <param name="Devices">
    /// The keypads and modules on the panel's bus, with how each is doing now. Null until they have
    /// been read, which is also what an older server sends. Unlike the rest of the set-up, these are
    /// sent to clients: a keypad that stops answering is something an operator needs to see.
    /// </param>
    public sealed record PanelState(Guid Id, string Name, PanelModel Model, ConnectionState Connection, IReadOnlyList<AreaState> Areas, string Problem = "",
        IReadOnlyList<OutputState>? Outputs = null, IReadOnlyList<DoorState>? Doors = null, PanelProgramming? Programming = null,
        IReadOnlyList<string>? Troubles = null, string Firmware = "", IReadOnlyList<PanelDevice>? Devices = null)
    {
        /// <summary>The devices with something wrong right now.</summary>
        public int DevicesWithProblems => Devices?.Count(d => d.HasProblem) ?? 0;

        public int AreasArmed => Areas.Count(a => a.IsArmed);

        public PointStatus WorstStatus => Areas.Count == 0 ? PointStatus.Normal : Areas.Max(a => a.WorstStatus);
    }

    /// <summary>Something the operator should know about the data as a whole: a short title and one or two sentences.</summary>
    public sealed record SiteNotice(string Title, string Detail);

    /// <summary>Everything the client knows about every panel at one moment. Immutable, so it is safe to hand between threads.</summary>
    /// <param name="IsDemo">True when the data is made up for demonstration and no panel is behind it.</param>
    /// <param name="Notice">Something about the data as a whole that the operator should see, such as the server not answering. Null when there is nothing to say.</param>
    public sealed record SiteSnapshot(IReadOnlyList<PanelState> Panels, DateTimeOffset TakenAt, bool IsDemo, SiteNotice? Notice = null)
    {
        public static SiteSnapshot Empty { get; } = new SiteSnapshot(Array.Empty<PanelState>(), DateTimeOffset.MinValue, false);
    }
}
