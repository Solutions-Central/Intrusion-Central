using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using XpIntrusion.Drivers.Bosch;

namespace XpIntrusion.Core.Tests;

/// <summary>What a Workspace row offers to do, what the demo does with it, and what is sent to a real panel.</summary>
public class WorkspaceActionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 2, 15, 20, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private static SiteSnapshot Demo() => DemoSiteFeed.Build(Now);

    private static PanelState Headquarters(SiteSnapshot snapshot) => snapshot.Panels.Single(p => p.Name == "Headquarters");

    private static string PanelKey(PanelState panel) => "p:" + panel.Id.ToString("N");

    private static string AreaKey(PanelState panel, int area) => "a:" + panel.Id.ToString("N") + ":" + area;

    [Fact]
    public void Every_row_the_list_shows_can_be_looked_up_for_its_actions()
    {
        var snapshot = Demo();
        var everything = new Dictionary<string, bool>();
        foreach (var panel in snapshot.Panels)
        {
            everything[PanelKey(panel)] = true;
            foreach (var area in panel.Areas) everything[AreaKey(panel, area.Number)] = true;
            everything["dg:" + panel.Id.ToString("N")] = true;
            everything["og:" + panel.Id.ToString("N")] = true;
        }

        var rows = WorkspaceTree.Build(snapshot, null, WorkspaceStatusFilter.All, everything);

        // The demo has every panel online, so no row is left without something to do, doors and outputs
        // included. The two headings they are listed under are only headings.
        Assert.Equal(4, rows.Count(r => r.Kind == WorkspaceRowKind.Door));
        Assert.Equal(4, rows.Count(r => r.Kind == WorkspaceRowKind.Output));
        Assert.All(rows.Where(r => r.Kind != WorkspaceRowKind.Group && r.Kind != WorkspaceRowKind.Device), row => Assert.NotEmpty(WorkspaceActions.For(snapshot, row.Key)));

        // Headings and keypads or modules have nothing to be done from here.
        Assert.All(rows.Where(r => r.Kind == WorkspaceRowKind.Group || r.Kind == WorkspaceRowKind.Device), row => Assert.Empty(WorkspaceActions.For(snapshot, row.Key)));
    }

    [Fact]
    public void A_disarmed_area_offers_the_four_ways_to_arm_and_an_armed_one_only_disarm()
    {
        var snapshot = Demo();
        var hq = Headquarters(snapshot);

        // Two quiet areas: nothing in them is in alarm or in trouble.
        var annex = snapshot.Panels.Single(p => p.Name == "Annex");
        var disarmed = WorkspaceActions.For(snapshot, AreaKey(annex, 1));
        var armed = WorkspaceActions.For(snapshot, AreaKey(hq, 3));

        Assert.Equal(new[] { "All On · Delay", "All On · Instant", "Part On · Delay", "Part On · Instant" }, disarmed.Select(a => a.Label).ToArray());
        Assert.Equal(new[] { PanelAction.AllOnDelay, PanelAction.AllOnInstant, PanelAction.PartOnDelay, PanelAction.PartOnInstant }, disarmed.Select(a => a.Request.Action).ToArray());
        Assert.All(disarmed, a => Assert.Equal(new[] { 1 }, a.Request.Areas));

        var disarm = Assert.Single(armed);
        Assert.Equal("Disarm", disarm.Label);
        Assert.Equal(PanelAction.Disarm, disarm.Request.Action);
        Assert.Equal(new[] { 3 }, disarm.Request.Areas);
    }

    [Fact]
    public void An_area_with_an_alarm_or_a_trouble_also_offers_to_silence_the_bells_and_reset_the_sensors()
    {
        var snapshot = Demo();
        var hq = Headquarters(snapshot);

        // Area 2 is armed and in alarm; area 1 is disarmed with a point in trouble; area 3 is quiet.
        Assert.Equal(new[] { "Disarm", "Silence Bells", "Reset Sensors" }, WorkspaceActions.For(snapshot, AreaKey(hq, 2)).Select(a => a.Label));
        Assert.Equal(new[] { "All On · Delay", "All On · Instant", "Part On · Delay", "Part On · Instant", "Silence Bells", "Reset Sensors" },
            WorkspaceActions.For(snapshot, AreaKey(hq, 1)).Select(a => a.Label));
        Assert.DoesNotContain("Silence Bells", WorkspaceActions.For(snapshot, AreaKey(hq, 3)).Select(a => a.Label));

        RowAction silence = WorkspaceActions.For(snapshot, AreaKey(hq, 2))[1];
        Assert.Equal((PanelAction.SilenceBells, "Silence the Bells in A2 - Warehouse?"), (silence.Request.Action, silence.Question));
        Assert.Equal(new[] { 2 }, silence.Request.Areas);
        Assert.Equal(PanelAction.ResetSensors, WorkspaceActions.For(snapshot, AreaKey(hq, 2))[2].Request.Action);
    }

    [Fact]
    public void A_door_offers_what_fits_how_it_stands_and_an_output_the_other_of_on_and_off()
    {
        var snapshot = Demo();
        var hq = Headquarters(snapshot);
        string id = hq.Id.ToString("N");

        // Door 1 is held unlocked, door 2 is locked.
        Assert.Equal(new[] { "Lock", "Secure" }, WorkspaceActions.For(snapshot, "d:" + id + ":1").Select(a => a.Label));
        var locked = WorkspaceActions.For(snapshot, "d:" + id + ":2");
        Assert.Equal(new[] { "Cycle", "Unlock", "Secure" }, locked.Select(a => a.Label));
        Assert.Equal(new[] { PanelAction.DoorCycle, PanelAction.DoorUnlock, PanelAction.DoorSecure }, locked.Select(a => a.Request.Action));
        Assert.All(locked, a => Assert.Equal(new[] { 2 }, a.Request.DoorNumbers));
        Assert.Equal("Unlock D2 - Server Room?", locked[1].Question);
        Assert.Equal("On Headquarters. The door stays unlocked until it is locked again.", locked[1].Detail);

        // Output 1 is on, output 4 is off.
        RowAction off = Assert.Single(WorkspaceActions.For(snapshot, "o:" + id + ":1"));
        RowAction on = Assert.Single(WorkspaceActions.For(snapshot, "o:" + id + ":4"));
        Assert.Equal(("Turn Off", PanelAction.OutputOff, "Turn Off O1 - Bell?"), (off.Label, off.Request.Action, off.Question));
        Assert.Equal(("Turn On", PanelAction.OutputOn), (on.Label, on.Request.Action));
        Assert.Equal(new[] { 4 }, on.Request.OutputNumbers);

        // Nothing for a door or an output the panel does not have, or a key that is not one.
        Assert.Empty(WorkspaceActions.For(snapshot, "d:" + id + ":9"));
        Assert.Empty(WorkspaceActions.For(snapshot, "o:" + id + ":9"));
        Assert.Empty(WorkspaceActions.For(snapshot, "d:" + id));
    }

    [Fact]
    public async Task The_demo_does_what_is_asked_of_a_door_and_an_output()
    {
        var feed = new DemoSiteFeed(() => Now);
        feed.Start();
        Guid hq = Headquarters(feed.Current).Id;
        var seen = new List<DoorMode>();
        feed.Changed += (_, s) => seen.Add(Headquarters(s).Doors!.Single(d => d.Number == 2).Mode);

        Assert.True((await feed.SendAsync(PanelRequest.ForDoor(hq, 2, PanelAction.DoorUnlock), None)).Succeeded);
        Assert.Equal(DoorMode.Unlocked, Headquarters(feed.Current).Doors!.Single(d => d.Number == 2).Mode);
        Assert.True((await feed.SendAsync(PanelRequest.ForDoor(hq, 2, PanelAction.DoorLock), None)).Succeeded);

        // Cycling shows for a moment and the door locks again by itself.
        Assert.True((await feed.SendAsync(PanelRequest.ForDoor(hq, 2, PanelAction.DoorCycle), None)).Succeeded);
        Assert.Equal(new[] { DoorMode.Unlocked, DoorMode.Locked, DoorMode.Cycling, DoorMode.Locked }, seen);

        Assert.True((await feed.SendAsync(PanelRequest.ForOutput(hq, 4, true), None)).Succeeded);
        Assert.True(Headquarters(feed.Current).Outputs!.Single(o => o.Number == 4).IsOn);

        Assert.False((await feed.SendAsync(PanelRequest.ForDoor(hq, 9, PanelAction.DoorUnlock), None)).Succeeded);
        Assert.False((await feed.SendAsync(PanelRequest.ForOutput(hq, 9, true), None)).Succeeded);
        Assert.True((await feed.SendAsync(new PanelRequest(hq, PanelAction.SilenceBells, new[] { 2 }, Array.Empty<int>()), None)).Succeeded);
    }

    [Fact]
    public void The_question_names_the_area_and_the_panel_and_says_whether_there_is_a_delay()
    {
        var snapshot = Demo();
        var hq = Headquarters(snapshot);

        var actions = WorkspaceActions.For(snapshot, AreaKey(hq, 1));

        Assert.Equal("Turn A1 - Lobby and Reception All On?", actions[0].Question);
        Assert.Equal("On Headquarters. The exit delay runs first.", actions[0].Detail);
        Assert.Equal("Turn All On", actions[0].ConfirmLabel);
        Assert.Equal("On Headquarters. There is no exit delay.", actions[1].Detail);
        Assert.Equal("Turn A1 - Lobby and Reception Part On?", actions[2].Question);
    }

    [Fact]
    public void A_panel_offers_to_arm_what_is_disarmed_and_disarm_what_is_armed()
    {
        var snapshot = Demo();
        var hq = Headquarters(snapshot);

        var actions = WorkspaceActions.For(snapshot, PanelKey(hq));

        Assert.Equal(new[] { "Arm All Areas", "Disarm All Areas" }, actions.Select(a => a.Label).ToArray());
        Assert.Equal(new[] { 1 }, actions[0].Request.Areas);
        Assert.Equal(PanelAction.AllOnDelay, actions[0].Request.Action);
        Assert.Equal("The 1 disarmed area goes All On after the exit delay. Areas that are already armed stay as they are.", actions[0].Detail);
        Assert.Equal(new[] { 2, 3, 4, 5, 6 }, actions[1].Request.Areas);
        Assert.Equal("The 5 armed areas are disarmed.", actions[1].Detail);
    }

    [Fact]
    public void A_panel_with_nothing_armed_does_not_offer_to_disarm()
    {
        var snapshot = Demo();
        var hq = Headquarters(snapshot);
        var allOff = snapshot with
        {
            Panels = new[] { hq with { Areas = hq.Areas.Select(a => a with { ArmState = ArmState.Disarmed }).ToList() } },
        };

        var action = Assert.Single(WorkspaceActions.For(allOff, PanelKey(hq)));

        Assert.Equal("Arm All Areas", action.Label);
        Assert.Equal("All 6 areas go All On after the exit delay.", action.Detail);
    }

    [Fact]
    public void A_point_offers_bypass_unless_it_is_bypassed_and_then_unbypass()
    {
        var snapshot = Demo();
        var hq = Headquarters(snapshot);

        var normal = Assert.Single(WorkspaceActions.For(snapshot, AreaKey(hq, 2) + ":14"));
        var bypassed = Assert.Single(WorkspaceActions.For(snapshot, AreaKey(hq, 2) + ":15"));

        Assert.Equal("Bypass", normal.Label);
        Assert.Equal(PanelAction.Bypass, normal.Request.Action);
        Assert.Equal(new[] { 14 }, normal.Request.Points);
        Assert.Equal("Bypass P14 - Loading Dock Door?", normal.Question);
        Assert.Equal("On Headquarters, in A2 - Warehouse. The panel ignores this point while it is bypassed.", normal.Detail);

        Assert.Equal("Unbypass", bypassed.Label);
        Assert.Equal(PanelAction.Unbypass, bypassed.Request.Action);
        Assert.Equal(new[] { 15 }, bypassed.Request.Points);
    }

    [Theory]
    [InlineData(ConnectionState.Offline)]
    [InlineData(ConnectionState.Connecting)]
    public void Nothing_is_offered_for_a_panel_that_is_not_online(ConnectionState connection)
    {
        var snapshot = Demo();
        var hq = Headquarters(snapshot);
        var away = snapshot with { Panels = new[] { hq with { Connection = connection } } };

        Assert.Empty(WorkspaceActions.For(away, PanelKey(hq)));
        Assert.Empty(WorkspaceActions.For(away, AreaKey(hq, 1)));
        Assert.Empty(WorkspaceActions.For(away, AreaKey(hq, 2) + ":14"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("p:not-a-panel")]
    [InlineData("a:3f1c2a905b7e4d219c3a0a1b2c3d4e01:99")]
    [InlineData("a:3f1c2a905b7e4d219c3a0a1b2c3d4e01:2:999")]
    [InlineData("x:3f1c2a905b7e4d219c3a0a1b2c3d4e01")]
    public void A_key_that_matches_nothing_offers_nothing(string key)
    {
        Assert.Empty(WorkspaceActions.For(Demo(), key));
    }

    // ---- the demo pretends to be a panel ----

    [Fact]
    public async Task The_demo_arms_and_disarms_the_areas_asked_for_and_leaves_the_rest()
    {
        using var feed = new DemoSiteFeed(() => Now);
        feed.Start();
        SiteSnapshot before = feed.Current;
        var hq = Headquarters(before);
        SiteSnapshot? announced = null;
        feed.Changed += (_, snapshot) => announced = snapshot;

        PanelReply reply = await feed.SendAsync(new PanelRequest(hq.Id, PanelAction.PartOnInstant, new[] { 1 }, Array.Empty<int>()), None);

        Assert.True(reply.Succeeded);
        Assert.NotNull(announced);
        var after = Headquarters(feed.Current);
        Assert.Equal(ArmState.PartOn, after.Areas.Single(a => a.Number == 1).ArmState);
        Assert.Equal(Now, after.Areas.Single(a => a.Number == 1).LastChange);
        Assert.Equal(ArmState.AllOn, after.Areas.Single(a => a.Number == 2).ArmState);

        // The other panels are handed on untouched.
        foreach (PanelState other in before.Panels.Where(p => p.Id != hq.Id))
        {
            Assert.Contains(feed.Current.Panels, p => ReferenceEquals(p, other));
        }
    }

    [Fact]
    public async Task The_demo_bypasses_and_unbypasses_a_point()
    {
        using var feed = new DemoSiteFeed(() => Now);
        feed.Start();
        var hq = Headquarters(feed.Current);

        await feed.SendAsync(new PanelRequest(hq.Id, PanelAction.Bypass, Array.Empty<int>(), new[] { 12 }), None);
        Assert.Equal(PointStatus.Bypassed, Headquarters(feed.Current).Areas.Single(a => a.Number == 2).Points.Single(p => p.Number == 12).Status);

        await feed.SendAsync(new PanelRequest(hq.Id, PanelAction.Unbypass, Array.Empty<int>(), new[] { 12 }), None);
        Assert.Equal(PointStatus.Normal, Headquarters(feed.Current).Areas.Single(a => a.Number == 2).Points.Single(p => p.Number == 12).Status);
    }

    [Fact]
    public async Task The_demo_says_so_when_asked_about_a_panel_it_does_not_have()
    {
        using var feed = new DemoSiteFeed(() => Now);
        feed.Start();

        PanelReply reply = await feed.SendAsync(new PanelRequest(Guid.NewGuid(), PanelAction.Disarm, new[] { 1 }, Array.Empty<int>()), None);

        Assert.False(reply.Succeeded);
        Assert.NotEmpty(reply.Message);
    }

    // ---- what a real panel is sent, and how its refusals read ----

    private sealed class FakePanel : IMode2Transport
    {
        private readonly Func<byte, byte[], Mode2Response> _answer;

        public FakePanel(Func<byte, byte[], Mode2Response> answer) => _answer = answer;

        public List<(byte Command, byte[] Data)> Sent { get; } = new();

        public Task<Mode2Response> SendAsync(byte command, byte[] data, CancellationToken cancellationToken)
        {
            Sent.Add((command, (byte[])data.Clone()));
            return Task.FromResult(_answer(command, data));
        }

        public void Dispose()
        {
        }
    }

    private static Mode2Response Ack() => new(Mode2ResponseKind.Ack, Array.Empty<byte>(), 0);

    private static Mode2Response Refused(byte code) => new(Mode2ResponseKind.Nak, Array.Empty<byte>(), code);

    [Theory]
    [InlineData(PanelAction.AllOnDelay, 0x03)]
    [InlineData(PanelAction.AllOnInstant, 0x02)]
    [InlineData(PanelAction.PartOnDelay, 0x05)]
    [InlineData(PanelAction.PartOnInstant, 0x04)]
    [InlineData(PanelAction.Disarm, 0x01)]
    public async Task An_arming_request_becomes_the_matching_panel_command_and_never_forces(PanelAction action, byte armingType)
    {
        var panel = new FakePanel((_, _) => Ack());

        PanelReply reply = await BoschPanelCommands.SendAsync(new Mode2Client(panel), new PanelRequest(Guid.NewGuid(), action, new[] { 1, 3 }, Array.Empty<int>()), None);

        Assert.True(reply.Succeeded);
        var sent = Assert.Single(panel.Sent);
        Assert.Equal(0x27, sent.Command);
        Assert.Equal(new byte[] { armingType, 0xA0 }, sent.Data);
    }

    [Fact]
    public async Task Bypass_requests_become_the_panel_s_bypass_commands()
    {
        var panel = new FakePanel((_, _) => Ack());
        var client = new Mode2Client(panel);

        await BoschPanelCommands.SendAsync(client, new PanelRequest(Guid.NewGuid(), PanelAction.Bypass, Array.Empty<int>(), new[] { 14 }), None);
        await BoschPanelCommands.SendAsync(client, new PanelRequest(Guid.NewGuid(), PanelAction.Unbypass, Array.Empty<int>(), new[] { 14 }), None);

        Assert.Equal(new byte[] { 0x3A, 0x3B }, panel.Sent.Select(s => s.Command).ToArray());
        Assert.All(panel.Sent, s => Assert.Equal(new byte[] { 0x00, 0x0E }, s.Data));
    }

    [Theory]
    [InlineData(PanelAction.AllOnDelay, 0x08, "open or bypassed")]
    [InlineData(PanelAction.Disarm, 0x06, "not allowed")]
    [InlineData(PanelAction.Bypass, 0x05, "cannot be bypassed")]
    public async Task A_refusal_comes_back_as_a_reason_an_operator_can_act_on(PanelAction action, byte code, string expected)
    {
        var panel = new FakePanel((_, _) => Refused(code));
        var request = new PanelRequest(Guid.NewGuid(), action, new[] { 1 }, new[] { 14 });

        PanelReply reply = await BoschPanelCommands.SendAsync(new Mode2Client(panel), request, None);

        Assert.False(reply.Succeeded);
        Assert.Contains(expected, reply.Message);
    }

    [Fact]
    public async Task A_feed_with_no_panel_connected_says_so_instead_of_sending()
    {
        var settings = new BoschPanelSettings { Name = "Test", Host = "192.0.2.1" };
        using var feed = new BoschSiteFeed(settings, () => "123456");

        PanelReply reply = await feed.SendAsync(new PanelRequest(settings.Id, PanelAction.Disarm, new[] { 1 }, Array.Empty<int>()), None);

        Assert.False(reply.Succeeded);
        Assert.Contains("not connected", reply.Message);
    }
}
