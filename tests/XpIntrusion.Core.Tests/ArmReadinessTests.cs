using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Tests;

/// <summary>What happens when a panel will not arm: which points are named, and arming over them.</summary>
public class ArmReadinessTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 18, 21, 0, 0, TimeSpan.FromHours(-6));
    private static readonly Guid Hq = new("11111111-2222-3333-4444-555555555555");
    private static readonly int[] None = Array.Empty<int>();

    private static PointState Point(int number, string name, PointStatus status) => new(number, name, PointKind.DoorContact, status, null);

    private static SiteSnapshot Site(ArmState warehouse = ArmState.Disarmed) => new(new[]
    {
        new PanelState(Hq, "Headquarters", PanelModel.B9512G, ConnectionState.Online, new[]
        {
            new AreaState(1, "Lobby", ArmState.Disarmed, 2, new[] { Point(1, "Front Door", PointStatus.Normal), Point(2, "Lobby Motion", PointStatus.Faulted) }, null),
            new AreaState(2, "Warehouse", warehouse, 4, new[]
            {
                Point(15, "Roll-Up Door", PointStatus.Bypassed), Point(14, "Dock Door", PointStatus.Faulted),
                Point(12, "Dock Motion", PointStatus.Normal), Point(17, "Office Window", PointStatus.Trouble),
            }, null),
        }),
    }, T0, false);

    private static PanelRequest Arm(params int[] areas) => new(Hq, PanelAction.AllOnDelay, areas, None);

    [Fact]
    public void The_points_named_are_the_ones_not_at_rest_in_the_areas_that_were_to_arm()
    {
        IReadOnlyList<OpenPoint> points = ArmReadiness.NotAtRest(Site(), Arm(2));

        // Open ones first, then what is already bypassed. The lobby was not asked to arm.
        Assert.Equal(new[] { ("P14 - Dock Door", "Faulted"), ("P17 - Office Window", "Trouble"), ("P15 - Roll-Up Door", "Bypassed") },
            points.Select(p => (p.Label, p.StatusText)));
        Assert.All(points, p => Assert.Equal((2, "Warehouse"), (p.AreaNumber, p.AreaName)));
    }

    [Fact]
    public void Arming_several_areas_names_the_points_of_each_that_has_not_armed()
    {
        Assert.Equal(new[] { 2, 14, 17, 15 }, ArmReadiness.NotAtRest(Site(), Arm(1, 2)).Select(p => p.Number));

        // An area that has armed since is no longer part of the question.
        Assert.Equal(new[] { 2 }, ArmReadiness.NotAtRest(Site(ArmState.AllOn), Arm(1, 2)).Select(p => p.Number));
    }

    [Fact]
    public void Nothing_is_named_for_a_request_that_is_not_about_arming_or_a_panel_that_is_not_there()
    {
        Assert.Empty(ArmReadiness.NotAtRest(Site(), new PanelRequest(Hq, PanelAction.Disarm, new[] { 2 }, None)));
        Assert.Empty(ArmReadiness.NotAtRest(Site(), new PanelRequest(Hq, PanelAction.Bypass, None, new[] { 14 })));
        Assert.Empty(ArmReadiness.NotAtRest(Site(), Arm(2) with { PanelId = Guid.NewGuid() }));
        Assert.Empty(ArmReadiness.NotAtRest(SiteSnapshot.Empty, Arm(2)));
    }

    [Fact]
    public void The_advice_fits_what_is_in_the_way()
    {
        IReadOnlyList<OpenPoint> several = ArmReadiness.NotAtRest(Site(), Arm(2));
        IReadOnlyList<OpenPoint> one = ArmReadiness.NotAtRest(Site(), Arm(1));
        IReadOnlyList<OpenPoint> bypassed = several.Where(p => p.Status == PointStatus.Bypassed).ToList();

        Assert.Equal("The reason is among these points. Close what is open and try again, or have the panel bypass what is in the way and arm.", ArmReadiness.Advice(several, true));
        Assert.Equal("This point is in the way. Close what is open and try again, or have the panel bypass what is in the way and arm.", ArmReadiness.Advice(one, true));
        Assert.Equal("This point is in the way. Close what is open and try again.", ArmReadiness.Advice(one, false));
        Assert.Equal("A panel does not arm the ordinary way while a point is bypassed. It can arm with what is bypassed left out.", ArmReadiness.Advice(bypassed, true));
        Assert.Equal("No point in the area shows as open right now. One may have opened and closed again: try again.", ArmReadiness.Advice(Array.Empty<OpenPoint>(), true));
    }

    // ---- What the panel says before anything is asked ----

    [Fact]
    public void The_operator_is_told_beforehand_only_when_the_panel_itself_has_said_not_ready_for_all_on()
    {
        SiteSnapshot unknown = Site();
        SiteSnapshot said = unknown with
        {
            Panels = new[] { unknown.Panels[0] with { Areas = unknown.Panels[0].Areas.Select(a => a.Number == 2 ? a with { ReadyToArm = false } : a with { ReadyToArm = true }).ToList() } },
        };

        Assert.True(ArmReadiness.SaidNotReady(said, Arm(2)));
        Assert.True(ArmReadiness.SaidNotReady(said, Arm(1, 2)));
        Assert.False(ArmReadiness.SaidNotReady(said, Arm(1)));
        Assert.False(ArmReadiness.SaidNotReady(unknown, Arm(2)));                                                      // the panel has not said
        Assert.False(ArmReadiness.SaidNotReady(said, new PanelRequest(Hq, PanelAction.PartOnDelay, new[] { 2 }, None)));   // Part On leaves interior points out
        Assert.False(ArmReadiness.SaidNotReady(said, new PanelRequest(Hq, PanelAction.Disarm, new[] { 2 }, None)));
    }

    [Fact]
    public void Readiness_travels_to_clients_only_when_the_panel_has_said_and_shows_on_the_areas_row()
    {
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        AreaState lobby = demo.Current.Panels[0].Areas.First(a => !a.IsArmed);
        AreaState armed = demo.Current.Panels[0].Areas.First(a => a.IsArmed);
        Assert.Equal((true, (bool?)null), (lobby.ReadyToArm, armed.ReadyToArm));

        SiteSnapshot back = LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(7, demo.Current))).Snapshot!;
        Assert.Equal(demo.Current.Panels[0].Areas.Select(a => a.ReadyToArm), back.Panels[0].Areas.Select(a => a.ReadyToArm));
        Assert.Null(LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(8, Site()))).Snapshot!.Panels[0].Areas[0].ReadyToArm);

        // The Workspace says it beside the area's point count, and only when the area is not ready.
        SiteSnapshot notReady = Site();
        notReady = notReady with { Panels = new[] { notReady.Panels[0] with { Areas = notReady.Panels[0].Areas.Select(a => a with { ReadyToArm = a.Number == 1 }).ToList() } } };
        var rows = WorkspaceTree.Build(notReady, null, WorkspaceStatusFilter.All);
        Assert.Equal(new[] { "2 Points", "4 Points · Not Ready to Arm" }, rows.Where(r => r.Kind == WorkspaceRowKind.Area).Select(r => r.Detail));
    }

    // ---- To the Event Server and back ----

    [Fact]
    public void Arming_over_open_points_is_only_carried_when_asked_for_and_only_for_arming()
    {
        string plain = LinkJson.Write(new CommandMessage("r1", "LAB\\alex", Arm(2)));
        string over = LinkJson.Write(new CommandMessage("r2", "LAB\\alex", Arm(2) with { BypassOpen = true }));

        Assert.DoesNotContain("bypassOpen", plain);
        Assert.False(LinkJson.ReadCommand(plain).Request.BypassOpen);
        Assert.True(LinkJson.ReadCommand(over).Request.BypassOpen);

        // On a disarm the word means nothing, whoever wrote it there.
        string disarm = LinkJson.Write(new CommandMessage("r3", "LAB\\alex", new PanelRequest(Hq, PanelAction.Disarm, new[] { 2 }, None, BypassOpen: true)));
        Assert.False(LinkJson.ReadCommand(disarm).Request.BypassOpen);
    }

    [Fact]
    public void A_refusal_keeps_whether_it_was_about_the_area_not_being_ready()
    {
        PanelReply notReady = LinkJson.ReadReply(LinkJson.WriteReply("r1", PanelReply.NotReadyToArm("The panel would not arm."))).Value;
        PanelReply other = LinkJson.ReadReply(LinkJson.WriteReply("r2", PanelReply.Failed("No."))).Value;

        Assert.Equal((false, "The panel would not arm.", true), (notReady.Succeeded, notReady.Message, notReady.NotReady));
        Assert.Equal((false, "No.", false), (other.Succeeded, other.Message, other.NotReady));
        Assert.DoesNotContain("notReady", LinkJson.WriteReply("r3", PanelReply.Done));
    }

    // ---- The demo, which behaves as a panel does ----

    [Fact]
    public async Task The_demo_will_not_arm_an_area_with_an_open_point_until_told_to_bypass_it()
    {
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        PanelState panel = demo.Current.Panels[0];
        AreaState warehouse = panel.Areas.Single(a => a.Name == "Warehouse");
        await demo.SendAsync(new PanelRequest(panel.Id, PanelAction.Disarm, new[] { warehouse.Number }, None), CancellationToken.None);
        var arm = new PanelRequest(panel.Id, PanelAction.AllOnDelay, new[] { warehouse.Number }, None);

        PanelReply refused = await demo.SendAsync(arm, CancellationToken.None);

        Assert.Equal((false, true), (refused.Succeeded, refused.NotReady));
        Assert.False(demo.Current.Panels[0].Areas.Single(a => a.Number == warehouse.Number).IsArmed);
        List<int> open = ArmReadiness.NotAtRest(demo.Current, arm).Where(p => p.Status == PointStatus.Faulted).Select(p => p.Number).ToList();
        Assert.NotEmpty(open);

        PanelReply done = await demo.SendAsync(arm with { BypassOpen = true }, CancellationToken.None);

        Assert.True(done.Succeeded, done.Message);
        AreaState after = demo.Current.Panels[0].Areas.Single(a => a.Number == warehouse.Number);
        Assert.Equal(ArmState.AllOn, after.ArmState);
        Assert.All(open, number => Assert.Equal(PointStatus.Bypassed, after.Points.Single(p => p.Number == number).Status));
    }

    // ---- Who did it ----

    [Fact]
    public void Points_the_panel_bypasses_while_arming_over_them_carry_the_operators_name()
    {
        var ledger = new ActionLedger();
        ledger.Asked("r1", Arm(2) with { BypassOpen = true }, "LAB\\alex", T0);
        PanelEvent Bypassed(int point, int area, double seconds) =>
            new(0, T0.AddSeconds(seconds), PanelEventKind.PointBypassed, Hq, "Headquarters", area, "Area " + area, point, "Point " + point);

        Assert.Equal("LAB\\alex", ledger.Name(Bypassed(14, 2, 1)).By);
        Assert.Equal("LAB\\alex", ledger.Name(Bypassed(17, 2, 1)).By);
        Assert.Equal(string.Empty, ledger.Name(Bypassed(2, 1, 1)).By);        // another area
        Assert.Equal("LAB\\alex", ledger.Name(new PanelEvent(0, T0.AddSeconds(2), PanelEventKind.AreaAllOn, Hq, "Headquarters", 2, "Area 2", 0, string.Empty)).By);
        Assert.Equal(string.Empty, ledger.Name(Bypassed(12, 2, 90)).By);      // long after
    }

    [Fact]
    public void Ordinary_arming_does_not_put_a_bypass_down_to_the_operator()
    {
        var ledger = new ActionLedger();
        ledger.Asked("r1", Arm(2), "LAB\\alex", T0);

        var bypassed = new PanelEvent(0, T0.AddSeconds(1), PanelEventKind.PointBypassed, Hq, "Headquarters", 2, "Area 2", 14, "Dock Door");
        Assert.Equal(string.Empty, ledger.Name(bypassed).By);
    }
}
