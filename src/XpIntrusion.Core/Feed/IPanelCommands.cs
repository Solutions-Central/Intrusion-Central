using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace XpIntrusion.Core.Feed
{
    /// <summary>What an operator can tell a panel to do. "Delay" gives time to leave; "Instant" does not.</summary>
    public enum PanelAction
    {
        AllOnDelay,
        AllOnInstant,
        PartOnDelay,
        PartOnInstant,
        Disarm,
        Bypass,
        Unbypass,

        /// <summary>Stop the bells sounding in the areas, as the Silence key at a keypad does.</summary>
        SilenceBells,

        /// <summary>Reset the sensors in the areas: detectors that stay tripped until they are reset.</summary>
        ResetSensors,

        OutputOn,
        OutputOff,

        /// <summary>Let one person through a door: it unlocks for a few seconds and locks again by itself.</summary>
        DoorCycle,

        /// <summary>Hold a door unlocked until it is locked again.</summary>
        DoorUnlock,

        /// <summary>Lock a door that is held unlocked.</summary>
        DoorLock,

        /// <summary>Lock a door against everyone, cards included.</summary>
        DoorSecure,

        /// <summary>End a secure: the door is locked and cards work again.</summary>
        DoorUnsecure,

        /// <summary>
        /// Clear what the panel remembers of an alarm in the areas, after they were disarmed: the keypads
        /// stop showing it. Done as the panel's own Clear Bells, which clears the keypad displays.
        /// </summary>
        ClearAlarmMemory,
    }

    /// <summary>
    /// One thing asked of one panel. Arming, disarming, silencing bells and resetting sensors name
    /// areas; bypass and unbypass name points; output actions name outputs and door actions name doors.
    /// </summary>
    /// <param name="BypassOpen">
    /// For arming only: arm even though points are open. The panel bypasses the ones that stand in
    /// the way, by its own rules, and may still refuse when a point is set so it cannot be bypassed.
    /// Never set unless an operator has seen which points are open and asked for exactly this.
    /// </param>
    public sealed record PanelRequest(Guid PanelId, PanelAction Action, IReadOnlyList<int> Areas, IReadOnlyList<int> Points, bool BypassOpen = false,
        IReadOnlyList<int>? Outputs = null, IReadOnlyList<int>? Doors = null)
    {
        private static readonly IReadOnlyList<int> NoNumbers = Array.Empty<int>();

        public static PanelRequest ForOutput(Guid panelId, int output, bool on) =>
            new PanelRequest(panelId, on ? PanelAction.OutputOn : PanelAction.OutputOff, NoNumbers, NoNumbers, Outputs: new[] { output });

        public static PanelRequest ForDoor(Guid panelId, int door, PanelAction action) =>
            new PanelRequest(panelId, action, NoNumbers, NoNumbers, Doors: new[] { door });

        public bool IsArming => Action == PanelAction.AllOnDelay || Action == PanelAction.AllOnInstant
            || Action == PanelAction.PartOnDelay || Action == PanelAction.PartOnInstant;

        public bool IsAboutOutputs => Action == PanelAction.OutputOn || Action == PanelAction.OutputOff;

        public bool IsAboutDoors => Action == PanelAction.DoorCycle || Action == PanelAction.DoorUnlock || Action == PanelAction.DoorLock
            || Action == PanelAction.DoorSecure || Action == PanelAction.DoorUnsecure;

        public bool IsAboutPoints => Action == PanelAction.Bypass || Action == PanelAction.Unbypass;

        /// <summary>The outputs named, never null.</summary>
        public IReadOnlyList<int> OutputNumbers => Outputs ?? NoNumbers;

        /// <summary>The doors named, never null.</summary>
        public IReadOnlyList<int> DoorNumbers => Doors ?? NoNumbers;
    }

    /// <param name="Message">Why it failed, in words an operator can act on. Empty on success.</param>
    /// <param name="NotReady">
    /// True when a panel would not arm because of the state its points are in: one is open, or
    /// already bypassed. The operator can then be shown which, and offered to bypass them and arm.
    /// </param>
    public sealed record PanelReply(bool Succeeded, string Message, bool NotReady = false)
    {
        public static PanelReply Done { get; } = new PanelReply(true, string.Empty);

        public static PanelReply Failed(string why) => new PanelReply(false, why);

        /// <summary>The panel would not arm because the area is not ready.</summary>
        public static PanelReply NotReadyToArm(string why) => new PanelReply(false, why, true);
    }

    /// <summary>
    /// Sends an operator's request to a panel. Kept apart from <see cref="ISiteFeed"/> so a source of
    /// status that cannot change anything simply does not offer this, and the screens hide the actions.
    /// </summary>
    public interface IPanelCommands
    {
        Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken);
    }
}
