using System.Collections.Specialized;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.ViewModels;

namespace XpIntrusion.Core.Tests;

/// <summary>What lets the Workspace keep up with hundreds of panels: one panel laid out at a time, panels compared by value, and the list changed in few steps.</summary>
public class WorkspaceScaleTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 2, 15, 20, TimeSpan.Zero);
    private static readonly SiteSnapshot Demo = DemoSiteFeed.Build(Now);

    /// <summary>The same site made of all-new objects, as reading it again from a message gives.</summary>
    private static PanelState Copy(PanelState p) => p with
    {
        Areas = p.Areas.Select(a => a with { Points = a.Points.Select(x => x with { }).ToList(), AlarmMemory = a.AlarmMemory?.ToList() }).ToList(),
        Doors = p.Doors?.Select(x => x with { }).ToList(),
        Outputs = p.Outputs?.Select(x => x with { }).ToList(),
        Devices = p.Devices?.Select(x => x with { }).ToList(),
        Troubles = p.Troubles?.ToList(),
    };

    [Theory]
    [InlineData(WorkspaceStatusFilter.All)]
    [InlineData(WorkspaceStatusFilter.NeedsAttention)]
    [InlineData(WorkspaceStatusFilter.Alarm)]
    [InlineData(WorkspaceStatusFilter.Faulted)]
    public void Panels_laid_out_one_at_a_time_make_the_same_list(WorkspaceStatusFilter filter)
    {
        // Something opened and something closed by hand, so the choices count.
        var expanded = new Dictionary<string, bool>();
        foreach (PanelState panel in Demo.Panels)
        {
            expanded["p:" + panel.Id.ToString("N")] = true;
            expanded["a:" + panel.Id.ToString("N") + ":1"] = false;
            expanded["dg:" + panel.Id.ToString("N")] = true;
        }

        var whole = WorkspaceTree.Build(Demo, null, filter, expanded);
        var byPanel = Demo.Panels.SelectMany(p => WorkspaceTree.BuildPanel(p, Demo.Panels.Count == 1, filter, expanded)).ToList();

        Assert.Equal(whole, byPanel);
    }

    [Fact]
    public void The_only_panel_shown_starts_open_when_laid_out_alone()
    {
        PanelState quiet = Demo.Panels.First(p => p.WorstStatus != PointStatus.Alarm);

        Assert.Single(WorkspaceTree.BuildPanel(quiet, false, WorkspaceStatusFilter.All));
        Assert.True(WorkspaceTree.BuildPanel(quiet, true, WorkspaceStatusFilter.All).Count > 1);
        Assert.Equal(WorkspaceTree.Build(Demo, quiet.Id, WorkspaceStatusFilter.All), WorkspaceTree.BuildPanel(quiet, true, WorkspaceStatusFilter.All));
    }

    [Fact]
    public void A_panel_read_afresh_with_nothing_changed_has_the_same_values()
    {
        foreach (PanelState panel in Demo.Panels)
        {
            PanelState again = Copy(panel);
            Assert.NotSame(panel, again);
            Assert.True(WorkspaceTree.SameValues(panel, again));
        }
    }

    [Fact]
    public void Any_change_a_row_could_show_makes_the_values_differ()
    {
        PanelState panel = Demo.Panels.First(p => p.Doors is { Count: > 0 } && p.Outputs is { Count: > 0 } && p.Devices is { Count: > 0 });

        PanelState WithPoint(Func<PointState, PointState> change) =>
            Copy(panel) with { Areas = panel.Areas.Select((a, i) => i == 0 ? a with { Points = a.Points.Select((x, j) => j == 0 ? change(x) : x).ToList() } : a).ToList() };
        PanelState WithArea(Func<AreaState, AreaState> change) =>
            Copy(panel) with { Areas = panel.Areas.Select((a, i) => i == 0 ? change(a) : a).ToList() };

        var changed = new[]
        {
            WithPoint(p => p with { Status = p.Status == PointStatus.Alarm ? PointStatus.Normal : PointStatus.Alarm }),
            WithPoint(p => p with { LastChange = Now.AddSeconds(1) }),
            WithPoint(p => p with { Name = p.Name + " 2" }),
            WithArea(a => a with { ArmState = a.ArmState == ArmState.AllOn ? ArmState.Disarmed : ArmState.AllOn }),
            WithArea(a => a with { AlarmMemory = new[] { 1 } }),
            WithArea(a => a with { Points = a.Points.Skip(1).ToList() }),
            Copy(panel) with { Doors = panel.Doors!.Select((d, i) => i == 0 ? d with { Mode = d.Mode == DoorMode.Locked ? DoorMode.Unlocked : DoorMode.Locked } : d).ToList() },
            Copy(panel) with { Outputs = panel.Outputs!.Select((o, i) => i == 0 ? o with { IsOn = !o.IsOn } : o).ToList() },
            Copy(panel) with { Devices = panel.Devices!.Select((d, i) => i == 0 ? d with { Answering = !d.Answering } : d).ToList() },
            Copy(panel) with { Troubles = new[] { "AC Power Fail" } },
            Copy(panel) with { Connection = ConnectionState.Offline },
            Copy(panel) with { Name = panel.Name + " 2" },
            Copy(panel) with { Doors = null },
        };

        foreach (PanelState other in changed) Assert.False(WorkspaceTree.SameValues(panel, other));
    }

    [Fact]
    public void What_is_not_looked_inside_must_be_the_same_object()
    {
        var programming = new PanelProgramming(new List<PanelDevice>(), null, null, null, null);
        PanelState panel = Demo.Panels[0] with { Programming = programming };

        Assert.True(WorkspaceTree.SameValues(panel, Copy(panel)));
        Assert.False(WorkspaceTree.SameValues(panel, Copy(panel) with { Programming = programming with { Devices = new List<PanelDevice>() } }));
    }

    private sealed record Line(string Key, int Version);

    private static (RowCollection<Line> List, List<NotifyCollectionChangedAction> Told) Watched(IEnumerable<Line> lines)
    {
        var list = new RowCollection<Line>();
        list.ReplaceAll(lines);
        var told = new List<NotifyCollectionChangedAction>();
        list.CollectionChanged += (s, e) => told.Add(e.Action);
        return (list, told);
    }

    private static List<Line> Lines(int count, int version = 0) => Enumerable.Range(0, count).Select(i => new Line("k" + i, version)).ToList();

    [Fact]
    public void A_list_already_right_is_not_touched()
    {
        var lines = Lines(1000);
        var (list, told) = Watched(lines);

        Assert.Equal(0, list.Become(lines, l => l.Key));
        Assert.Empty(told);
    }

    [Fact]
    public void A_few_lines_put_in_or_taken_out_are_told_one_by_one_and_the_rest_kept()
    {
        var lines = Lines(1000);
        var (list, told) = Watched(lines);

        // Two changes far apart in one update: three lines appear after line 500 (a panel opens), and
        // a line near the start goes (a point clears under a filter).
        var wanted = lines.Take(501).Where(l => l.Key != "k10").Concat(new[] { new Line("n1", 0), new Line("n2", 0), new Line("n3", 0) }).Concat(lines.Skip(501)).ToList();

        Assert.Equal(4, list.Become(wanted, l => l.Key));
        Assert.Equal(wanted, list);
        Assert.Equal(4, told.Count);
        Assert.All(told, a => Assert.True(a == NotifyCollectionChangedAction.Add || a == NotifyCollectionChangedAction.Remove));
        Assert.Same(lines[0], list[0]);
        Assert.Same(lines[999], list[^1]);
    }

    [Fact]
    public void One_short_change_is_told_one_by_one()
    {
        var lines = Lines(1000);
        var (list, told) = Watched(lines);
        var wanted = lines.Take(300).Concat(lines.Skip(310)).ToList();

        Assert.Equal(10, list.Become(wanted, l => l.Key));
        Assert.Equal(wanted, list);
        Assert.Equal(Enumerable.Repeat(NotifyCollectionChangedAction.Remove, 10), told);
    }

    [Fact]
    public void Lines_that_moved_are_told_as_one_change()
    {
        var lines = Lines(200);
        var (list, told) = Watched(lines);
        var wanted = lines.ToList();
        (wanted[20], wanted[150]) = (wanted[150], wanted[20]);
        wanted.Insert(100, new Line("n", 0));
        wanted.RemoveAt(60);

        Assert.Equal(-1, list.Become(wanted, l => l.Key));
        Assert.Equal(wanted, list);
        Assert.Equal(new[] { NotifyCollectionChangedAction.Reset }, told);
    }

    [Fact]
    public void Many_lines_at_once_are_told_as_one_change()
    {
        var (list, told) = Watched(Lines(10));
        var wanted = Lines(5000);

        Assert.Equal(-1, list.Become(wanted, l => l.Key));
        Assert.Equal(wanted, list);
        Assert.Equal(new[] { NotifyCollectionChangedAction.Reset }, told);
    }

    [Fact]
    public void A_new_object_for_a_line_that_stays_takes_its_place()
    {
        var lines = Lines(20);
        var (list, told) = Watched(lines);
        var wanted = lines.ToList();
        wanted[3] = new Line("k3", 1);

        list.Become(wanted, l => l.Key);

        Assert.Same(wanted[3], list[3]);
        Assert.Equal(new[] { NotifyCollectionChangedAction.Replace }, told);
    }

    [Fact]
    public void Emptying_and_filling_work()
    {
        var (list, _) = Watched(Lines(5));
        list.Become(Array.Empty<Line>(), l => l.Key);
        Assert.Empty(list);

        list.Become(Lines(3), l => l.Key);
        Assert.Equal(Lines(3), list);
    }
}
