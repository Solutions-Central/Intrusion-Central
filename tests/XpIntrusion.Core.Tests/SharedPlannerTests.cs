using XpIntrusion.Core.Programming;
using XpIntrusion.Core.Shared;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// The shared-programming planner on made-up panels: a school district where one person's code reaches every
/// elementary school, the high school campus's front doors unlock and lock on a shared schedule that holidays stop,
/// and a card that works in another building only while it is disarmed but opens and disarms its own.
/// </summary>
public class SharedPlannerTests
{
    private static readonly DateTime Today = new(2026, 11, 21);
    private static readonly ProgrammingSchema.Limits Limits = ProgrammingSchema.Limits.B9512G;

    private static readonly Guid Elementary = Guid.NewGuid();
    private static readonly Guid HighSchool = Guid.NewGuid();
    private static readonly Guid District = Guid.NewGuid();
    private static readonly IReadOnlyList<Guid> ElementaryPanels = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToList();
    private static readonly IReadOnlyList<Guid> HighSchoolPanels = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList();

    private static readonly AccessProfile Staff = new(Guid.NewGuid(), "Staff · Home Building", 3, new[] { 1, 3, 6, 9, 72, 73, 74, 75 });
    private static readonly AccessProfile Visiting = new(Guid.NewGuid(), "Maintenance · Visiting", 5, new[] { 74 });
    private static readonly HolidayCalendar Holidays = new(Guid.NewGuid(), "District Holidays", 1,
        new[] { new DateTime(2026, 11, 26), new DateTime(2026, 12, 25), new DateTime(2027, 1, 1) }, EveryYear: true);

    private static Person Worker(params AccessAssignment[] access) =>
        new(Guid.NewGuid(), "Worker One", 1207, HasPasscode: true, new Credential(42, 10233, null), 2, access);

    private static SharedProgramming District_(IEnumerable<Person>? people = null, IEnumerable<SharedSchedule>? schedules = null, IEnumerable<PreparedSlot>? prepared = null) =>
        new SharedProgramming(1,
            new[] { new PanelGroup(Elementary, "All Elementary Schools", ElementaryPanels, Array.Empty<Guid>()), new PanelGroup(HighSchool, "High School Campus", HighSchoolPanels, Array.Empty<Guid>()),
                new PanelGroup(District, "District", Array.Empty<Guid>(), new[] { Elementary, HighSchool }) },
            new[] { Staff, Visiting },
            (people ?? Array.Empty<Person>()).ToList(),
            new[] { Holidays },
            (schedules ?? Array.Empty<SharedSchedule>()).ToList())
        { PreparedSlots = (prepared ?? Array.Empty<PreparedSlot>()).ToList() };

    /// <summary>A panel's programming as read: 4 areas, the installer and a few of its own users, 15 levels, 8 empty holiday lists, 80 schedules.</summary>
    internal static ProgrammingSheet Sheet(Guid panel, Action<Dictionary<ProgrammingTable, List<ProgrammingRow>>>? change = null)
    {
        ProgrammingRow Row(int n, params (string Key, string Value)[] cells) => new(n, cells.ToDictionary(c => c.Key, c => c.Value));
        var t = new Dictionary<ProgrammingTable, List<ProgrammingRow>>
        {
            [ProgrammingTable.Areas] = Enumerable.Range(1, 4).Select(a => Row(a, ("name", "Area " + a))).ToList(),
            [ProgrammingTable.Users] = new List<ProgrammingRow>
            {
                Row(0, ("name", "Installer"), ("group", "0"), ("levels", "1=15,2=15,3=15,4=15")),
                Row(1, ("name", "Front Office"), ("group", "1"), ("levels", "1=1,2=1,3=1,4=1")),
                Row(2, ("name", "Night Crew"), ("group", "3"), ("levels", "1=2")),
            },
            [ProgrammingTable.Cards] = new List<ProgrammingRow>
            {
                Row(0, ("cardType", "26"), ("siteCode", ""), ("cardNumber", ""), ("fob", "")),
                Row(1, ("cardType", "26"), ("siteCode", "42"), ("cardNumber", "100"), ("fob", "")),
                Row(2, ("cardType", "26"), ("siteCode", ""), ("cardNumber", ""), ("fob", "")),
            },
            [ProgrammingTable.AuthorityLevels] = Enumerable.Range(1, 15).Select(l => Row(l, ("name", "Level " + l), ("allows", "20,25"))).ToList(),
            [ProgrammingTable.Holidays] = Enumerable.Range(1, 8).Select(h => Row(h, ("dates", ""))).ToList(),
            [ProgrammingTable.Schedules] = Enumerable.Range(1, 80).Select(s => Row(s, ("enabled", "false"), ("function", ""), ("areas", ""), ("days", ""), ("date", ""),
                ("time", "00:00"), ("holidays", ""), ("skipHolidays", "false"), ("keypadEditable", "false"))).ToList(),
        };
        change?.Invoke(t);
        return new ProgrammingSheet(panel, DateTimeOffset.Now, t.ToDictionary(x => x.Key, x => (IReadOnlyList<ProgrammingRow>)x.Value));
    }

    private static PanelPlan Plan(SharedProgramming s, Guid panel, PanelMemory? memory = null, Action<Dictionary<ProgrammingTable, List<ProgrammingRow>>>? change = null) =>
        SharedPlanner.Plan(s, Sheet(panel, change), Limits, memory ?? new PanelMemory(), Today, id => "stamp-1");

    private static string? After(PanelPlan plan, ProgrammingTable table, int row, string column) =>
        plan.Edits.LastOrDefault(e => e.Table == table && e.Row == row && e.Column == column)?.After;

    [Fact]
    public void One_code_reaches_every_elementary_school_with_home_building_access_at_home()
    {
        Guid home = ElementaryPanels[0];
        Person worker = Worker(new AccessAssignment(Elementary, null, Visiting.Id, null, false), new AccessAssignment(null, home, Staff.Id, null, true));
        SharedProgramming s = District_(new[] { worker });

        foreach (Guid panel in ElementaryPanels)
        {
            PanelPlan plan = Plan(s, panel);
            Assert.Contains(plan.Edits, e => e.Table == ProgrammingTable.Users && e.Row == 1207 && e.IsAddRow);
            Assert.Equal("Worker One", After(plan, ProgrammingTable.Users, 1207, "name"));
            int level = panel == home ? 3 : 5;
            Assert.Equal(string.Join(",", Enumerable.Range(1, 4).Select(a => a + "=" + level)), After(plan, ProgrammingTable.Users, 1207, "levels"));
            Assert.Equal(worker.Id, plan.Passcodes[1207]);
            Assert.Equal("10233", After(plan, ProgrammingTable.Cards, 1207, "cardNumber"));

            // The level the person needs here is written with the profile's permissions, the same number everywhere.
            Assert.NotNull(After(plan, ProgrammingTable.AuthorityLevels, level, "allows"));
            Assert.Null(After(plan, ProgrammingTable.AuthorityLevels, panel == home ? 5 : 3, "allows"));
            Assert.Empty(plan.Warnings);
        }

        // Not given the high school: not a user there, nothing about them written.
        PanelPlan hs = Plan(s, HighSchoolPanels[0]);
        Assert.DoesNotContain(hs.Edits, e => e.Table == ProgrammingTable.Users);
        Assert.Empty(hs.Passcodes);
    }

    [Fact]
    public void A_card_opens_doors_only_while_disarmed_elsewhere_but_opens_and_disarms_at_home()
    {
        Guid home = ElementaryPanels[0];
        Person worker = Worker(new AccessAssignment(Elementary, null, Visiting.Id, null, false), new AccessAssignment(null, home, Staff.Id, null, true));
        SharedProgramming s = District_(new[] { worker });

        string visiting = After(Plan(s, ElementaryPanels[3]), ProgrammingTable.AuthorityLevels, 5, "allows")!;
        string staff = After(Plan(s, home), ProgrammingTable.AuthorityLevels, 3, "allows")!;
        IReadOnlyList<int> v = ProgrammingCells.ToNumbers(visiting), st = ProgrammingCells.ToNumbers(staff);

        Assert.Contains(74, v);                           // Grant Access While Disarmed
        Assert.DoesNotContain(72, v);                     // not while All On
        Assert.DoesNotContain(73, v);                     // not while Part On
        Assert.DoesNotContain(75, v);                     // the card does not disarm
        Assert.All(new[] { 72, 73, 74, 75 }, n => Assert.Contains(n, st));
        Assert.All(new[] { 20, 25 }, n => Assert.Contains(n, v));  // always on at a B/G panel
    }

    [Fact]
    public void Areas_named_in_an_assignment_get_its_level_and_the_rest_fall_through_to_the_next()
    {
        Guid home = ElementaryPanels[1];
        Person worker = Worker(new AccessAssignment(Elementary, null, Visiting.Id, null, false), new AccessAssignment(null, home, Staff.Id, new[] { 1, 2 }, true));
        PanelPlan plan = Plan(District_(new[] { worker }), home);
        Assert.Equal("1=3,2=3,3=5,4=5", After(plan, ProgrammingTable.Users, 1207, "levels"));
    }

    [Fact]
    public void Front_doors_on_the_high_school_campus_unlock_and_lock_on_shared_schedules_that_holidays_stop()
    {
        var unlock = new SharedSchedule(Guid.NewGuid(), "High School Front Doors · Unlock", SharedAction.UnlockDoors, 9, new TimeSpan(8, 0, 0),
            new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }, new[] { Holidays.Id }, HighSchool, Array.Empty<Guid>(), true);
        var lockUp = unlock with { Id = Guid.NewGuid(), Name = "High School Front Doors · Lock", Action = SharedAction.LockDoors, Slot = 10, At = new TimeSpan(9, 0, 0) };
        Guid notSetUp = HighSchoolPanels[4];
        var prepared = HighSchoolPanels.Where(p => p != notSetUp)
            .SelectMany(p => new[] { new PreparedSlot(p, 9, SharedAction.UnlockDoors), new PreparedSlot(p, 10, SharedAction.LockDoors) }).ToList();
        SharedProgramming s = District_(schedules: new[] { unlock, lockUp }, prepared: prepared);

        foreach (Guid panel in HighSchoolPanels.Take(4))
        {
            PanelPlan plan = Plan(s, panel);
            Assert.False(plan.NotReady);
            Assert.Equal("true", After(plan, ProgrammingTable.Schedules, 9, "enabled"));
            Assert.Equal("08:00", After(plan, ProgrammingTable.Schedules, 9, "time"));
            Assert.Equal("Mon,Tue,Wed,Thu,Fri", After(plan, ProgrammingTable.Schedules, 9, "days"));
            Assert.Equal("1", After(plan, ProgrammingTable.Schedules, 9, "holidays"));
            Assert.Equal("true", After(plan, ProgrammingTable.Schedules, 9, "skipHolidays"));
            Assert.Equal("09:00", After(plan, ProgrammingTable.Schedules, 10, "time"));

            // The holiday calendar goes to its list on every panel.
            Assert.Equal("01-01,11-26,12-25", After(plan, ProgrammingTable.Holidays, 1, "dates"));
        }

        PanelPlan notReady = Plan(s, notSetUp);
        Assert.True(notReady.NotReady);
        Assert.DoesNotContain(notReady.Edits, e => e.Table == ProgrammingTable.Schedules);
        Assert.Contains(notReady.Warnings, w => w.Contains("not confirmed as set to Unlock Door"));

        // An elementary school is not on the campus: no schedule, but the calendar.
        PanelPlan elementary = Plan(s, ElementaryPanels[0]);
        Assert.DoesNotContain(elementary.Edits, e => e.Table == ProgrammingTable.Schedules);
        Assert.NotNull(After(elementary, ProgrammingTable.Holidays, 1, "dates"));
    }

    [Fact]
    public void One_off_holidays_are_the_coming_year_only()
    {
        HolidayCalendar once = Holidays with { EveryYear = false, Dates = new[] { new DateTime(2026, 1, 2), new DateTime(2026, 12, 9), new DateTime(2027, 12, 9) } };
        SharedProgramming s = District_() with { Calendars = new[] { once } };
        Assert.Equal("12-09", After(Plan(s, ElementaryPanels[0]), ProgrammingTable.Holidays, 1, "dates"));
    }

    [Fact]
    public void A_user_number_taken_by_the_panel_s_own_user_is_a_warning_and_nothing_is_written_for_that_person()
    {
        Person worker = Worker(new AccessAssignment(Elementary, null, Visiting.Id, null, false)) with { UserNumber = 2 };
        PanelPlan plan = Plan(District_(new[] { worker }), ElementaryPanels[0]);
        Assert.DoesNotContain(plan.Edits, e => e.Table == ProgrammingTable.Users || e.Table == ProgrammingTable.Cards);
        Assert.Contains(plan.Warnings, w => w.Contains("already someone else's"));
    }

    [Fact]
    public void A_level_set_up_differently_and_used_by_the_panel_s_own_users_is_not_overwritten()
    {
        Person worker = Worker(new AccessAssignment(Elementary, null, Visiting.Id, null, false));
        PanelPlan plan = Plan(District_(new[] { worker }), ElementaryPanels[0], change: t =>
        {
            t[ProgrammingTable.AuthorityLevels][4] = new ProgrammingRow(5, new Dictionary<string, string> { ["name"] = "Their Own", ["allows"] = "1,3,20,25" });
            t[ProgrammingTable.Users][2] = new ProgrammingRow(2, new Dictionary<string, string> { ["name"] = "Night Crew", ["group"] = "3", ["levels"] = "1=5" });
        });
        Assert.DoesNotContain(plan.Edits, e => e.Table == ProgrammingTable.AuthorityLevels && e.Row == 5);
        Assert.DoesNotContain(plan.Edits, e => e.Table == ProgrammingTable.Users);
        Assert.Contains(plan.Warnings, w => w.Contains("Authority level 5 is already set up differently"));
    }

    [Fact]
    public void A_level_set_up_differently_but_used_by_no_one_is_taken_over()
    {
        Person worker = Worker(new AccessAssignment(Elementary, null, Visiting.Id, null, false));
        PanelPlan plan = Plan(District_(new[] { worker }), ElementaryPanels[0], change: t =>
            t[ProgrammingTable.AuthorityLevels][4] = new ProgrammingRow(5, new Dictionary<string, string> { ["name"] = "Unused", ["allows"] = "1,3,20,25" }));
        Assert.Equal("20,25,74", After(plan, ProgrammingTable.AuthorityLevels, 5, "allows"));
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void Someone_past_their_last_day_is_removed_from_panels_where_XProtect_put_them_and_nowhere_else()
    {
        Person worker = Worker(new AccessAssignment(Elementary, null, Visiting.Id, null, false)) with { ValidUntil = new DateTime(2026, 11, 20) };
        var memory = new PanelMemory();
        memory.Items[ManagedKeys.User(1207)] = new Dictionary<string, string> { ["name"] = "Worker One", ["group"] = "2", ["levels"] = "1=5,2=5,3=5,4=5" };
        void Has(Dictionary<ProgrammingTable, List<ProgrammingRow>> t) =>
            t[ProgrammingTable.Users].Add(new ProgrammingRow(1207, new Dictionary<string, string> { ["name"] = "Worker One", ["group"] = "2", ["levels"] = "1=5,2=5,3=5,4=5" }));

        PanelPlan plan = Plan(District_(new[] { worker }), ElementaryPanels[0], memory, Has);
        Assert.Contains(plan.Edits, e => e.Table == ProgrammingTable.Users && e.Row == 1207 && e.IsRemoveRow);
        Assert.Contains(ManagedKeys.User(1207), plan.Released);

        // Not starting yet: not added either.
        Person later = worker with { ValidUntil = null, ValidFrom = new DateTime(2026, 12, 1) };
        Assert.DoesNotContain(Plan(District_(new[] { later }), ElementaryPanels[0]).Edits, e => e.Table == ProgrammingTable.Users);

        // A panel user XProtect never put there is never removed.
        Assert.DoesNotContain(Plan(District_(), ElementaryPanels[0]).Edits, e => e.IsRemoveRow);
    }

    [Fact]
    public void A_change_made_at_the_panel_is_a_difference_until_it_is_put_back_or_kept()
    {
        Person worker = Worker(new AccessAssignment(Elementary, null, Visiting.Id, null, false));
        SharedProgramming s = District_(new[] { worker });
        var written = new Dictionary<string, string> { ["name"] = "Worker One", ["group"] = "2", ["levels"] = "1=5,2=5,3=5,4=5" };
        var memory = new PanelMemory();
        memory.Items[ManagedKeys.User(1207)] = written;
        memory.Items[ManagedKeys.Level(5)] = new Dictionary<string, string> { ["name"] = Visiting.Name, ["allows"] = "20,25,74" };
        memory.Passcodes[1207] = "stamp-1";
        void AtKeypad(Dictionary<ProgrammingTable, List<ProgrammingRow>> t)
        {
            t[ProgrammingTable.Users].Add(new ProgrammingRow(1207, new Dictionary<string, string> { ["name"] = "Worker One", ["group"] = "2", ["levels"] = "1=3,2=5,3=5,4=5" }));
            t[ProgrammingTable.Cards].Add(new ProgrammingRow(1207, new Dictionary<string, string> { ["cardType"] = "26", ["siteCode"] = "42", ["cardNumber"] = "10233", ["fob"] = "" }));
            t[ProgrammingTable.AuthorityLevels][4] = new ProgrammingRow(5, new Dictionary<string, string> { ["name"] = Visiting.Name, ["allows"] = "20,25,74" });
        }

        PanelPlan plan = Plan(s, ElementaryPanels[0], memory, AtKeypad);
        PanelDifference d = Assert.Single(plan.Differences);
        Assert.Contains("1=3", d.PanelHas);
        Assert.Contains("1=5", d.SharedSays);
        Assert.DoesNotContain(plan.Edits, e => e.Table == ProgrammingTable.Users);
        Assert.Empty(plan.Passcodes);

        memory.PutBack.Add(ManagedKeys.User(1207));
        Assert.Equal("1=5,2=5,3=5,4=5", After(Plan(s, ElementaryPanels[0], memory, AtKeypad), ProgrammingTable.Users, 1207, "levels"));

        memory.PutBack.Clear();
        memory.Accepted[ManagedKeys.User(1207)] = "group=2|levels=1=5,2=5,3=5,4=5|name=Worker One";
        PanelPlan kept = Plan(s, ElementaryPanels[0], memory, AtKeypad);
        Assert.Empty(kept.Differences);
        Assert.DoesNotContain(kept.Edits, e => e.Table == ProgrammingTable.Users || e.Table == ProgrammingTable.Cards);
    }

    [Fact]
    public void Only_what_changed_here_is_written_and_a_new_passcode_goes_where_the_old_one_was_written()
    {
        Person worker = Worker(new AccessAssignment(Elementary, null, Visiting.Id, null, false));
        var memory = new PanelMemory();
        memory.Items[ManagedKeys.User(1207)] = new Dictionary<string, string> { ["name"] = "Old Name", ["group"] = "2", ["levels"] = "1=5,2=5,3=5,4=5" };
        memory.Items[ManagedKeys.Level(5)] = new Dictionary<string, string> { ["name"] = Visiting.Name, ["allows"] = "20,25,74" };
        memory.Passcodes[1207] = "stamp-0";
        void Panel(Dictionary<ProgrammingTable, List<ProgrammingRow>> t)
        {
            t[ProgrammingTable.Users].Add(new ProgrammingRow(1207, new Dictionary<string, string> { ["name"] = "Old Name", ["group"] = "2", ["levels"] = "1=5,2=5,3=5,4=5" }));
            t[ProgrammingTable.Cards].Add(new ProgrammingRow(1207, new Dictionary<string, string> { ["cardType"] = "26", ["siteCode"] = "42", ["cardNumber"] = "10233", ["fob"] = "" }));
            t[ProgrammingTable.AuthorityLevels][4] = new ProgrammingRow(5, new Dictionary<string, string> { ["name"] = Visiting.Name, ["allows"] = "20,25,74" });
        }

        PanelPlan plan = Plan(District_(new[] { worker }), ElementaryPanels[0], memory, Panel);
        ProgrammingEdit name = Assert.Single(plan.Edits, e => e.Table == ProgrammingTable.Users);
        Assert.Equal("name", name.Column);
        Assert.Equal("Old Name", name.Before);
        Assert.Equal(worker.Id, plan.Passcodes[1207]);
        Assert.DoesNotContain(plan.Edits, e => e.Table == ProgrammingTable.AuthorityLevels || e.Table == ProgrammingTable.Cards);
    }

    [Fact]
    public void Save_checks_catch_clashes_before_anything_reaches_a_panel()
    {
        Person a = Worker(new AccessAssignment(Elementary, null, Visiting.Id, null, false));
        Person b = a with { Id = Guid.NewGuid(), Name = "Worker Two", Credential = null };
        Assert.Contains("same user number", SharedValidation.Problem(District_(new[] { a, b })));
        Assert.Contains("same panel authority level", SharedValidation.Problem(District_() with { Profiles = new[] { Staff, Visiting with { PanelLevel = 3 } } }));
        Assert.Contains("15 is the installer's", SharedValidation.Problem(District_() with { Profiles = new[] { Staff with { PanelLevel = 15 } } }));

        var one = new SharedSchedule(Guid.NewGuid(), "One", SharedAction.UnlockDoors, 9, TimeSpan.FromHours(8), Array.Empty<DayOfWeek>(), Array.Empty<Guid>(), HighSchool, Array.Empty<Guid>(), true);
        var two = one with { Id = Guid.NewGuid(), Name = "Two", PanelGroup = District };
        Assert.Contains("use schedule slot 9 on the same panel", SharedValidation.Problem(District_(schedules: new[] { one, two })));
        Assert.Null(SharedValidation.Problem(District_(new[] { a }, new[] { one })));
    }
}
