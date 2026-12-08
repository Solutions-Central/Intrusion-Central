using XpIntrusion.Core.Programming;
using XpIntrusion.Core.Shared;

namespace XpIntrusion.Core.Tests;

/// <summary>How the shared programming engine reports the panels it looks after.</summary>
public class SharedEngineTests
{
    /// <summary>A panel in memory that has been read and is never written to here.</summary>
    private sealed class ReadPanel : IPanelProgramming
    {
        public ReadPanel(Guid id) => PanelId = id;

        public Guid PanelId { get; }

        public ProgrammingSchema.Limits Limits => ProgrammingSchema.Limits.B9512G;

        public ProgrammingSheet? Sheet => new(PanelId, new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.FromHours(-5)), new Dictionary<ProgrammingTable, IReadOnlyList<ProgrammingRow>>());

        public Task<ProgrammingSheet> ReadSheetAsync(CancellationToken cancellationToken) => Task.FromResult(Sheet!);

        public Task<RowWriteResult> WriteRowAsync(RowWrite write, CancellationToken cancellationToken) => throw new InvalidOperationException("Nothing should be written.");
    }

    /// <summary>A panel read with two areas, its own installer on level 1, and authority level 14 unused.</summary>
    private sealed class TwoAreaPanel : IPanelProgramming
    {
        private static ProgrammingRow Row(int n, params (string, string)[] cells) => new(n, cells.ToDictionary(c => c.Item1, c => c.Item2));

        public Guid PanelId { get; } = Guid.NewGuid();

        public ProgrammingSchema.Limits Limits => ProgrammingSchema.Limits.B9512G;

        public ProgrammingSheet? Sheet => new(PanelId, new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.FromHours(-5)), new Dictionary<ProgrammingTable, IReadOnlyList<ProgrammingRow>>
        {
            [ProgrammingTable.Areas] = new[] { Row(1, ("name", "Area One")), Row(2, ("name", "Area Two")) },
            [ProgrammingTable.Users] = new[] { Row(1, ("name", "Installer"), ("group", "0"), ("levels", "1=1,2=1")) },
            [ProgrammingTable.Cards] = new[] { Row(1, ("cardType", "26"), ("siteCode", ""), ("cardNumber", ""), ("fob", "")) },
            [ProgrammingTable.AuthorityLevels] = new[] { Row(1, ("name", "Master"), ("allows", "1,3,20,25")), Row(14, ("name", ""), ("allows", "20,25")) },
        });

        public Task<ProgrammingSheet> ReadSheetAsync(CancellationToken cancellationToken) => Task.FromResult(Sheet!);

        public Task<RowWriteResult> WriteRowAsync(RowWrite write, CancellationToken cancellationToken) => throw new InvalidOperationException("Nothing should be written.");
    }

    [Fact]
    public void A_keypad_only_person_on_a_ready_made_level_is_planned_as_that_level_and_a_new_user()
    {
        var panel = new TwoAreaPanel();
        string folder = Path.Combine(Path.GetTempPath(), "xpi-shared-" + Guid.NewGuid().ToString("N"));
        using var engine = new SharedEngine(new SharedStore(folder), () => new[] { panel }, s => s, today: () => new DateTime(2026, 12, 4));

        // What the People page makes when "Arm and Disarm" is picked: that level, on the highest panel level free.
        LevelTemplate keypad = SharedPermissions.Templates[0];
        var level = new AccessProfile(Guid.NewGuid(), keypad.Name, SharedPermissions.FreeLevel(Array.Empty<AccessProfile>()), keypad.Allows);
        var person = new Person(Guid.NewGuid(), "Demo Keypad User", 1000, true, null, 0, new[] { new AccessAssignment(null, panel.PanelId, level.Id, null, false) });
        var shared = SharedProgramming.Empty with { Profiles = new[] { level }, People = new[] { person } };

        PanelPlanSummary plan = Assert.Single(engine.Preview(shared));
        Assert.Empty(plan.Warnings);
        Assert.Contains(plan.Changes, c => c.StartsWith("Authority level 14 · Arm and Disarm", StringComparison.Ordinal));
        Assert.Contains(plan.Changes, c => c.StartsWith("Add Demo Keypad User as user 1000", StringComparison.Ordinal));
    }

    [Fact]
    public void A_save_that_sends_nothing_says_who_is_on_no_panel_yet_and_what_they_need()
    {
        var nobody = new SharedProgramming(3, Array.Empty<PanelGroup>(), Array.Empty<AccessProfile>(), Array.Empty<Person>(), Array.Empty<HolidayCalendar>(), Array.Empty<SharedSchedule>());
        Assert.Equal("Saved. Nothing needed sending to a panel.", SharedText.NothingSent(nobody));

        var keypadOnly = new Person(Guid.NewGuid(), "Demo Keypad User", 1000, true, null, 0, Array.Empty<AccessAssignment>());
        Assert.Equal("Saved. Nothing was sent: Demo Keypad User isn't on a panel yet. Everyone, even someone with only a keypad passcode, needs what they can do and where, on the People page.",
            SharedText.NothingSent(nobody with { People = new[] { keypadOnly } }));

        var profile = new AccessProfile(Guid.NewGuid(), "Arm and Disarm", 3, new[] { 1 });
        var two = nobody with { Profiles = new[] { profile }, People = new[] { keypadOnly, keypadOnly with { Id = Guid.NewGuid(), UserNumber = 1001 } } };
        Assert.Equal("Saved. Nothing was sent: 2 people aren't on a panel yet. Everyone, even someone with only a keypad passcode, needs what they can do and where, on the People page.",
            SharedText.NothingSent(two));
    }

    [Fact]
    public async Task A_panel_whose_shared_schedule_is_taken_away_drops_out_of_the_chip_instead_of_staying_not_ready()
    {
        var panel = new ReadPanel(Guid.NewGuid());
        string folder = Path.Combine(Path.GetTempPath(), "xpi-shared-" + Guid.NewGuid().ToString("N"));
        using var engine = new SharedEngine(new SharedStore(folder), () => new[] { panel }, s => s, today: () => new DateTime(2026, 12, 4));
        var group = new PanelGroup(Guid.NewGuid(), "Demo Group", new[] { panel.PanelId }, Array.Empty<Guid>());

        // A schedule for a slot nobody has confirmed is set up at the panel: not ready, and nothing is written.
        var schedule = new SharedSchedule(Guid.NewGuid(), "Doors · Unlock", SharedAction.UnlockDoors, 9, new TimeSpan(8, 0, 0),
            new[] { DayOfWeek.Monday }, Array.Empty<Guid>(), null, new[] { panel.PanelId }, true);
        var shared = new SharedProgramming(0, new[] { group }, Array.Empty<AccessProfile>(), Array.Empty<Person>(), Array.Empty<HolidayCalendar>(), new[] { schedule });
        Assert.Null(engine.Save(shared, null, "Operator").Problem);
        for (int i = 0; i < 3; i++) await engine.Pending;
        Assert.Equal(PanelSyncState.NotReady, Assert.Single(engine.Sync()).State);
        Assert.Equal("0 panels in step · 1 not ready", SharedText.SyncSummary(engine.Sync()));

        // The schedule is taken away; only the panel group is left, which writes nothing. The panel is out.
        Assert.Null(engine.Save(engine.Current with { Schedules = Array.Empty<SharedSchedule>() }, null, "Operator").Problem);
        for (int i = 0; i < 3; i++) await engine.Pending;
        Assert.Empty(engine.Sync());
    }
}
