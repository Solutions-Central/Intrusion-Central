using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Tests;

public class WorkspaceTreeTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 2, 15, 20, TimeSpan.Zero);
    private static readonly SiteSnapshot Demo = DemoSiteFeed.Build(Now);

    private static SiteSnapshot OnePanel(ArmState arm, PointStatus doorStatus)
    {
        var area = new AreaState(1, "House", arm, 2, new[]
        {
            new PointState(1, "Front Door", PointKind.DoorContact, doorStatus, null),
            new PointState(2, "Hall Motion", PointKind.Motion, PointStatus.Normal, null),
        }, null);
        return new SiteSnapshot(new[] { new PanelState(Guid.NewGuid(), "Home", PanelModel.B9512G, ConnectionState.Online, new[] { area }) }, Now, false);
    }

    [Fact]
    public void Rows_that_opened_for_an_alarm_stay_open_when_the_alarm_ends()
    {
        var expanded = new Dictionary<string, bool>();
        WorkspaceTree.RememberOpen(WorkspaceTree.Build(Demo, null, WorkspaceStatusFilter.All, expanded), expanded);

        // The same site with the alarm over.
        var calm = Demo with
        {
            Panels = Demo.Panels.Select(p => p with
            {
                Areas = p.Areas.Select(a => a with
                {
                    Points = a.Points.Select(pt => pt.Status == PointStatus.Alarm ? pt with { Status = PointStatus.Normal } : pt).ToList(),
                }).ToList(),
            }).ToList(),
        };

        var forgotten = WorkspaceTree.Build(calm, null, WorkspaceStatusFilter.All);
        var remembered = WorkspaceTree.Build(calm, null, WorkspaceStatusFilter.All, expanded);

        Assert.Equal(3, forgotten.Count);
        Assert.Equal(26, remembered.Count);
        Assert.True(remembered[0].IsExpanded);
        Assert.False(remembered.Single(r => r.Name.StartsWith("Annex")).IsExpanded);
    }

    [Fact]
    public void A_row_the_operator_closed_is_not_reopened_by_remembering()
    {
        var rows = WorkspaceTree.Build(Demo, null, WorkspaceStatusFilter.All);
        var expanded = new Dictionary<string, bool> { [rows[0].Key] = false };

        WorkspaceTree.RememberOpen(rows, expanded);

        Assert.False(expanded[rows[0].Key]);
    }

    [Fact]
    public void Only_the_panel_and_area_in_alarm_start_open()
    {
        var rows = WorkspaceTree.Build(Demo, null, WorkspaceStatusFilter.All);

        // Headquarters open with its six areas, Warehouse open with its eight points, the two quiet panels closed.
        // After its areas, Headquarters lists its doors and its outputs, each closed until asked for, then its
        // keypads and devices, open because two of them have a problem.
        Assert.Equal(26, rows.Count);
        Assert.Equal(new[] { "Doors", "Outputs", "Keypads and Devices" }, rows.Where(r => r.Kind == WorkspaceRowKind.Group).Select(r => r.Name));
        Assert.Equal(new[] { false, false, true }, rows.Where(r => r.Kind == WorkspaceRowKind.Group).Select(r => r.IsExpanded));
        Assert.Equal(6, rows.Count(r => r.Kind == WorkspaceRowKind.Device));
        Assert.Equal(3, rows.Count(r => r.Kind == WorkspaceRowKind.Panel));
        Assert.Equal(6, rows.Count(r => r.Kind == WorkspaceRowKind.Area));
        Assert.Equal(8, rows.Count(r => r.Kind == WorkspaceRowKind.Point));
        Assert.Equal("Headquarters · B9512G", rows[0].Name);
        Assert.Equal("6 Areas · 148 Points · 3 Doors · 3 Outputs · 2 Device Troubles", rows[0].Detail);
        Assert.Equal(("Alarm", StatusTone.Alarm, true), (rows[0].StatusText, rows[0].Tone, rows[0].IsExpanded));
        Assert.False(rows.Single(r => r.Name.StartsWith("Annex")).IsExpanded);
    }

    [Fact]
    public void An_area_shows_alarm_before_its_arming_state()
    {
        var rows = WorkspaceTree.Build(Demo, null, WorkspaceStatusFilter.All);

        Assert.Equal(("Alarm", StatusTone.Alarm), Status(rows, "A2 - Warehouse"));
        Assert.Equal(("Disarmed", StatusTone.Quiet), Status(rows, "A1 - Lobby and Reception"));
        Assert.Equal(("All On", StatusTone.Armed), Status(rows, "A3 - Server Room"));
        Assert.Equal(("Part On", StatusTone.Armed), Status(rows, "A5 - Loading Yard"));
    }

    [Fact]
    public void A_status_filter_opens_everything_it_finds_and_hides_the_rest()
    {
        var rows = WorkspaceTree.Build(Demo, null, WorkspaceStatusFilter.Bypassed);

        Assert.Equal(
            new[] { "Headquarters · B9512G", "A2 - Warehouse", "Roll-Up Door 1", "Distribution Center · B8512G", "A1 - Shipping", "Shipping Door 2" },
            rows.Select(r => r.Name).ToArray());
    }

    [Fact]
    public void Needs_attention_lists_the_alarm_and_the_four_other_items()
    {
        var points = WorkspaceTree.Build(Demo, null, WorkspaceStatusFilter.NeedsAttention).Where(r => r.Kind == WorkspaceRowKind.Point).ToList();

        Assert.Equal(new[] { "P6", "P14", "P17", "P15", "P2" }, points.Select(p => p.Number).ToArray());
    }

    [Fact]
    public void Choosing_one_panel_shows_only_that_panel()
    {
        Guid annex = Demo.Panels[1].Id;

        var rows = WorkspaceTree.Build(Demo, annex, WorkspaceStatusFilter.All);

        Assert.Equal("Annex · B6512", Assert.Single(rows, r => r.Kind == WorkspaceRowKind.Panel).Name);
        Assert.Equal("1 of 3 Panels · 2 Areas · 31 Points", WorkspaceTree.Summary(Demo, annex));
        Assert.Equal("All 3 Panels · 11 Areas · 243 Points", WorkspaceTree.Summary(Demo, null));
    }

    [Fact]
    public void A_site_with_one_quiet_panel_opens_it_and_leaves_its_areas_closed()
    {
        var site = OnePanel(ArmState.Disarmed, PointStatus.Normal);

        var rows = WorkspaceTree.Build(site, null, WorkspaceStatusFilter.All);

        Assert.Equal(new[] { WorkspaceRowKind.Panel, WorkspaceRowKind.Area }, rows.Select(r => r.Kind).ToArray());
        Assert.True(rows[0].IsExpanded);
        Assert.False(rows[1].IsExpanded);
        Assert.Equal("1 Panel · 1 Area · 2 Points", WorkspaceTree.Summary(site, null));
    }

    [Fact]
    public void What_the_operator_opened_or_closed_by_hand_wins_over_the_default()
    {
        var site = OnePanel(ArmState.Disarmed, PointStatus.Normal);
        string areaKey = WorkspaceTree.Build(site, null, WorkspaceStatusFilter.All)[1].Key;

        var opened = WorkspaceTree.Build(site, null, WorkspaceStatusFilter.All, new Dictionary<string, bool> { [areaKey] = true });

        Assert.Equal(4, opened.Count);
        Assert.True(opened[1].IsExpanded);
    }

    [Theory]
    [InlineData(ArmState.Disarmed, StatusTone.Quiet)]
    [InlineData(ArmState.AllOn, StatusTone.Faulted)]
    public void An_open_point_is_quiet_when_disarmed_and_stands_out_when_armed(ArmState arm, StatusTone expected)
    {
        var site = OnePanel(arm, PointStatus.Faulted);
        string areaKey = WorkspaceTree.Build(site, null, WorkspaceStatusFilter.All)[1].Key;

        var rows = WorkspaceTree.Build(site, null, WorkspaceStatusFilter.All, new Dictionary<string, bool> { [areaKey] = true });

        var door = rows.Single(r => r.Name == "Front Door");
        Assert.Equal(("Faulted", expected), (door.StatusText, door.Tone));
    }

    private static (string, StatusTone) Status(IReadOnlyList<WorkspaceRow> rows, string name)
    {
        var row = rows.Single(r => r.Name == name);
        return (row.StatusText, row.Tone);
    }
}
