using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Programming;
using Xunit;

namespace XpIntrusion.Core.Tests;

public class ProgrammingDraftTests
{
    private static readonly Guid Panel = new Guid("3f1c2a90-5b7e-4d21-9c3a-0a1b2c3d4e01");
    private static readonly IReadOnlyList<ProgrammingTableInfo> Tables = ProgrammingSchema.Tables(ProgrammingSchema.Limits.B9512G);

    private static ProgrammingRow Row(int n, params (string Key, string Value)[] cells) => new ProgrammingRow(n, cells.ToDictionary(c => c.Key, c => c.Value));

    private static ProgrammingSheet Sheet() => new ProgrammingSheet(Panel, DateTimeOffset.UtcNow, new Dictionary<ProgrammingTable, IReadOnlyList<ProgrammingRow>>
    {
        [ProgrammingTable.Areas] = new[] { Row(1, ("name", "Office")), Row(2, ("name", "Ground Floor")) },
        [ProgrammingTable.Points] = new[] { Row(14, ("name", "Kitchen"), ("area", "2"), ("profile", "3"), ("bypassable", "true")) },
        [ProgrammingTable.Users] = new[] { Row(2, ("name", "User Two"), ("group", "1"), ("levels", "1=3,2=3")) },
        [ProgrammingTable.AuthorityLevels] = new[] { Row(3, ("name", "Arm and Disarm"), ("allows", "")) },
        [ProgrammingTable.UserGroups] = new[] { Row(1, ("name", "Staff")) },
    });

    [Fact]
    public void A_cell_set_back_to_what_was_read_is_no_longer_a_change()
    {
        var draft = new ProgrammingDraft(Sheet(), Tables);
        Assert.True(draft.Set(ProgrammingTable.Points, 14, "name", "Kitchen Window"));
        Assert.Equal(1, draft.Count);
        Assert.Equal("Kitchen Window", draft.Value(ProgrammingTable.Points, 14, "name"));
        Assert.True(draft.Set(ProgrammingTable.Points, 14, "name", "Kitchen"));
        Assert.True(draft.IsEmpty);
    }

    [Fact]
    public void Read_only_columns_and_unknown_rows_are_refused()
    {
        var draft = new ProgrammingDraft(Sheet(), Tables);
        Assert.False(draft.Set(ProgrammingTable.Points, 14, "profile", "5"));
        Assert.False(draft.Set(ProgrammingTable.Points, 99, "name", "Nowhere"));
        Assert.False(draft.Set(ProgrammingTable.Points, 14, "nope", "x"));
        Assert.True(draft.IsEmpty);
    }

    [Fact]
    public void Edits_carry_what_was_seen_but_never_a_passcode_and_added_rows_come_first()
    {
        var draft = new ProgrammingDraft(Sheet(), Tables);
        draft.Set(ProgrammingTable.Users, 2, "levels", "1=3,2=1");
        draft.Set(ProgrammingTable.Users, 2, "passcode", "123456");
        int added = draft.NextFreeRow(ProgrammingTable.Users);
        Assert.Equal(1, added);
        Assert.True(draft.AddRow(ProgrammingTable.Users, added));
        draft.Set(ProgrammingTable.Users, added, "name", "New Person");

        var edits = draft.Edits();
        Assert.True(edits[0].IsAddRow);
        var passcode = edits.Single(e => e.Column == "passcode");
        Assert.Null(passcode.Before);
        Assert.DoesNotContain("123456", passcode.ForLog(Tables.First(t => t.Table == ProgrammingTable.Users).Column("passcode")));
        Assert.Equal("1=3,2=3", edits.Single(e => e.Column == "levels").Before);
        Assert.Null(edits.Single(e => e.Row == added && e.Column == "name").Before);
    }

    [Fact]
    public void The_reply_clears_what_was_done_keeps_refusals_and_drops_passcodes_either_way()
    {
        var draft = new ProgrammingDraft(Sheet(), Tables);
        draft.Set(ProgrammingTable.Points, 14, "name", "Kitchen Window");
        draft.Set(ProgrammingTable.Users, 2, "passcode", "123456");
        draft.Set(ProgrammingTable.Users, 2, "group", "0");
        var edits = draft.Edits();
        var reply = new ProgrammingChangeReply("r1", edits.Select(e => new ProgrammingEditResult(e, e.Column == "name", e.Column == "name" ? null : "The panel already has a user with that passcode.")).ToList());
        draft.Apply(reply);

        Assert.False(draft.IsChanged(ProgrammingTable.Points, 14, "name"));
        Assert.False(draft.IsChanged(ProgrammingTable.Users, 2, "passcode"));
        Assert.True(draft.IsChanged(ProgrammingTable.Users, 2, "group"));
        Assert.Equal("The panel already has a user with that passcode.", draft.Problem(ProgrammingTable.Users, 2, "passcode"));
    }

    [Fact]
    public void A_fresh_read_drops_changes_the_panel_now_holds()
    {
        var draft = new ProgrammingDraft(Sheet(), Tables);
        draft.Set(ProgrammingTable.Points, 14, "name", "Kitchen Window");
        draft.Set(ProgrammingTable.Areas, 1, "name", "Front Office");
        var fresh = new ProgrammingSheet(Panel, DateTimeOffset.UtcNow, new Dictionary<ProgrammingTable, IReadOnlyList<ProgrammingRow>>
        {
            [ProgrammingTable.Areas] = new[] { Row(1, ("name", "Office")) },
            [ProgrammingTable.Points] = new[] { Row(14, ("name", "Kitchen Window")) },
        });
        draft.Rebase(fresh);
        Assert.False(draft.IsChanged(ProgrammingTable.Points, 14, "name"));
        Assert.True(draft.IsChanged(ProgrammingTable.Areas, 1, "name"));
    }

    [Fact]
    public void Removing_a_read_user_drops_its_cell_changes_and_problems_are_listed()
    {
        var draft = new ProgrammingDraft(Sheet(), Tables);
        draft.Set(ProgrammingTable.Users, 2, "name", new string('x', 40));
        Assert.Single(draft.Problems());
        Assert.True(draft.RemoveRow(ProgrammingTable.Users, 2));
        Assert.True(draft.IsRemoved(ProgrammingTable.Users, 2));
        Assert.Empty(draft.Problems());
        Assert.Equal("remove", draft.Edits().Single().After);
        Assert.True(draft.RemoveRow(ProgrammingTable.Users, 2));
        Assert.True(draft.IsEmpty);
    }
}

public class ProgrammingTextTests
{
    private static readonly IReadOnlyList<ProgrammingTableInfo> Tables = ProgrammingSchema.Tables(ProgrammingSchema.Limits.B9512G);
    private static readonly ProgrammingNames Names = new ProgrammingNames(
        new Dictionary<int, string> { [1] = "Office", [2] = "Ground Floor" },
        new Dictionary<int, string> { [1] = "Master", [3] = "Arm and Disarm" },
        new Dictionary<int, string> { [1] = "Staff" },
        null);

    private static ProgrammingColumn Col(ProgrammingTable t, string key) => Tables.First(x => x.Table == t).Column(key)!;

    [Theory]
    [InlineData("Mon,Tue,Wed,Thu,Fri", "Mon–Fri")]
    [InlineData("Sat,Sun", "Sat, Sun")]
    [InlineData("Mon,Tue,Wed,Thu,Fri,Sat,Sun", "Every Day")]
    [InlineData("Mon,Wed,Thu,Fri", "Mon, Wed–Fri")]
    [InlineData("", "No Days")]
    public void Days_read_as_people_say_them_and_come_back(string value, string shown)
    {
        var days = Col(ProgrammingTable.Schedules, "days");
        Assert.Equal(shown, ProgrammingText.Display(days, value, Names));
        Assert.Equal(value, ProgrammingText.Parse(days, shown, Names));
    }

    [Fact]
    public void Area_levels_name_their_areas_and_read_back_from_names_or_numbers()
    {
        var levels = Col(ProgrammingTable.Users, "levels");
        Assert.Equal("All Areas: Arm and Disarm", ProgrammingText.Display(levels, "1=3,2=3", Names));
        Assert.Equal("Office: L3, Ground Floor: L1", ProgrammingText.Display(levels, "1=3,2=1", Names));
        Assert.Equal("1=3,2=1", ProgrammingText.Parse(levels, "Office: L3, Ground Floor: L1", Names));
        Assert.Equal("1=3,2=3", ProgrammingText.Parse(levels, "All Areas: Arm and Disarm", Names));
        Assert.Equal("1=3,2=1", ProgrammingText.Parse(levels, "2=1,1=3", Names));
        Assert.Equal(string.Empty, ProgrammingText.Parse(levels, "No Access", Names));
    }

    [Fact]
    public void Typed_values_are_tidied_into_the_columns_form()
    {
        Assert.Equal("07:30", ProgrammingText.Parse(Col(ProgrammingTable.Schedules, "time"), "7:30", Names));
        Assert.Equal("23:00", ProgrammingText.Parse(Col(ProgrammingTable.Schedules, "time"), "2300", Names));
        Assert.Equal("true", ProgrammingText.Parse(Col(ProgrammingTable.Schedules, "enabled"), "Yes", Names));
        Assert.Equal("3", ProgrammingText.Parse(Col(ProgrammingTable.Schedules, "function"), "Part On (Delay)", Names));
        Assert.Equal("12-25", ProgrammingText.Parse(Col(ProgrammingTable.Schedules, "date"), "Dec 25", Names));
        Assert.Equal("1,2", ProgrammingText.Parse(Col(ProgrammingTable.Schedules, "areas"), "Office, Ground Floor", Names));
        Assert.Equal("1", ProgrammingText.Parse(Col(ProgrammingTable.Users, "group"), "1 · Staff", Names));
        Assert.Equal("11-26,12-25", ProgrammingText.Parse(Col(ProgrammingTable.Holidays, "dates"), "2 dates: Dec 25, Nov 26", Names));
        Assert.Equal("not a time", ProgrammingText.Parse(Col(ProgrammingTable.Schedules, "time"), "not a time", Names));
    }

    [Fact]
    public void Secrets_never_show_and_holiday_lists_read_as_lists()
    {
        Assert.Equal("••••••", ProgrammingText.Display(Col(ProgrammingTable.Users, "passcode"), "", Names));
        Assert.Equal("New Passcode", ProgrammingText.Display(Col(ProgrammingTable.Users, "passcode"), "123456", Names));
        Assert.Equal("List 1, List 3", ProgrammingText.Display(Col(ProgrammingTable.Schedules, "holidays"), "1,3", Names));
        Assert.True(ProgrammingText.NeedsEditor(Col(ProgrammingTable.Users, "passcode")));
        Assert.False(ProgrammingText.NeedsEditor(Col(ProgrammingTable.Points, "name")));
    }

    [Fact]
    public void Pasted_text_splits_into_rows_and_cells()
    {
        var rows = ProgrammingText.SplitPaste("Front Door\tDoor\r\nRear Door\tDoor\r\n");
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { "Rear Door", "Door" }, rows[1]);
    }
}

public class PanelSearchTests
{
    [Theory]
    [InlineData("192.168.1.1", "192.168.1.254", "7700", null, 254)]
    [InlineData("192.168.1.10", "192.168.1.9", "7700", "The first address comes after the last.", 0)]
    [InlineData("192.168.1.1", "192.168.2.1", "7700", "Both addresses must be in the same range (the first three numbers the same).", 0)]
    [InlineData("192.168.1", "192.168.1.9", "7700", "The first address is not an IPv4 address like 192.168.1.1.", 0)]
    [InlineData("192.168.1.1", "192.168.1.9", "0", "The port must be a number from 1 to 65535.", 0)]
    public void Ranges_are_checked_before_searching(string from, string to, string port, string? problem, int count)
    {
        Assert.Equal(problem, PanelSearch.Problem(from, to, port, out int n));
        if (problem == null) Assert.Equal(count, n);
    }

    [Fact]
    public void The_access_control_line_reads_back_as_a_panels_list_entry()
    {
        string line = PanelSearch.AccessControlLine("Ware=house;", "192.168.1.31", 7700);
        Assert.Equal("Warehouse=192.168.1.31", line);
        var (entries, problem) = Config.PanelList.Parse(PanelSearch.AccessControlLine("Annex", "192.168.1.40", 7701));
        Assert.Equal(string.Empty, problem ?? string.Empty);
        Assert.Equal(7701, entries!.Single().Port);
    }
}

public class PointPlannerTests
{
    private static PlanArea Area(int n, string name, int doors, int windows, int motion, int glass, int fire, int other) =>
        new PlanArea(n, name, new Dictionary<PlanDevice, int>
        {
            [PlanDevice.Door] = doors, [PlanDevice.Window] = windows, [PlanDevice.Motion] = motion,
            [PlanDevice.GlassBreak] = glass, [PlanDevice.Fire] = fire, [PlanDevice.Other] = other,
        });

    [Fact]
    public void Each_area_gets_its_own_block_doors_first_fire_last_and_spares_are_left()
    {
        var plan = PointPlanner.Plan(new[]
        {
            Area(1, "Office", 2, 2, 1, 0, 1, 2),
            Area(2, "Ground Floor", 2, 4, 2, 2, 1, 0),
        }, new PlanOptions(SparePerModule: 2, InstalledModules: 1), ModuleLayout.PlaceholderB9512G);

        Assert.Empty(plan.Problems);
        Assert.Equal(8, plan.OnboardUsed);
        var office = plan.Points.Where(p => p.Area == 1).ToList();
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8 }, office.Select(p => p.Point));
        Assert.Equal(PlanDevice.Door, office[0].Device);
        Assert.Equal("Entry Delay", office[0].Profile);
        Assert.Equal("Perimeter Instant", office[1].Profile);
        Assert.Equal(PlanDevice.Fire, office.Last().Device);

        // Ground Floor: 11 devices over modules 1 and 2, six usable inputs each (two spare).
        var ground = plan.Points.Where(p => p.Area == 2).ToList();
        Assert.Equal(11, ground[0].Point);
        Assert.Equal(1, ground[0].Module);
        Assert.Equal(new[] { 11, 12, 13, 14, 15, 16, 19, 20, 21, 22, 23 }, ground.Select(p => p.Point));
        Assert.Equal(2, plan.ModulesNeeded);
        Assert.Equal(new[] { 2 }, plan.NewModuleAddresses);
        Assert.Contains(plan.Lines, l => l.NeedsNewModule && l.Module == 2);
        Assert.Equal("Office Door 1", office[0].Name);
    }

    [Fact]
    public void Areas_can_share_blocks_and_what_does_not_fit_is_said()
    {
        var shared = PointPlanner.Plan(new[] { Area(1, "A", 1, 0, 0, 0, 0, 0), Area(2, "B", 1, 0, 0, 0, 0, 0) },
            new PlanOptions(OneAreaPerModule: false), ModuleLayout.PlaceholderB9512G);
        Assert.Equal(new[] { 1, 2 }, shared.Points.Select(p => p.Point));

        var tiny = new ModuleLayout("Test", 1, 2, 4, 11, 8, 1, 20, true, "Test layout");
        var plan = PointPlanner.Plan(new[] { Area(1, "A", 10, 0, 0, 0, 0, 0) }, new PlanOptions(SparePerModule: 0), tiny);
        Assert.Equal(6, plan.Points.Count);
        Assert.Single(plan.Problems);
    }

    [Fact]
    public void The_placeholder_layout_says_it_is_one()
    {
        Assert.True(ModuleLayout.PlaceholderB9512G.IsPlaceholder);
        Assert.Contains("confirm", ModuleLayout.PlaceholderB9512G.Note, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(19, ModuleLayout.PlaceholderB9512G.FirstPointOf(2));
    }
}
