using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace XpIntrusion.Core.Shared
{
    // Programming shared across panels: one place for people, access profiles, panel groups, schedules and
    // holiday calendars, kept by the Event Server and written to each panel as ordinary panel users, authority
    // levels, schedules and holiday lists, so every building keeps working when XProtect or the network is down.
    //
    // Decisions (user, 2026-11-21):
    //  - Passcodes are kept by the Event Server, encrypted, never shown, logged or sent back to a client.
    //  - Shared door schedules run in each panel: two schedule slots per panel, set once at the panel or in RPS to
    //    Unlock Door and Lock Door; XProtect writes their time, days and holiday lists.
    //  - A change made at a panel to something XProtect manages is shown as a Difference; nothing is overwritten
    //    until someone chooses Put Back or Keep the Panel's.

    /// <summary>A named set of panels (e.g. "All Elementary Schools"). Groups may contain groups.</summary>
    public sealed record PanelGroup(Guid Id, string Name, IReadOnlyList<Guid> Panels, IReadOnlyList<Guid> Groups);

    /// <summary>
    /// What a person may do, written to every panel as the same authority level number (<see cref="PanelLevel"/>),
    /// so a level means the same thing in every building. <see cref="Allows"/> are the panel's authority
    /// permission numbers (ProgrammingSchema.AuthorityPermissions values).
    /// </summary>
    public sealed record AccessProfile(Guid Id, string Name, int PanelLevel, IReadOnlyList<int> Allows);

    /// <summary>
    /// Where a person may go: a profile on a set of panels, in all of each panel's areas or only the listed ones.
    /// A person's home building is just an assignment marked <see cref="IsHome"/>; on a panel reached by several
    /// assignments, a home assignment wins, then the one listed first.
    /// </summary>
    public sealed record AccessAssignment(Guid? PanelGroup, Guid? Panel, Guid Profile, IReadOnlyList<int>? Areas, bool IsHome);

    /// <summary>A card (26-bit) and/or a wireless fob; null parts are not set.</summary>
    public sealed record Credential(int? SiteCode, int? CardNumber, string? Fob);

    /// <summary>
    /// One person, the same panel user number on every panel they are given. The passcode itself is never
    /// here: <see cref="HasPasscode"/> says one is kept. ValidFrom/ValidUntil (dates, inclusive) add and remove them.
    /// </summary>
    public sealed record Person(
        Guid Id,
        string Name,
        int UserNumber,
        bool HasPasscode,
        Credential? Credential,
        int UserGroup,
        IReadOnlyList<AccessAssignment> Access,
        DateTime? ValidFrom = null,
        DateTime? ValidUntil = null);

    /// <summary>Dates (month and day, every year, or one-off with a year) written to one holiday list on every panel.</summary>
    public sealed record HolidayCalendar(Guid Id, string Name, int HolidayList, IReadOnlyList<DateTime> Dates, bool EveryYear);

    /// <summary>What a shared schedule does at its time.</summary>
    public enum SharedAction
    {
        UnlockDoors,
        LockDoors,
        AllOn,
        PartOn,
        Disarm,
    }

    /// <summary>
    /// A schedule shared across panels. Each panel runs it from its own schedule slot (<see cref="Slot"/>), whose
    /// action is set once at the panel or in RPS; XProtect writes the slot's time, days and holiday lists.
    /// <see cref="Calendars"/> are holiday calendars it does not run on.
    /// </summary>
    public sealed record SharedSchedule(
        Guid Id,
        string Name,
        SharedAction Action,
        int Slot,
        TimeSpan At,
        IReadOnlyList<DayOfWeek> Days,
        IReadOnlyList<Guid> Calendars,
        Guid? PanelGroup,
        IReadOnlyList<Guid> Panels,
        bool Enabled);

    /// <summary>
    /// Someone confirmed that a panel's schedule slot is set, at the panel or in RPS, to run <see cref="Action"/>
    /// (and, for doors, on the right doors). A slot's action cannot be read over the automation connection, so
    /// a shared schedule is written only to slots confirmed this way; others leave the panel NotReady.
    /// </summary>
    public sealed record PreparedSlot(Guid PanelId, int Slot, SharedAction Action);

    /// <summary>Everything shared, as the Event Server keeps it. Version goes up with every saved change.</summary>
    public sealed record SharedProgramming(
        long Version,
        IReadOnlyList<PanelGroup> Groups,
        IReadOnlyList<AccessProfile> Profiles,
        IReadOnlyList<Person> People,
        IReadOnlyList<HolidayCalendar> Calendars,
        IReadOnlyList<SharedSchedule> Schedules)
    {
        public static SharedProgramming Empty { get; } = new SharedProgramming(0,
            Array.Empty<PanelGroup>(), Array.Empty<AccessProfile>(), Array.Empty<Person>(), Array.Empty<HolidayCalendar>(), Array.Empty<SharedSchedule>());

        /// <summary>Schedule slots confirmed as set up at each panel (see <see cref="PreparedSlot"/>).</summary>
        public IReadOnlyList<PreparedSlot> PreparedSlots { get; init; } = Array.Empty<PreparedSlot>();
    }

    /// <summary>Where one panel stands against the shared programming.</summary>
    public enum PanelSyncState
    {
        InStep,
        Applying,
        Waiting,     // offline or not read yet: catches up when it reconnects
        Refused,     // the panel refused something; see the panel's items
        Different,   // changed at the panel; see Differences
        NotReady,    // e.g. a shared schedule's slot is not set to its action at the panel
    }

    /// <summary>One thing on one panel that is not as the shared programming says, in plain words.</summary>
    /// <param name="Key">Stable id of the difference, used to answer it.</param>
    /// <param name="ChangedAtPanel">True when the panel was changed (keypad/RPS) after XProtect last wrote it.</param>
    public sealed record PanelDifference(string Key, Guid PanelId, string What, string PanelHas, string SharedSays, bool ChangedAtPanel);

    /// <summary>A panel's state and what is outstanding there.</summary>
    public sealed record PanelSync(Guid PanelId, PanelSyncState State, int Pending, IReadOnlyList<PanelDifference> Differences, IReadOnlyList<string> Refusals);

    /// <summary>The answer to saving a change to the shared programming.</summary>
    /// <param name="Problem">Why it was not saved (permission, validation, a newer version), or null when saved.</param>
    public sealed record SharedSaveResult(long Version, string? Problem, int PanelsAffected);

    /// <summary>How a difference is answered.</summary>
    public enum DifferenceAnswer
    {
        PutBack,
        KeepPanels,
    }

    /// <summary>What the People, Access Profiles, Schedules and Panel Groups pages need from the Event Server.</summary>
    public interface ISharedProgrammingService
    {
        /// <summary>The signed-in role may change shared programming (Configure).</summary>
        bool MayConfigure { get; }

        Task<SharedProgramming> GetAsync(CancellationToken cancellationToken);

        /// <summary>
        /// Saves the whole shared programming (with the Version it was based on); the Event Server then applies it
        /// to every panel it affects, in the background. A passcode for a person travels separately, encrypted,
        /// in <paramref name="passcodes"/> (person id → passcode), and is dropped from memory once encrypted.
        /// </summary>
        Task<SharedSaveResult> SaveAsync(SharedProgramming changed, IReadOnlyDictionary<Guid, string>? passcodes, CancellationToken cancellationToken);

        /// <summary>What saving <paramref name="changed"/> would do, per panel, without doing it (for Review and Apply).</summary>
        Task<IReadOnlyList<PanelPlanSummary>> PreviewAsync(SharedProgramming changed, CancellationToken cancellationToken);

        Task<IReadOnlyList<PanelSync>> GetSyncAsync(CancellationToken cancellationToken);

        Task AnswerAsync(string differenceKey, DifferenceAnswer answer, CancellationToken cancellationToken);

        /// <summary>The shared programming or a panel's sync state changed.</summary>
        event EventHandler? Changed;
    }

    /// <summary>What applying would change on one panel, in plain words (secrets as "New passcode").</summary>
    public sealed record PanelPlanSummary(Guid PanelId, IReadOnlyList<string> Changes, IReadOnlyList<string> Warnings);
}
