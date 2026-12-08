using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Recording;
using Xunit;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// The user's feedback on the first installed build of the Management Client pages and cells: the Applies To picker
/// ticked as a tree, names beside a Point column without their code, motion detectors recognised by name and by
/// the panel's point profile, and a camera to show while a Point Video cell waits.
/// </summary>
public class FeedbackRoundTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 15, 0, 0, TimeSpan.FromHours(-5));
    private static readonly Guid PanelId = new("11111111-2222-3333-4444-555555555555");
    private static string Id => PanelId.ToString("N");

    private static PointState P(int n, string name, int profile = 0, PointStatus status = PointStatus.Normal) => new(n, name, PointKind.Other, status, null, Profile: profile);

    private static PanelState Panel(params AreaState[] areas) =>
        new(PanelId, "Demo Panel", PanelModel.B9512G, ConnectionState.Online, areas, Doors: new[] { new DoorState(1, "Front Door", DoorMode.Locked, null) });

    private static AreaState Area(int n, params PointState[] points) => new(n, "Area " + n, ArmState.Disarmed, points.Length, points, null);

    private static SiteSnapshot Site(PanelState panel) => new(new[] { panel }, T0, false);

    // ---- Applies To, ticked as a tree ----

    private static IReadOnlyList<AppliesToNode> Tree() =>
        AppliesTo.Tree(Site(Panel(Area(1, P(1, "Front"), P(2, "Hall")), Area(2, P(3, "Dock")))), points: true);

    [Fact]
    public void Ticking_a_panel_ticks_everything_under_it_and_is_kept_as_the_panel()
    {
        IReadOnlyList<AppliesToNode> tree = Tree();
        var ticked = new HashSet<string>();
        AppliesTo.Set(tree[0], ticked, true);
        Assert.Equal(new[] { "a:" + Id + ":1:1", "a:" + Id + ":1:2", "a:" + Id + ":2:3", "d:" + Id + ":1" }, ticked.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(TickState.All, AppliesTo.StateOf(tree[0], ticked));
        Assert.Equal(new[] { "p:" + Id }, AppliesTo.Chosen(tree, ticked));
    }

    [Fact]
    public void Unticking_one_point_leaves_the_panel_partly_ticked_and_keeps_the_rest_as_short_as_it_can()
    {
        IReadOnlyList<AppliesToNode> tree = Tree();
        var ticked = new HashSet<string>();
        AppliesTo.Set(tree[0], ticked, true);
        AppliesTo.Set(tree[0].Children[0].Children[1], ticked, false);
        Assert.Equal(TickState.Some, AppliesTo.StateOf(tree[0], ticked));
        Assert.Equal(TickState.Some, AppliesTo.StateOf(tree[0].Children[0], ticked));
        Assert.Equal(new[] { "a:" + Id + ":1:1", "a:" + Id + ":2", "d:" + Id + ":1" }, AppliesTo.Chosen(tree, ticked));
    }

    [Fact]
    public void What_a_rule_keeps_opens_ticked_the_same_way()
    {
        IReadOnlyList<AppliesToNode> tree = Tree();
        HashSet<string> ticked = AppliesTo.Ticked(tree, new[] { "a:" + Id + ":2", "a:" + Id + ":1:1" });
        Assert.Equal(TickState.All, AppliesTo.StateOf(tree[0].Children[1], ticked));
        Assert.Equal(TickState.Some, AppliesTo.StateOf(tree[0], ticked));
        Assert.Equal(new[] { "a:" + Id + ":1:1", "a:" + Id + ":2" }, AppliesTo.Chosen(tree, ticked));

        HashSet<string> all = AppliesTo.Ticked(tree, new[] { "p:" + Id });
        Assert.Equal(4, all.Count);
    }

    [Fact]
    public void For_an_area_or_door_event_the_areas_are_the_parts_ticked()
    {
        IReadOnlyList<AppliesToNode> tree = AppliesTo.Tree(Site(Panel(Area(1, P(1, "Front")), Area(2, P(3, "Dock")))), points: false);
        Assert.True(tree[0].Children[0].IsLeaf);
        var ticked = new HashSet<string>();
        AppliesTo.Set(tree[0].Children[0], ticked, true);
        Assert.Equal(new[] { "a:" + Id + ":1" }, AppliesTo.Chosen(tree, ticked));
    }

    // ---- Names beside a Point column ----

    [Theory]
    [InlineData("P11 - Garage Door", "Garage Door")]
    [InlineData("P11 – Garage Door", "Garage Door")]
    [InlineData("A1 - House", "House")]
    [InlineData("Garage Door", "Garage Door")]
    [InlineData("P11", "P11")]
    [InlineData("Point 11", "Point 11")]
    [InlineData("PIR Hall", "PIR Hall")]
    [InlineData("B2B Lobby", "B2B Lobby")]
    [InlineData("", "")]
    public void A_name_beside_a_point_column_goes_without_its_code(string name, string shown)
    {
        Assert.Equal(shown, UnitNames.WithoutCode(name));
    }

    [Fact]
    public void Activity_Workspace_and_Point_Events_show_the_name_without_the_code_their_Point_column_already_gives()
    {
        PointState point = P(11, "P11 - Garage Door");
        var e = new PanelEvent(5, T0, PanelEventKind.PointFaulted, PanelId, "Demo Panel", 1, "Area 1", 11, "P11 - Garage Door");
        EventRow row = EventList.Build(new[] { e }, EventTypeFilter.All, null, EventRange.Last24Hours, T0).Rows.Single(r => !r.IsDay);
        Assert.Equal("P11", row.PointText);
        Assert.Equal("Garage Door", row.Name);

        PanelState panel = Panel(Area(1, point));
        Assert.Equal("Garage Door", PointEventRows.For(panel, ThingSettings.Empty).Single().Name);
        WorkspaceRow line = WorkspaceTree.Build(Site(panel), null, WorkspaceStatusFilter.All, new Dictionary<string, bool> { ["p:" + Id] = true, ["a:" + Id + ":1"] = true })
            .First(r => r.Kind == WorkspaceRowKind.Point);
        Assert.Equal("Garage Door", line.Name);
    }

    [Fact]
    public void A_name_that_already_carries_its_code_is_not_given_it_twice()
    {
        Assert.Equal("P11 - Garage Door", UnitNames.Point(11, "P11 - Garage Door"));
        Assert.Equal("A1 - House", UnitNames.Area(1, "A1 - House"));
        Assert.Equal("P11 - P12 - Odd", UnitNames.Point(11, "P12 - Odd"));
        Assert.Equal("P1 - P11 Hall", UnitNames.Point(1, "P11 Hall"));
    }

    // ---- Motion detectors ----

    [Theory]
    [InlineData("Hall PIR2", PointKind.Motion)]
    [InlineData("Kitchen MD", PointKind.Motion)]
    [InlineData("Basement Dual Tech", PointKind.Motion)]
    [InlineData("Hallway Detector", PointKind.Motion)]
    [InlineData("Office Occupancy", PointKind.Motion)]
    [InlineData("Smoke Detector", PointKind.Smoke)]
    [InlineData("Person Driveway (IP Camera)", PointKind.Other)]
    [InlineData("Front Door", PointKind.DoorContact)]
    [InlineData("Front Door Motion", PointKind.Motion)]
    public void Names_that_say_motion_detector_are_recognised(string name, PointKind kind)
    {
        Assert.Equal(kind, PointKinds.Guess(name));
    }

    [Fact]
    public void A_point_whose_name_says_nothing_is_a_motion_detector_when_its_profile_is_the_motion_detectors()
    {
        PanelState panel = Panel(Area(1, P(1, "Hall Motion", 4), P(2, "Den", 4), P(3, "Front Door", 2), P(4, "Office", 2), P(5, "Person Yard (IP Camera)", 4)));
        IReadOnlyCollection<int> profiles = PointRecognition.MotionProfiles(panel, null);
        Assert.Equal(new[] { 4 }, profiles);

        Assert.Equal(PointKind.Motion, PointRecognition.KindOf(panel.Areas[0].Points[1], null, profiles, out KindSource den));
        Assert.Equal(KindSource.Profile, den);
        Assert.Equal(PointKind.Other, PointRecognition.KindOf(panel.Areas[0].Points[3], null, profiles, out _));
        Assert.Equal(PointKind.Other, PointRecognition.KindOf(panel.Areas[0].Points[4], null, profiles, out _));

        // A kind chosen wins over the profile.
        var chosen = new Dictionary<int, PointKind> { [2] = PointKind.Window };
        Assert.Equal(PointKind.Window, PointRecognition.KindOf(panel.Areas[0].Points[1], chosen, PointRecognition.MotionProfiles(panel, chosen), out KindSource picked));
        Assert.Equal(KindSource.Chosen, picked);
    }

    [Fact]
    public void A_profile_shared_with_more_named_doors_than_motion_detectors_is_not_taken_for_one()
    {
        PanelState panel = Panel(Area(1, P(1, "Hall Motion", 6), P(2, "Back Door", 6), P(3, "Side Door", 6), P(4, "Den", 6)));
        Assert.Empty(PointRecognition.MotionProfiles(panel, null));
    }

    [Fact]
    public void Events_are_left_out_for_a_motion_detector_known_by_its_profile_and_the_feed_says_what_it_is()
    {
        PanelState Reading(PointStatus den) => Panel(Area(1, P(1, "Hall Motion", 4), P(2, "Den", 4, den)));
        SiteSnapshot before = Site(Reading(PointStatus.Normal)), after = Site(Reading(PointStatus.Faulted));
        Assert.Empty(FaultedEvents.Filter(EventDeriver.Between(before, after, T0), before, after, ThingSettings.Empty));

        SiteSnapshot shown = PointKindFeed.Apply(after, _ => null);
        Assert.Equal(PointKind.Motion, shown.Panels[0].Areas[0].Points[1].Kind);

        Assert.Equal("Point events: 2 motion detectors (0 chosen, 1 by name, 1 by panel profile), 0 with Faulted events on",
            PointRecognition.Summary(after, ThingSettings.Empty));
    }

    [Fact]
    public void A_point_profile_travels_to_the_clients()
    {
        SiteSnapshot site = Site(Panel(Area(1, P(1, "Den", 4))));
        SiteSnapshot back = Link.LinkJson.ReadSnapshot(Link.LinkJson.Write(new Link.SnapshotMessage(3, site))).Snapshot!;
        Assert.Equal(4, back.Panels[0].Areas[0].Points[0].Profile);
    }

    // ---- Point Video: a camera while waiting ----

    [Fact]
    public void A_camera_to_show_while_waiting_is_kept_with_the_view_and_old_settings_still_read()
    {
        var camera = Guid.NewGuid();
        PointVideoSettings settings = PointVideoSettings.Default.With(waitingCamera: camera);
        Assert.Equal(camera, PointVideoSettings.Parse(settings.ToText()).WaitingCamera);
        Assert.Equal(Guid.Empty, PointVideoSettings.Parse(settings.With(waitingCamera: Guid.Empty).ToText()).WaitingCamera);
        Assert.Equal(Guid.Empty, PointVideoSettings.Parse("kinds=Alarm; every=1; after=60; points=").WaitingCamera);
        Assert.Equal(camera, settings.With(showFor: TimeSpan.FromMinutes(5)).WaitingCamera);
    }
}
