using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Reports;

namespace XpIntrusion.Core.Tests;

/// <summary>The reports about people, doors, and how a panel is set up: its users, devices and schedules.</summary>
public sealed class ReportMoreTests
{
    /// <summary>A Wednesday afternoon. The last seven days are November 12 to 18.</summary>
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 15, 0, 0, TimeSpan.FromHours(-6));
    private static readonly DateTimeOffset Today = new(2026, 11, 18, 0, 0, 0, TimeSpan.FromHours(-6));
    private static readonly Guid Hq = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Annex = new("99999999-2222-3333-4444-555555555555");
    private static readonly IReadOnlyList<PanelEvent> NoEvents = Array.Empty<PanelEvent>();
    private static readonly KeyValuePair<int, int>[] NoAuthority = Array.Empty<KeyValuePair<int, int>>();

    private long _number;

    private static PanelState Panel(Guid id, string name, PanelProgramming? programming = null, IReadOnlyList<DoorState>? doors = null) =>
        new(id, name, PanelModel.B9512G, ConnectionState.Online, Array.Empty<AreaState>(), Doors: doors, Programming: programming);

    private static SiteSnapshot Site(params PanelState[] panels) => new(panels, Now, false);

    /// <summary>Headquarters with the demo's made-up set-up, and an Annex nothing has been read from.</summary>
    private static SiteSnapshot TwoPanels() => Site(Panel(Hq, "Headquarters", DemoProgramming.Headquarters()), Panel(Annex, "Annex"));

    private static PanelProgramming Users(IReadOnlyList<PanelUserGroup> groups, params PanelUser[] users) => new(null, groups, users, null, null);

    private PanelEvent E(PanelEventKind kind, int daysAgo, string by = "", int number = 0, string name = "", int area = 0, double hour = 12, Guid? panel = null) =>
        new(++_number, Today.AddDays(-daysAgo).AddHours(hour), kind, panel ?? Hq, panel == Annex ? "Annex" : "Headquarters",
            area, area == 0 ? string.Empty : "Area " + area, number, name, by);

    private static Report Build(ReportKind kind, IReadOnlyList<PanelEvent> events, SiteSnapshot site, Guid? panel = null, ReportRange range = ReportRange.Last7Days) =>
        ReportBuilder.Build(new ReportQuery(kind, range, panel), events, site, Now);

    private static string[] Cells(Report report, int row) => report.Detail!.Rows[row].ToArray();

    // ---- The catalog ----

    [Fact]
    public void The_new_reports_have_their_places_and_the_old_ones_keep_their_numbers()
    {
        Assert.Equal(new[] { "Door Activity" }, ReportCatalog.All.Where(e => e.Group == "Doors").Select(e => e.Name));
        Assert.Equal(new[] { "Activity by Person", "Users by Group" }, ReportCatalog.All.Where(e => e.Group == "People").Select(e => e.Name));
        Assert.Equal(new[] { "Panel Connection", "Troubles", "Devices", "Schedules" }, ReportCatalog.All.Where(e => e.Group == "System").Select(e => e.Name));

        // How a panel is set up now is not about a stretch of time. Everything else is.
        Assert.Equal(new[] { ReportKind.UsersByGroup, ReportKind.Devices, ReportKind.Schedules }, ReportCatalog.All.Where(e => !e.CoversTime).Select(e => e.Kind));

        // Every kind is in the catalog once, and the kinds there were keep the numbers they had.
        Assert.Equal(Enum.GetValues<ReportKind>().OrderBy(k => k), ReportCatalog.All.Select(e => e.Kind).OrderBy(k => k));
        Assert.Equal((9, 10, 11), ((int)ReportKind.ActivityByPerson, (int)ReportKind.PanelConnection, (int)ReportKind.Troubles));
    }

    // ---- People ----

    [Fact]
    public void Activity_by_person_counts_everyone_an_event_names_whether_from_xprotect_or_at_the_panel()
    {
        var events = new[]
        {
            E(PanelEventKind.AreaDisarmed, 1, "Sam", area: 1), E(PanelEventKind.AreaAllOn, 1, "sam", area: 1),
            E(PanelEventKind.DoorCycled, 2, "Sam", 1, "Front"), E(PanelEventKind.DoorUnlocked, 2, "Ana", 1, "Front"), E(PanelEventKind.OutputOn, 2, "Ana", 4, "Lights"),
            E(PanelEventKind.PointBypassed, 3, "LAB\\dana", 15, "Door", 1),
            E(PanelEventKind.AreaDisarmed, 1, "Automation", area: 2), E(PanelEventKind.AreaDisarmed, 2, "Automation", area: 2), E(PanelEventKind.AreaDisarmed, 3, "Automation", area: 2),
            E(PanelEventKind.AreaPartOn, 2, area: 2), E(PanelEventKind.DoorLocked, 2, number: 1, name: "Front"),

            // Not something anybody does.
            E(PanelEventKind.PointFaulted, 2, number: 3, name: "Door", area: 1), E(PanelEventKind.DoorTrouble, 2, number: 1, name: "Front"), E(PanelEventKind.PanelOffline, 2),
        };

        Report report = Build(ReportKind.ActivityByPerson, events, TwoPanels());

        // Three people. Automation is a system, counted among the bars but not among the people.
        Assert.Equal((ReportForm.Bars, "3", "People Who Worked a Panel in the Last 7 Days"), (report.Form, report.Hero, report.Caption));
        Assert.Equal("Automation did the most: 3 actions. 2 more were not named: the panel did not say who, or did them by itself.", report.Summary);
        Assert.Equal(new[] { ("Automation", 3.0), ("Sam", 3.0), ("Ana", 2.0), ("LAB\\dana", 1.0), ("Not Named", 2.0) }, report.Bars.Select(b => (b.Label, b.Value)));
        Assert.Equal(("Person", "Actions"), (report.LabelHeading, report.ValueHeading));

        // The table says what each did: armed, disarmed, bypassed, doors, outputs, and all of it.
        Assert.Equal(new[] { "Person", "Armed", "Disarmed", "Bypassed", "Doors", "Outputs", "All Actions" }, report.Detail!.Headings);
        Assert.Equal(new[] { "Automation", "0", "3", "0", "0", "0", "3" }, Cells(report, 0));
        Assert.Equal(new[] { "Sam", "1", "1", "0", "1", "0", "3" }, Cells(report, 1));
        Assert.Equal(new[] { "Ana", "0", "0", "0", "1", "1", "2" }, Cells(report, 2));
        Assert.Equal(new[] { "LAB\\dana", "0", "0", "1", "0", "0", "1" }, Cells(report, 3));
        Assert.Equal(new[] { "Not Named", "1", "0", "0", "1", "0", "2" }, Cells(report, 4));
        Assert.Equal(5, report.Detail.Rows.Count);
    }

    [Fact]
    public void Activity_by_person_says_only_what_its_numbers_say()
    {
        Report one = Build(ReportKind.ActivityByPerson, new[] { E(PanelEventKind.AreaDisarmed, 1, "Ana", area: 1), E(PanelEventKind.AreaAllOn, 1, area: 1) }, TwoPanels());
        Assert.Equal(("1", "Person Who Worked a Panel in the Last 7 Days"), (one.Hero, one.Caption));
        Assert.Equal("Ana did the most: 1 action. 1 more was not named: the panel did not say who, or did it by itself.", one.Summary);

        Report system = Build(ReportKind.ActivityByPerson,
            new[] { E(PanelEventKind.AreaDisarmed, 1, "Sam", area: 1), E(PanelEventKind.AreaDisarmed, 2, "Sam", area: 1), E(PanelEventKind.AreaPartOn, 2, "Automation", area: 1) }, TwoPanels());
        Assert.Equal("Sam did the most: 2 actions. Automation made 1.", system.Summary);
        Assert.Equal("1", system.Hero);

        // Nobody named at all, and nothing at all.
        Report unnamed = Build(ReportKind.ActivityByPerson, new[] { E(PanelEventKind.AreaAllOn, 1, area: 1), E(PanelEventKind.AreaDisarmed, 2, area: 1) }, TwoPanels());
        Assert.Equal(("0", "2 more were not named: the panel did not say who, or did them by itself."), (unnamed.Hero, unnamed.Summary));
        Assert.Equal(new[] { "Not Named" }, unnamed.Bars.Select(b => b.Label));

        Report nothing = Build(ReportKind.ActivityByPerson, NoEvents, TwoPanels());
        Assert.Equal(("0", "Nothing was armed, disarmed, bypassed or switched, and no door was worked."), (nothing.Hero, nothing.Summary));
        Assert.Empty(nothing.Bars);
        Assert.Empty(nothing.Detail!.Rows);

        // What happened on another panel, or before the days asked for, is not counted.
        Report narrowed = Build(ReportKind.ActivityByPerson,
            new[] { E(PanelEventKind.AreaDisarmed, 1, "Ana", area: 1, panel: Annex), E(PanelEventKind.AreaDisarmed, 9, "Ben", area: 1), E(PanelEventKind.AreaDisarmed, 1, "Cy", area: 1) }, TwoPanels(), Hq);
        Assert.Equal(new[] { "Cy" }, narrowed.Bars.Select(b => b.Label));
    }

    [Fact]
    public void Users_by_group_lists_the_panels_users_under_their_groups_with_their_authority()
    {
        Report report = Build(ReportKind.UsersByGroup, NoEvents, TwoPanels());

        Assert.Equal((ReportForm.Bars, "6", "Users on All Panels"), (report.Form, report.Hero, report.Caption));
        Assert.Equal("5 are in a user group and 1 is in none. 1 is without authority in any area.", report.Summary);
        Assert.Equal(new[]
        {
            ("User Group 1 · Day Shift · Headquarters", 2.0), ("User Group 3 · Cleaning Crew · Headquarters", 2.0),
            ("No User Group · Headquarters", 1.0), ("User Group 2 · Night Shift · Headquarters", 1.0),
        }, report.Bars.Select(b => (b.Label, b.Value)));

        // One line for each user, group by group, users in no group last.
        Assert.Equal(new[] { "User", "Panel", "User Group", "Authority" }, report.Detail!.Headings);
        Assert.Equal(6, report.Detail.Rows.Count);
        Assert.Equal(new[] { "User 2 · Operator 2", "Headquarters", "User Group 1 · Day Shift", "Level 2 · Supervisor in Areas 1, 2 and 4" }, Cells(report, 0));
        Assert.Equal(new[] { "User 13 · Cleaner 2", "Headquarters", "User Group 3 · Cleaning Crew", "None in Any Area" }, Cells(report, 4));
        Assert.Equal(new[] { "User 1 · Operator 1", "Headquarters", "None", "Level 1 · Manager in Areas 1 to 6" }, Cells(report, 5));

        // It is how the panel is set up, not history: nothing is said about how far the history goes,
        // and the panel that has not been read is named.
        Assert.Equal("This is how the panel is set up now, as last read. The time range does not apply. The users of Annex have not been read yet.", report.Note);
        Assert.Equal((ReportBuilder.From(ReportRange.Last7Days, Now), Now), (report.From, report.To));
    }

    [Fact]
    public void Users_by_group_for_one_panel_names_it_and_says_so_when_its_users_have_not_been_read()
    {
        Report hq = Build(ReportKind.UsersByGroup, NoEvents, TwoPanels(), Hq);
        Assert.Equal(("6", "Users on Headquarters"), (hq.Hero, hq.Caption));
        Assert.Equal(new[] { "User", "User Group", "Authority" }, hq.Detail!.Headings);
        Assert.Equal("User Group 1 · Day Shift", hq.Bars[0].Label);
        Assert.Equal("This is how the panel is set up now, as last read. The time range does not apply.", hq.Note);

        Report annex = Build(ReportKind.UsersByGroup, NoEvents, TwoPanels(), Annex);
        Assert.Equal(("0", "Users on Annex", "The users have not been read from the panel yet."), (annex.Hero, annex.Caption, annex.Summary));
        Assert.Equal("A panel's users are read when it connects and about once an hour after that.", annex.Note);
        Assert.Empty(annex.Bars);
        Assert.Empty(annex.Detail!.Rows);

        // Users are only known together with their groups.
        var half = new PanelProgramming(null, null, new[] { new PanelUser(1, "Ana", 0, NoAuthority) }, null, null);
        Assert.Equal("The users have not been read from any panel yet.", Build(ReportKind.UsersByGroup, NoEvents, Site(Panel(Hq, "Headquarters", half), Panel(Annex, "Annex"))).Summary);

        Report none = Build(ReportKind.UsersByGroup, NoEvents, SiteSnapshot.Empty);
        Assert.Equal(("0", "Users on All Panels", "No panel is set up.", string.Empty), (none.Hero, none.Caption, none.Summary, none.Note));
    }

    [Fact]
    public void Users_by_group_puts_how_many_are_in_a_group_into_plain_words()
    {
        var named = new[] { new PanelUserGroup(1, "Family") };
        string Said(params PanelUser[] users) => Build(ReportKind.UsersByGroup, NoEvents, Site(Panel(Hq, "Home", Users(named, users)))).Summary;
        PanelUser In(int number, int group) => new(number, "User", group, new[] { new KeyValuePair<int, int>(1, 1) });

        Assert.Equal("No user is set up.", Said());
        Assert.Equal("The user is in a user group.", Said(In(1, 1)));
        Assert.Equal("The user is in no user group.", Said(In(1, 0)));
        Assert.Equal("All 2 are in a user group.", Said(In(1, 1), In(2, 1)));
        Assert.Equal("None of them is in a user group.", Said(In(1, 0), In(2, 0)));
        Assert.Equal("1 is in a user group and 2 are in none.", Said(In(1, 1), In(2, 0), In(3, 0)));
        Assert.Equal("The user is in a user group. 1 is without authority in any area.", Said(new PanelUser(1, "Ana", 1, NoAuthority)));

        // A named group with nobody in it is still a bar, at nothing. A user without a name is known by number.
        Report report = Build(ReportKind.UsersByGroup, NoEvents, Site(Panel(Hq, "Home", Users(named, new PanelUser(7, " ", 0, NoAuthority)))));
        Assert.Equal(new[] { ("No User Group", 1.0), ("User Group 1 · Family", 0.0) }, report.Bars.Select(b => (b.Label, b.Value)));
        Assert.Equal(new[] { "User 7", "None", "None in Any Area" }, Cells(report, 0));
    }

    // ---- Doors ----

    [Fact]
    public void Door_activity_counts_cycles_unlocks_and_secures_by_day_and_by_door()
    {
        var doors = new[] { new DoorState(1, "Front", DoorMode.Locked, null), new DoorState(2, "Side", DoorMode.Locked, null) };
        SiteSnapshot site = Site(Panel(Hq, "Headquarters", doors: doors), Panel(Annex, "Annex", doors: Array.Empty<DoorState>()));
        var events = new[]
        {
            E(PanelEventKind.DoorCycled, 1, "Sam", 1, "Front"), E(PanelEventKind.DoorCycled, 1, "Ana", 1, "Front", hour: 13), E(PanelEventKind.DoorCycled, 2, number: 1, name: "Front"),
            E(PanelEventKind.DoorUnlocked, 2, "Sam", 1, "Front"), E(PanelEventKind.DoorLocked, 2, "Sam", 1, "Front", hour: 17),
            E(PanelEventKind.DoorSecured, 3, "LAB\\dana", 2, "Side"), E(PanelEventKind.DoorTrouble, 3, number: 2, name: "Side"),

            // A door the panel no longer has is still in the history, under the name it had.
            E(PanelEventKind.DoorCycled, 4, number: 9, name: "Old Door"),
        };

        Report report = Build(ReportKind.DoorActivity, events, site);

        // A door locking again is the end of an unlock or a secure, and is not counted by itself.
        Assert.Equal((ReportForm.Columns, "6", "Door Actions in the Last 7 Days"), (report.Form, report.Hero, report.Caption));
        Assert.Equal("4 cycles, 1 unlock and 1 secure. D1 - Front · Headquarters was worked most: 4 times. 1 door trouble was reported.", report.Summary);
        Assert.Equal(new[] { 0.0, 0.0, 1.0, 1.0, 2.0, 2.0, 0.0 }, report.Bars.Select(b => b.Value));
        Assert.Equal(("Nov 17", "Nov 17 · 2 Door Actions"), (report.Bars[5].Label, report.Bars[5].Tip));

        Assert.Equal(new[] { "Door", "Cycled", "Unlocked", "Secured", "Trouble", "All Actions" }, report.Detail!.Headings);
        Assert.Equal(new[] { "D1 - Front · Headquarters", "3", "1", "0", "0", "4" }, Cells(report, 0));
        Assert.Equal(new[] { "D2 - Side · Headquarters", "0", "0", "1", "1", "1" }, Cells(report, 1));
        Assert.Equal(new[] { "D9 - Old Door · Headquarters", "1", "0", "0", "0", "1" }, Cells(report, 2));

        // For one panel the doors are not said to be its doors on every line.
        Assert.Equal("D1 - Front", Cells(Build(ReportKind.DoorActivity, events, site, Hq), 0)[0]);
    }

    [Fact]
    public void Door_activity_with_nothing_to_count_says_why()
    {
        var door = new[] { new DoorState(1, "Door 1", DoorMode.Locked, null) };

        Report quiet = Build(ReportKind.DoorActivity, NoEvents, Site(Panel(Hq, "Headquarters", doors: door)));
        Assert.Equal(("0", "No door was cycled, unlocked or secured."), (quiet.Hero, quiet.Summary));
        Assert.Equal(7, quiet.Bars.Count);

        // The panel's door is listed all the same, with nothing against it. Its made-up name adds nothing to its number.
        Assert.Equal(new[] { "D1", "0", "0", "0", "0", "0" }, Cells(quiet, 0));

        Assert.Equal("The panel has no doors.", Build(ReportKind.DoorActivity, NoEvents, Site(Panel(Hq, "Headquarters", doors: Array.Empty<DoorState>()))).Summary);
        Assert.Equal("The doors have not been read from the panel yet.", Build(ReportKind.DoorActivity, NoEvents, Site(Panel(Hq, "Headquarters"))).Summary);
        Assert.Equal("The doors have not been read from any panel yet.", Build(ReportKind.DoorActivity, NoEvents, TwoPanels()).Summary);
        Assert.Equal("No door was cycled, unlocked or secured.", Build(ReportKind.DoorActivity, NoEvents, SiteSnapshot.Empty).Summary);

        // One action is one action, and trouble alone is said by itself.
        Report one = Build(ReportKind.DoorActivity, new[] { E(PanelEventKind.DoorCycled, 1, number: 1, name: "Front"), E(PanelEventKind.DoorTrouble, 1, number: 1, name: "Front"), E(PanelEventKind.DoorTrouble, 2, number: 1, name: "Front") },
            Site(Panel(Hq, "Headquarters", doors: door)));
        Assert.Equal(("1", "Door Action in the Last 7 Days", "1 cycle, 0 unlocks and 0 secures. 2 door troubles were reported."), (one.Hero, one.Caption, one.Summary));
    }

    // ---- How a panel is set up ----

    [Fact]
    public void Devices_lists_what_is_on_the_bus_and_how_each_stands()
    {
        Report report = Build(ReportKind.Devices, NoEvents, TwoPanels(), Hq);

        Assert.Equal((ReportForm.Bars, "6", "Devices on Headquarters"), (report.Form, report.Hero, report.Caption));
        Assert.Equal("1 is not answering. 1 is tampered.", report.Summary);
        Assert.Equal(new[] { ("Keypads", 3.0), ("Door Controllers", 1.0), ("Input Modules", 1.0), ("Wireless Receivers", 1.0) }, report.Bars.Select(b => (b.Label, b.Value)));

        // Keypads first, then what people touch less.
        Assert.Equal(new[] { "Device", "Status", "Firmware", "Voltage" }, report.Detail!.Headings);
        Assert.Equal(new[] { "Keypad 1", "Normal", "1.1.22", "13.65 V" }, Cells(report, 0));
        Assert.Equal(new[] { "Keypad 3", "Not Answering", "1.0.9", "" }, Cells(report, 2));
        Assert.Equal(new[] { "Input Module 1", "Tampered", "2.0.4", "13.58 V" }, Cells(report, 4));
        Assert.Equal("This is how the panel is set up now, as last read. The time range does not apply.", report.Note);

        // Over every panel, each line says which panel, and the one that was not read is named.
        Report all = Build(ReportKind.Devices, NoEvents, TwoPanels());
        Assert.Equal("Devices on All Panels", all.Caption);
        Assert.Equal(new[] { "Keypad 1", "Headquarters", "Normal", "1.1.22", "13.65 V" }, Cells(all, 0));
        Assert.EndsWith("The devices of Annex have not been read yet.", all.Note);
    }

    [Fact]
    public void Devices_says_so_when_all_is_well_when_nothing_answered_and_when_nothing_was_read()
    {
        PanelProgramming With(params PanelDevice[] devices) => new(devices, null, null, null, null);

        Report well = Build(ReportKind.Devices, NoEvents, Site(Panel(Hq, "Home", With(new PanelDevice(PanelDeviceKind.Keypad, 1, string.Empty, true, false, false, null)))));
        Assert.Equal(("1", "Device on Home", "It is answering, with no tamper and no trouble."), (well.Hero, well.Caption, well.Summary));
        Assert.Equal(new[] { "Keypad 1", "Normal", "Not Told", "" }, Cells(well, 0));

        // A read from a real panel only lists what answers, and the report says where to look for what does not.
        Assert.EndsWith("Only devices that answer are read from a panel. One that has stopped answering is marked Not Answering under its panel in the Management Client.", well.Note);

        Report two = Build(ReportKind.Devices, NoEvents, Site(Panel(Hq, "Home", With(
            new PanelDevice(PanelDeviceKind.Keypad, 1, "1.0.0", true, false, true, 13000), new PanelDevice(PanelDeviceKind.PowerSupply, 2, "1.0.0", true, false, false, 13100)))));
        Assert.Equal("1 is in trouble.", two.Summary);
        Assert.Equal(new[] { "Keypads", "Power Supplies" }, two.Bars.Select(b => b.Label));

        Assert.Equal("No keypad or module answered on the bus.", Build(ReportKind.Devices, NoEvents, Site(Panel(Hq, "Home", With()))).Summary);

        Report unread = Build(ReportKind.Devices, NoEvents, Site(Panel(Hq, "Home")));
        Assert.Equal(("0", "The devices have not been read from the panel yet.", "A panel's devices are read when it connects and about once an hour after that."), (unread.Hero, unread.Summary, unread.Note));
    }

    [Fact]
    public void Schedules_lists_the_ones_that_are_set_up_and_shows_how_many_are_on_each_day_of_the_week()
    {
        Report report = Build(ReportKind.Schedules, NoEvents, TwoPanels(), Hq);

        Assert.Equal((ReportForm.Columns, "4", "Schedules Set Up on Headquarters"), (report.Form, report.Hero, report.Caption));
        Assert.Equal("3 are on and 1 is off. What a schedule does when it runs is set in the panel's programming and is not told.", report.Summary);

        // Two run on each working day. The one for the weekend is off, and the one for a date is not a day of the week.
        Assert.Equal(new[] { ("Sun", 0.0), ("Mon", 2.0), ("Tue", 2.0), ("Wed", 2.0), ("Thu", 2.0), ("Fri", 2.0), ("Sat", 0.0) }, report.Bars.Select(b => (b.Label, b.Value)));
        Assert.Equal("Monday · 2 Schedules On", report.Bars[1].Tip);
        Assert.Equal(("Day of the Week", "Schedules On"), (report.LabelHeading, report.ValueHeading));

        Assert.Equal(new[] { "Schedule", "Runs", "On", "On Holidays", "Time Can Be Changed at a Keypad" }, report.Detail!.Headings);
        Assert.Equal(new[] { "Schedule 1", "Mon to Fri at 10:30 PM", "Yes", "Does Not Run", "No" }, Cells(report, 0));
        Assert.Equal(new[] { "Schedule 2", "Mon to Fri at 6:00 AM", "Yes", "Does Not Run", "Yes" }, Cells(report, 1));
        Assert.Equal(new[] { "Schedule 3", "Sat, Sun at 6:00 PM", "No", "Runs as on Any Day", "No" }, Cells(report, 2));
        Assert.Equal(new[] { "Schedule 4", "December 31 at 4:00 PM", "Yes", "Runs as on Any Day", "No" }, Cells(report, 3));
        Assert.Equal("This is how the panel is set up now, as last read. The time range does not apply.", report.Note);
    }

    [Fact]
    public void Schedules_says_whether_they_are_on_in_plain_words()
    {
        PanelSchedule Sked(int number, bool on) => new(number, on, new[] { false, true, false, false, false, false, false }, 0, 0, 8, 0, false, false);
        string Said(params PanelSchedule[] schedules) =>
            Build(ReportKind.Schedules, NoEvents, Site(Panel(Hq, "Home", new PanelProgramming(null, null, null, null, schedules)))).Summary.Split(new[] { " What " }, StringSplitOptions.None)[0];

        Assert.Equal("No schedule is set up.", Said());
        Assert.Equal("It is on.", Said(Sked(1, true)));
        Assert.Equal("It is off.", Said(Sked(1, false)));
        Assert.Equal("All are on.", Said(Sked(1, true), Sked(2, true)));
        Assert.Equal("All are off.", Said(Sked(1, false), Sked(2, false)));
        Assert.Equal("1 is on and 2 are off.", Said(Sked(1, true), Sked(2, false), Sked(3, false)));

        Report unread = Build(ReportKind.Schedules, NoEvents, Site(Panel(Hq, "Home")));
        Assert.Equal(("0", "Schedule" + "s Set Up on Home", "The schedules have not been read from the panel yet."), (unread.Hero, unread.Caption, unread.Summary));
        Assert.Equal(7, unread.Bars.Count);
        Assert.All(unread.Bars, b => Assert.Equal(0, b.Value));
    }

    // ---- The file and the way to a client ----

    [Fact]
    public void A_reports_fuller_table_is_in_the_file_a_spreadsheet_opens_after_its_bars()
    {
        string csv = Build(ReportKind.UsersByGroup, NoEvents, TwoPanels(), Hq).ToCsv();
        string[] lines = csv.Split(new[] { "\r\n" }, StringSplitOptions.None);

        Assert.Equal("Users by Group,Users on Headquarters: 6", lines[0]);
        Assert.Equal("User Group,Users", lines[2]);
        Assert.Equal("User Group 1 · Day Shift,2", lines[3]);

        // An empty line, then the table with its own headings. A cell with a comma in it is quoted.
        Assert.Equal(new[] { string.Empty, "User,User Group,Authority" }, lines.Skip(7).Take(2));
        Assert.Equal("User 2 · Operator 2,User Group 1 · Day Shift,\"Level 2 · Supervisor in Areas 1, 2 and 4\"", lines[9]);
        Assert.Equal("User 1 · Operator 1,None,Level 1 · Manager in Areas 1 to 6", lines[14]);

        // A report that is all in its bars is written as it always was.
        Assert.DoesNotContain("\r\n\r\n", Build(ReportKind.Troubles, NoEvents, TwoPanels()).ToCsv());
    }

    [Fact]
    public void A_reports_fuller_table_crosses_to_a_client_whole_and_always_lines_up()
    {
        Report sent = Build(ReportKind.Schedules, NoEvents, TwoPanels(), Hq);

        Report? read = ReportLinkJson.ReadReply(ReportLinkJson.WriteReply("r1", sent, string.Empty), out string id, out string problem);

        Assert.Equal(("r1", string.Empty), (id, problem));
        Assert.Equal((sent.Kind, sent.Name, sent.Hero, sent.Caption, sent.Summary, sent.Note), (read!.Kind, read.Name, read.Hero, read.Caption, read.Summary, read.Note));
        Assert.Equal(sent.Detail!.Headings, read.Detail!.Headings);
        Assert.Equal(sent.Detail.Rows.Select(r => string.Join("|", r)), read.Detail.Rows.Select(r => string.Join("|", r)));
        Assert.Equal(sent.Bars, read.Bars);

        // A row that came short or long is made as long as the headings.
        var ragged = sent with { Detail = new ReportTable(new[] { "A", "B" }, new IReadOnlyList<string>[] { new[] { "1" }, new[] { "1", "2", "3" } }) };
        Report? evened = ReportLinkJson.ReadReply(ReportLinkJson.WriteReply("r2", ragged, string.Empty), out _, out _);
        Assert.Equal(new[] { "1|", "1|2" }, evened!.Detail!.Rows.Select(r => string.Join("|", r)));

        // A report without one arrives without one.
        Report? plain = ReportLinkJson.ReadReply(ReportLinkJson.WriteReply("r3", Build(ReportKind.Troubles, NoEvents, TwoPanels()), string.Empty), out _, out _);
        Assert.Null(plain!.Detail);
    }

    // ---- The made-up months behind the demo site ----

    [Fact]
    public void The_made_up_months_have_doors_in_use_and_people_at_the_panel()
    {
        using var demo = new DemoSiteFeed(() => Now);
        demo.Start();
        IReadOnlyList<PanelEvent> events = DemoHistory.Events(demo.Current, Now);

        // Every door event is about a door its panel has, and belongs to the panel, not to an area.
        List<PanelEvent> doors = events.Where(e => e.IsAboutDoor).ToList();
        Assert.True(doors.Count > 500);
        Assert.All(doors, e =>
        {
            DoorState door = demo.Current.Panels.Single(p => p.Id == e.PanelId).Doors!.Single(d => d.Number == e.PointNumber);
            Assert.Equal((door.Name, 0), (e.PointName, e.AreaNumber));
        });
        Assert.Contains(doors, e => e.Kind == PanelEventKind.DoorCycled);
        Assert.Contains(doors, e => e.Kind == PanelEventKind.DoorUnlocked);
        Assert.Contains(doors, e => e.Kind == PanelEventKind.DoorSecured);

        // Disarming is named by the panel's own users as well as by operators; some arming by another system; some by nobody.
        Assert.Contains(events, e => e.Kind == PanelEventKind.AreaDisarmed && e.By == "Cleaner 1");
        Assert.Contains(events, e => e.Kind == PanelEventKind.AreaDisarmed && e.By == "Operator 7");
        Assert.Contains(events, e => e.By == "Automation");
        Assert.Contains(events, e => e.Kind == PanelEventKind.AreaAllOn && e.By.Length == 0);

        // So every new report has something to show on the demo site.
        Report people = ReportBuilder.Build(new ReportQuery(ReportKind.ActivityByPerson, ReportRange.Last30Days, null), events, demo.Current, Now);
        Assert.True(people.Bars.Count >= 5);
        Report used = ReportBuilder.Build(new ReportQuery(ReportKind.DoorActivity, ReportRange.Last30Days, null), events, demo.Current, Now);
        Assert.Equal(4, used.Detail!.Rows.Count);
        Assert.Equal(string.Empty, used.Note);
        foreach (ReportKind kind in new[] { ReportKind.UsersByGroup, ReportKind.Devices, ReportKind.Schedules })
        {
            Report report = ReportBuilder.Build(new ReportQuery(kind, ReportRange.Last30Days, null), events, demo.Current, Now);
            Assert.NotEqual("0", report.Hero);
            Assert.NotEmpty(report.Detail!.Rows);
        }
    }
}
