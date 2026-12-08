using XpIntrusion.Core.Config;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Tests;

/// <summary>The Workspace's detail card, its columns that can be put away, and the kind of device a point is.</summary>
public class WorkspaceDetailTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);

    private static SiteSnapshot Demo() => DemoSiteFeed.Build(Now);

    private static string Id(PanelState panel) => panel.Id.ToString("N");

    private static string Text(DetailCard? card) => card == null ? "(none)" : card.Title + "\n" + string.Join("\n", card.Lines.Select(l => l.Label + ": " + l.Value));

    [Fact]
    public void A_points_card_says_how_it_stands_where_it_is_what_it_is_and_whether_it_can_be_seen()
    {
        SiteSnapshot site = Demo();
        string key = "a:" + Id(site.Panels[0]) + ":2:14";

        Assert.Equal(
            "P14 - Loading Dock Door\nStatus: Alarm Since 08:58:47\nArea: A2 - Warehouse · All On\nPanel: Headquarters\nDevice Type: Door Contact\nCameras: 2 Linked",
            Text(WorkspaceDetail.For(site, key, Now, 2)));

        // Without knowing about cameras the card says nothing about them, and with none it says so.
        Assert.DoesNotContain("Cameras", Text(WorkspaceDetail.For(site, key, Now)));
        Assert.EndsWith("Cameras: None Linked", Text(WorkspaceDetail.For(site, key, Now, 0)));
        Assert.EndsWith("Cameras: 1 Linked", Text(WorkspaceDetail.For(site, key, Now, 1)));
    }

    [Fact]
    public void An_areas_card_says_how_it_is_armed_whether_it_is_ready_and_which_points_are_not_at_rest()
    {
        SiteSnapshot site = Demo();
        string hq = Id(site.Panels[0]);

        Assert.Equal(
            "A2 - Warehouse\nArming: All On Since 08:58:47\nPoints: 41\nNot at Rest: 1 Alarm · 1 Faulted · 1 Bypassed\n"
            + "P14: Loading Dock Door · Alarm\nP17: Dock Office Window · Faulted\nP15: Roll-Up Door 1 · Bypassed\nPanel: Headquarters",
            Text(WorkspaceDetail.For(site, "a:" + hq + ":2", Now)));

        // A disarmed area also says whether the panel calls it ready to arm. Its last change was yesterday, so the day is said.
        Assert.Equal(
            "A1 - Lobby and Reception\nArming: Disarmed Since Nov 17 · 12:46\nReady to Arm: Yes\nPoints: 24\nNot at Rest: 1 Trouble\nP6: Reception Motion · Trouble\nPanel: Headquarters",
            Text(WorkspaceDetail.For(site, "a:" + hq + ":1", Now)));

        // A quiet area has nothing to list.
        string quiet = Text(WorkspaceDetail.For(site, "a:" + hq + ":3", Now));
        Assert.Contains("Not at Rest: None", quiet);
        Assert.DoesNotContain("Point ", quiet);
    }

    [Fact]
    public void More_points_than_a_card_can_name_are_counted_instead()
    {
        SiteSnapshot site = Demo();
        PanelState hq = site.Panels[0];
        var many = Enumerable.Range(1, 9).Select(n => new PointState(n, "Sensor " + n, PointKind.Other, n == 9 ? PointStatus.Alarm : PointStatus.Faulted, null)).ToList();
        SiteSnapshot crowded = site with
        {
            Panels = site.Panels.Select(p => p.Id != hq.Id ? p : p with { Areas = p.Areas.Select(a => a.Number == 2 ? a with { Points = many } : a).ToList() }).ToList(),
        };

        DetailCard card = WorkspaceDetail.For(crowded, "a:" + Id(hq) + ":2", Now)!;

        // The most pressing first, six by name, and the rest as a number.
        static bool IsPoint(DetailLine l) => System.Text.RegularExpressions.Regex.IsMatch(l.Label, "^P[0-9]+$");
        Assert.Equal("P9", card.Lines.First(IsPoint).Label);
        Assert.Equal(WorkspaceDetail.MostNamed, card.Lines.Count(IsPoint));
        Assert.Contains(card.Lines, l => l.Label.Length == 0 && l.Value == "And 3 More");
        Assert.Contains(card.Lines, l => l.Label == "Not at Rest" && l.Value == "1 Alarm · 8 Faulted");
    }

    [Fact]
    public void A_panel_a_door_an_output_and_their_headings_each_have_a_card()
    {
        SiteSnapshot site = Demo();
        string hq = Id(site.Panels[0]);

        Assert.Equal(
            "Headquarters · B9512G\nConnection: Online\nAreas: 6 · 5 Armed\nPoints: 148\nNot at Rest: 1 Alarm · 1 Faulted · 1 Trouble · 1 Bypassed\n"
            + "Doors: 3 · 1 Unlocked\nOutputs: 3 · 1 On\nDevices: 6 · 2 With a Problem\nCameras: None Linked",
            Text(WorkspaceDetail.For(site, "p:" + hq, Now, 0)));

        Assert.Equal("D1 - Front Entrance\nStatus: Unlocked Since 00:50:00\nPanel: Headquarters", Text(WorkspaceDetail.For(site, "d:" + hq + ":1", Now)));
        Assert.Equal("O1 - Bell\nStatus: On Since 08:58:47\nPanel: Headquarters\nCameras: 1 Linked", Text(WorkspaceDetail.For(site, "o:" + hq + ":1", Now, 1)));

        Assert.Equal("Doors\nD1: Front Entrance · Unlocked\nD2: Server Room · Locked\nD3: Loading Dock Office · Locked\nPanel: Headquarters",
            Text(WorkspaceDetail.For(site, "dg:" + hq, Now)));
        Assert.Equal("Outputs\nO1: Bell · On\nO4: Yard Lights · Off\nO5: Yard Gate Motor · Off\nPanel: Headquarters",
            Text(WorkspaceDetail.For(site, "og:" + hq, Now)));

        // A panel that cannot be reached says why, and one without doors or outputs says nothing of them.
        SiteSnapshot down = site with { Panels = site.Panels.Select((p, i) => i == 1 ? p with { Connection = ConnectionState.Offline, Problem = "The panel did not answer." } : p).ToList() };
        string annex = Text(WorkspaceDetail.For(down, "p:" + Id(site.Panels[1]), Now));
        Assert.Contains("Connection: Offline\nReason: The panel did not answer.", annex);
        Assert.DoesNotContain("Doors", annex);
        Assert.DoesNotContain("Outputs", annex);
    }

    [Fact]
    public void Something_whose_time_of_change_is_not_known_just_says_how_it_stands()
    {
        SiteSnapshot site = Demo();
        PanelState hq = site.Panels[0];
        SiteSnapshot unknown = site with
        {
            Panels = site.Panels.Select(p => p.Id != hq.Id ? p : p with
            {
                Areas = p.Areas.Select(a => a with { LastChange = null, Points = a.Points.Select(pt => pt with { LastChange = null }).ToList() }).ToList(),
            }).ToList(),
        };

        Assert.Contains("Arming: All On\n", Text(WorkspaceDetail.For(unknown, "a:" + Id(hq) + ":2", Now)));
        Assert.Contains("Status: Alarm\n", Text(WorkspaceDetail.For(unknown, "a:" + Id(hq) + ":2:14", Now)));
    }

    [Fact]
    public void There_is_no_card_for_a_row_that_has_gone_or_a_key_that_is_not_a_row()
    {
        SiteSnapshot site = Demo();
        string hq = Id(site.Panels[0]), annex = Id(site.Panels[1]);

        Assert.Null(WorkspaceDetail.For(site, "a:" + hq + ":9", Now));
        Assert.Null(WorkspaceDetail.For(site, "a:" + hq + ":2:99", Now));
        Assert.Null(WorkspaceDetail.For(site, "d:" + hq + ":9", Now));
        Assert.Null(WorkspaceDetail.For(site, "o:" + hq + ":9", Now));
        Assert.Null(WorkspaceDetail.For(site, "dg:" + annex, Now));
        Assert.Null(WorkspaceDetail.For(site, "og:" + annex, Now));
        Assert.Null(WorkspaceDetail.For(site, "p:" + Guid.NewGuid().ToString("N"), Now));
        Assert.Null(WorkspaceDetail.For(site, "x:" + hq, Now));
        Assert.Null(WorkspaceDetail.For(site, "nonsense", Now));
        Assert.Null(WorkspaceDetail.For(site, null, Now));
    }

    [Fact]
    public void Every_row_the_list_shows_has_a_key_the_card_can_read()
    {
        SiteSnapshot site = Demo();
        var open = new Dictionary<string, bool>();
        foreach (PanelState panel in site.Panels)
        {
            open["p:" + Id(panel)] = true;
            open["dg:" + Id(panel)] = true;
            open["og:" + Id(panel)] = true;
            foreach (AreaState area in panel.Areas) open["a:" + Id(panel) + ":" + area.Number] = true;
        }

        IReadOnlyList<WorkspaceRow> rows = WorkspaceTree.Build(site, null, WorkspaceStatusFilter.All, open);

        Assert.All(rows, row =>
        {
            RowSubject? subject = WorkspaceDetail.Subject(row.Key);
            Assert.NotNull(subject);
            Assert.Equal(row.Kind, subject!.Kind);
            DetailCard? card = WorkspaceDetail.For(site, row.Key, Now);
            Assert.NotNull(card);
            Assert.NotEmpty(card!.Lines);
        });

        RowSubject point = WorkspaceDetail.Subject("a:" + Id(site.Panels[0]) + ":2:14")!;
        Assert.Equal((WorkspaceRowKind.Point, site.Panels[0].Id, 2, 14), (point.Kind, point.PanelId, point.AreaNumber, point.Number));
        Assert.True(WorkspaceDetail.Subject("dg:" + Id(site.Panels[0]))!.IsDoors);
        Assert.False(WorkspaceDetail.Subject("og:" + Id(site.Panels[0]))!.IsDoors);
    }

    [Fact]
    public void A_row_carries_the_picture_for_what_it_is()
    {
        SiteSnapshot site = Demo();
        string hq = Id(site.Panels[0]);
        var open = new Dictionary<string, bool> { ["dg:" + hq] = true, ["og:" + hq] = true };

        IReadOnlyList<WorkspaceRow> rows = WorkspaceTree.Build(site, site.Panels[0].Id, WorkspaceStatusFilter.All, open);

        // A point shows its kind of device; a door and an output show that they are one; panels, areas and headings show nothing.
        Assert.Equal(ItemIcon.DoorContact, rows.Single(r => r.Name == "Loading Dock Door").Icon);
        Assert.Equal(ItemIcon.OverheadDoor, rows.Single(r => r.Name == "Roll-Up Door 1").Icon);
        Assert.Equal(ItemIcon.Motion, rows.Single(r => r.Name == "Dock Motion East").Icon);
        Assert.All(rows.Where(r => r.Kind == WorkspaceRowKind.Door), r => Assert.Equal(ItemIcon.Door, r.Icon));
        Assert.All(rows.Where(r => r.Kind == WorkspaceRowKind.Output), r => Assert.Equal(ItemIcon.Output, r.Icon));
        Assert.All(rows.Where(r => r.Kind == WorkspaceRowKind.Panel || r.Kind == WorkspaceRowKind.Area || r.Kind == WorkspaceRowKind.Group), r => Assert.Equal(ItemIcon.None, r.Icon));

        // The same kind goes with the point onto Live Response and the Home page.
        Assert.Equal(PointKind.DoorContact, SiteSummary.From(site).Alarms[0].Kind);
        Assert.Equal(PointKind.Motion, SiteSummary.From(site).OtherAttention.Single(a => a.PointName == "Reception Motion").Kind);
    }

    [Fact]
    public void Every_kind_of_device_has_a_name_and_a_picture_of_its_own()
    {
        PointKind[] kinds = Enum.GetValues<PointKind>();

        Assert.Equal(kinds.OrderBy(k => k), PointKinds.All.OrderBy(k => k));
        Assert.Equal(PointKind.Other, PointKinds.All[0]);
        Assert.Equal(new[] { "Other", "Door Contact", "Window", "Overhead Door", "Motion", "Glass Break", "Panic", "Smoke", "Water", "Temperature" }, PointKinds.All.Select(PointKinds.Name));
        Assert.Equal(kinds.Length, kinds.Select(PointKinds.Icon).Distinct().Count());
        Assert.DoesNotContain(ItemIcon.None, kinds.Select(PointKinds.Icon));
        Assert.DoesNotContain(ItemIcon.Door, kinds.Select(PointKinds.Icon));
        Assert.Equal(ItemIcon.Sensor, PointKinds.Icon(PointKind.Other));

        // A kind is kept by its name in the code, spelled exactly.
        Assert.All(kinds, k => Assert.True(PointKinds.TryParse(k.ToString(), out PointKind read) && read == k));
        Assert.False(PointKinds.TryParse("Door Contact", out _));
        Assert.False(PointKinds.TryParse("doorcontact", out _));
        Assert.False(PointKinds.TryParse("3", out _));
        Assert.False(PointKinds.TryParse(string.Empty, out _));
        Assert.False(PointKinds.TryParse(null, out _));
    }

    [Theory]
    [InlineData("Front Door", PointKind.DoorContact)]
    [InlineData("SERVER ROOM DOOR", PointKind.DoorContact)]
    [InlineData("Front Door Motion", PointKind.Motion)]
    [InlineData("Lobby Motion", PointKind.Motion)]
    [InlineData("Hall PIR", PointKind.Motion)]
    [InlineData("Glass Door", PointKind.DoorContact)]
    [InlineData("Office Glass Break", PointKind.GlassBreak)]
    [InlineData("Glassbreak West", PointKind.GlassBreak)]
    [InlineData("Roll-Up Door 1", PointKind.OverheadDoor)]
    [InlineData("Overhead Door North", PointKind.OverheadDoor)]
    [InlineData("Garage Door", PointKind.OverheadDoor)]
    [InlineData("Reception Panic Button", PointKind.Panic)]
    [InlineData("Hallway Smoke Detector", PointKind.Smoke)]
    [InlineData("Under-Floor Water", PointKind.Water)]
    [InlineData("Water Heater Closet Door", PointKind.DoorContact)]
    [InlineData("Rack Temperature", PointKind.Temperature)]
    [InlineData("Freezer Temp", PointKind.Temperature)]
    public void A_points_name_that_plainly_says_what_it_is_is_taken_at_its_word(string name, PointKind expected)
    {
        Assert.Equal(expected, PointKinds.Guess(name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("Point 7")]
    [InlineData("Yard Gate")]
    [InlineData("Person Detected (IP Camera)")]
    [InlineData("Doorbell")]
    [InlineData("Emotional Support Zone")]
    [InlineData("Glass Case")]
    [InlineData("Watering Can Shed")]
    public void A_name_that_does_not_plainly_say_is_not_guessed_at(string? name)
    {
        Assert.Equal(PointKind.Other, PointKinds.Guess(name));
    }

    /// <summary>A feed the test moves by hand.</summary>
    private sealed class HandFeed : ISiteFeed
    {
        public SiteSnapshot Current { get; private set; } = SiteSnapshot.Empty;

        public event EventHandler<SiteSnapshot>? Changed;

        public int Listeners => Changed?.GetInvocationList().Length ?? 0;

        public void Start()
        {
        }

        public void Set(SiteSnapshot snapshot)
        {
            Current = snapshot;
            Changed?.Invoke(this, snapshot);
        }

        public void Dispose()
        {
        }
    }

    /// <summary>A panel as a real one is read: every point of kind Other, because a panel does not say what is wired to it.</summary>
    private static SiteSnapshot AsRead()
    {
        var id = new Guid("11111111-2222-3333-4444-555555555555");
        PointState P(int number, string name) => new(number, name, PointKind.Other, PointStatus.Normal, null);
        var panel = new PanelState(id, "Head Office", PanelModel.B9512G, ConnectionState.Online, new[]
        {
            new AreaState(1, "Lobby", ArmState.Disarmed, 3, new[] { P(1, "Front Door"), P(2, "Lobby Motion"), P(3, "Zone 3") }, null),
            new AreaState(2, "Stores", ArmState.AllOn, 1, new[] { P(9, "Zone 9") }, null),
        });
        return new SiteSnapshot(new[] { panel }, Now, false);
    }

    [Fact]
    public void A_points_kind_is_the_one_chosen_for_it_and_failing_that_a_guess_from_its_name()
    {
        SiteSnapshot read = AsRead();
        Guid id = read.Panels[0].Id;
        var chosen = new Dictionary<int, PointKind> { [2] = PointKind.GlassBreak, [3] = PointKind.Smoke };

        SiteSnapshot made = PointKindFeed.Apply(read, panel => panel == id ? chosen : null);

        // Point 1 is guessed from its name; 2 was chosen against what its name suggests; 3 was chosen; 9 says nothing and nothing was chosen.
        Assert.Equal(new[] { PointKind.DoorContact, PointKind.GlassBreak, PointKind.Smoke, PointKind.Other },
            made.Panels[0].Areas.SelectMany(a => a.Points).Select(p => p.Kind));

        // Nothing else about anything changes, and what was not touched is the very same object.
        Assert.Same(read.Panels[0].Areas[1], made.Panels[0].Areas[1]);
        Assert.Equal(read.Panels[0].Areas[0].Points[0] with { Kind = PointKind.DoorContact }, made.Panels[0].Areas[0].Points[0]);
        Assert.Equal(read.TakenAt, made.TakenAt);

        // Other can be chosen too, against a name that would be guessed.
        SiteSnapshot other = PointKindFeed.Apply(read, _ => new Dictionary<int, PointKind> { [1] = PointKind.Other });
        Assert.Equal(PointKind.Other, other.Panels[0].Areas[0].Points[0].Kind);

        // A site where there is nothing to work in is handed on as it is.
        SiteSnapshot plain = read with { Panels = read.Panels.Select(p => p with { Areas = p.Areas.Where(a => a.Number == 2).ToList() }).ToList() };
        Assert.Same(plain, PointKindFeed.Apply(plain, _ => null));

        // A kind a feed already reports is kept, unless one was chosen.
        SiteSnapshot demo = Demo();
        Assert.Same(demo.Panels[2], PointKindFeed.Apply(demo, _ => null).Panels[2]);
    }

    [Fact]
    public void The_feed_with_kinds_follows_the_feed_underneath_and_takes_new_choices_when_told()
    {
        var inner = new HandFeed();
        inner.Set(AsRead());
        Guid id = inner.Current.Panels[0].Id;
        Dictionary<int, PointKind>? chosen = null;
        var feed = new PointKindFeed(inner, panel => panel == id ? chosen : null);
        var heard = new List<SiteSnapshot>();
        feed.Changed += (_, s) => heard.Add(s);

        // What was there when it was made is already worked in.
        Assert.Equal(PointKind.DoorContact, feed.Current.Panels[0].Areas[0].Points[0].Kind);
        Assert.Equal(PointKind.Other, feed.Current.Panels[0].Areas[0].Points[2].Kind);

        // Telling it to look again when nothing was chosen changes nothing, and it says nothing.
        feed.Refresh();
        Assert.Empty(heard);

        // A choice is made on the point's page: it is worked in and passed on.
        chosen = new Dictionary<int, PointKind> { [3] = PointKind.Water };
        feed.Refresh();
        Assert.Equal(PointKind.Water, Assert.Single(heard).Panels[0].Areas[0].Points[2].Kind);
        feed.Refresh();
        Assert.Single(heard);

        // Whatever the feed underneath reports is passed on, with the kinds in it.
        inner.Set(AsRead() with { TakenAt = Now.AddSeconds(5) });
        Assert.Equal(2, heard.Count);
        Assert.Equal((Now.AddSeconds(5), PointKind.Water), (heard[1].TakenAt, heard[1].Panels[0].Areas[0].Points[2].Kind));
        Assert.Same(heard[1], feed.Current);

        // Stopped, it lets go of the feed underneath, which is not its to stop.
        feed.Dispose();
        Assert.Equal(0, inner.Listeners);
    }

    [Fact]
    public void Trouble_with_the_choices_never_holds_the_site_back()
    {
        var inner = new HandFeed();
        var feed = new PointKindFeed(inner, _ => throw new InvalidOperationException("The configuration could not be read."));
        SiteSnapshot? heard = null;
        feed.Changed += (_, s) => heard = s;

        SiteSnapshot read = AsRead();
        inner.Set(read);

        Assert.Same(read, heard);
        Assert.Same(read, feed.Current);
    }

    [Fact]
    public void A_column_can_be_put_away_and_brought_back_and_keeps_its_width_meanwhile()
    {
        var layout = new ColumnLayout(new ColumnLayout.Column("Point", 64, 44, 200), new ColumnLayout.Column("Status", 150, 90, 320), new ColumnLayout.Column("LastChange", 130, 80, 320));
        layout.Set("Status", 180);

        Assert.True(layout.IsShown("Status"));
        Assert.True(layout.Show("Status", false));
        Assert.False(layout.Show("Status", false));
        Assert.False(layout.IsShown("status"));
        Assert.Equal(180, layout["Status"]);
        Assert.Equal("Point=64; Status=180 Hidden; LastChange=130", layout.ToText());

        Assert.True(layout.Show("Status", true));
        Assert.Equal("Point=64; Status=180; LastChange=130", layout.ToText());

        // A column the list does not have is neither shown nor hidden.
        Assert.False(layout.Show("Nonsense", false));
        Assert.False(layout.IsShown("Nonsense"));
    }

    [Fact]
    public void What_is_hidden_is_kept_with_the_widths_and_an_older_arrangement_still_reads()
    {
        ColumnLayout Make() => new(new ColumnLayout.Column("Point", 64, 44, 200), new ColumnLayout.Column("Status", 150, 90, 320), new ColumnLayout.Column("LastChange", 130, 80, 320));

        ColumnLayout saved = Make();
        saved.Show("Point", false);
        saved.Set("LastChange", 200);
        ColumnLayout taken = Make();
        taken.Apply(saved.ToText());
        Assert.Equal((false, true, true, 200.0), (taken.IsShown("Point"), taken.IsShown("Status"), taken.IsShown("LastChange"), taken["LastChange"]));

        // An arrangement saved before columns could be hidden hides nothing.
        ColumnLayout older = Make();
        older.Apply("Point=90; Status=150; LastChange=130");
        Assert.Equal((90.0, true), (older["Point"], older.IsShown("Point")));

        // Taking an arrangement that shows a column brings it back; one that does not mention it leaves it as it is.
        taken.Apply("Point=64");
        Assert.True(taken.IsShown("Point"));
        taken.Show("Status", false);
        taken.Apply("Point=64 hidden; LastChange=500 Hidden Twice");
        Assert.Equal((false, false, false, 320.0), (taken.IsShown("Point"), taken.IsShown("Status"), taken.IsShown("LastChange"), taken["LastChange"]));

        // What cannot be read is passed over.
        taken.Apply("Status=Hidden; =12; Point");
        Assert.False(taken.IsShown("Status"));
    }
}
