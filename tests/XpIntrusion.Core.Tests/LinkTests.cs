using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Tests;

/// <summary>The link between the Event Server and its clients, with the message bus replaced by one in memory.</summary>
public class LinkTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 13, 14, 0, 0, TimeSpan.FromHours(-6));

    // ---- Packing ----

    [Fact]
    public void Packed_text_comes_back_the_same_and_is_smaller()
    {
        string text = LinkJson.Write(new SnapshotMessage(7, DemoSiteFeed.Build(T0)));

        string packed = Wire.Pack(text);

        Assert.Equal(text, Wire.Unpack(packed));
        Assert.True(packed.Length < text.Length / 2, "A site snapshot should shrink to less than half.");
    }

    [Fact]
    public void Text_that_was_never_packed_is_passed_through_and_anything_else_is_refused()
    {
        Assert.Equal("{\"have\":0}", Wire.Unpack("{\"have\":0}"));
        Assert.Throws<FormatException>(() => Wire.Unpack(42));
        Assert.Throws<FormatException>(() => Wire.Unpack(null));
    }

    // ---- Message text ----

    [Fact]
    public void A_snapshot_survives_the_trip_with_every_field()
    {
        SiteSnapshot demo = DemoSiteFeed.Build(T0) with { Notice = new SiteNotice("A Title", "A sentence.") };
        demo = demo with { Panels = demo.Panels.Select((p, i) => i == 1 ? p with { Connection = ConnectionState.Offline, Problem = "The panel did not answer." } : p).ToList() };

        SnapshotMessage back = LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(42, demo)));

        Assert.Equal(42, back.Version);
        SiteSnapshot site = Assert.IsType<SiteSnapshot>(back.Snapshot);
        Assert.Equal(LinkJson.Content(demo), LinkJson.Content(site));
        Assert.Equal(demo.TakenAt, site.TakenAt);
        Assert.Equal(demo.TakenAt.Offset, site.TakenAt.Offset);
        Assert.True(site.IsDemo);
        Assert.Equal(new SiteNotice("A Title", "A sentence."), site.Notice);
        Assert.Equal(demo.Panels.Select(p => p.Id), site.Panels.Select(p => p.Id));
        Assert.Equal("The panel did not answer.", site.Panels[1].Problem);
        Assert.Equal(ConnectionState.Offline, site.Panels[1].Connection);

        PointState before = demo.Panels[0].Areas.SelectMany(a => a.Points).First(p => p.Status == PointStatus.Alarm);
        PointState after = site.Panels[0].Areas.SelectMany(a => a.Points).First(p => p.Status == PointStatus.Alarm);
        Assert.Equal(before, after);
        Assert.Equal(demo.Panels[0].Areas[0].PointCount, site.Panels[0].Areas[0].PointCount);
    }

    [Fact]
    public void Content_ignores_when_the_site_was_read_and_notices_everything_else()
    {
        SiteSnapshot a = DemoSiteFeed.Build(T0);
        SiteSnapshot later = a with { TakenAt = T0.AddSeconds(30) };
        SiteSnapshot renamed = a with { Panels = a.Panels.Select((p, i) => i == 0 ? p with { Name = "Head Office" } : p).ToList() };

        Assert.Equal(LinkJson.Content(a), LinkJson.Content(later));
        Assert.NotEqual(LinkJson.Content(a), LinkJson.Content(renamed));
    }

    [Fact]
    public void An_answer_without_a_site_means_nothing_changed()
    {
        SnapshotMessage back = LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(9, null)));

        Assert.Equal(9, back.Version);
        Assert.Null(back.Snapshot);
        Assert.Throws<FormatException>(() => LinkJson.ReadSnapshot("{}"));
    }

    [Fact]
    public void Version_numbers_as_large_as_the_clock_arrive_exact_to_the_last_digit()
    {
        // The server counts up from the clock. Read carelessly, neighbours this large come out equal.
        long version = new DateTime(2026, 11, 13, 20, 0, 0, DateTimeKind.Utc).Ticks + 1;

        Assert.Equal(version, LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(version, null))).Version);
        Assert.Equal(version + 1, LinkJson.ReadSnapshot(LinkJson.Write(new SnapshotMessage(version + 1, null))).Version);
        Assert.Equal(version, LinkJson.ReadSnapshotRequest(LinkJson.WriteSnapshotRequest(version)));
    }

    [Fact]
    public void Names_from_a_newer_version_do_not_break_an_older_client()
    {
        Guid id = Guid.NewGuid();
        string text = "{\"version\":3,\"site\":{\"panels\":[" +
            "{\"id\":\"" + id + "\",\"name\":\"P\",\"model\":\"B9999\",\"connection\":\"Dreaming\",\"somethingNew\":1,\"areas\":[" +
            "{\"n\":1,\"name\":\"A\",\"arm\":\"Stay\",\"points\":[{\"n\":4,\"name\":\"Door\",\"kind\":\"Laser\",\"status\":\"Tamper\"}]}]}," +
            "{\"name\":\"No Id\"}]}}";

        SiteSnapshot site = LinkJson.ReadSnapshot(text).Snapshot!;

        PanelState panel = Assert.Single(site.Panels);
        Assert.Equal((PanelModel.Unknown, ConnectionState.Offline), (panel.Model, panel.Connection));
        Assert.Equal(ArmState.Disarmed, panel.Areas[0].ArmState);
        Assert.Equal(1, panel.Areas[0].PointCount);

        // A status this version does not know is shown as a problem, never as Normal.
        Assert.Equal((PointKind.Other, PointStatus.Trouble), (panel.Areas[0].Points[0].Kind, panel.Areas[0].Points[0].Status));
    }

    [Fact]
    public void A_command_survives_the_trip()
    {
        var request = new PanelRequest(Guid.NewGuid(), PanelAction.PartOnInstant, new[] { 2, 5 }, new[] { 17 });

        CommandMessage back = LinkJson.ReadCommand(LinkJson.Write(new CommandMessage("abc", "LAB\\operator", request)));

        Assert.Equal(("abc", "LAB\\operator"), (back.RequestId, back.User));
        Assert.Equal((request.PanelId, request.Action), (back.Request.PanelId, back.Request.Action));
        Assert.Equal(new[] { 2, 5 }, back.Request.Areas);
        Assert.Equal(new[] { 17 }, back.Request.Points);
    }

    [Theory]
    [InlineData("{\"requestId\":\"a\",\"panel\":\"not a guid\",\"action\":\"Disarm\"}")]
    [InlineData("{\"panel\":\"6f2b6c1e-3a7d-4c55-9b0e-2f4d8a1c7e10\",\"action\":\"Disarm\"}")]
    [InlineData("{\"requestId\":\"a\",\"panel\":\"6f2b6c1e-3a7d-4c55-9b0e-2f4d8a1c7e10\",\"action\":\"OpenTheVault\"}")]
    [InlineData("{\"requestId\":\"a\",\"panel\":\"6f2b6c1e-3a7d-4c55-9b0e-2f4d8a1c7e10\",\"action\":\"4\"}")]
    [InlineData("{\"requestId\":\"a\",\"panel\":\"6f2b6c1e-3a7d-4c55-9b0e-2f4d8a1c7e10\",\"action\":\"99\"}")]
    [InlineData("{\"requestId\":\"a\",\"panel\":\"6f2b6c1e-3a7d-4c55-9b0e-2f4d8a1c7e10\"}")]
    public void A_command_that_is_not_fully_understood_is_refused_not_guessed(string text)
    {
        Assert.Throws<FormatException>(() => LinkJson.ReadCommand(text));
    }

    [Fact]
    public void A_reply_survives_the_trip_and_a_failure_always_has_a_reason()
    {
        var done = LinkJson.ReadReply(LinkJson.WriteReply("r1", PanelReply.Done));
        var failed = LinkJson.ReadReply(LinkJson.WriteReply("r2", PanelReply.Failed("The panel would not arm.")));
        var silent = LinkJson.ReadReply("{\"requestId\":\"r3\"}");

        Assert.Equal(("r1", true), (done.Key, done.Value.Succeeded));
        Assert.Equal(("r2", false, "The panel would not arm."), (failed.Key, failed.Value.Succeeded, failed.Value.Message));
        Assert.False(silent.Value.Succeeded);
        Assert.NotEqual(string.Empty, silent.Value.Message);
    }

    // ---- Server and client together ----

    [Fact]
    public void A_client_gets_the_site_when_it_starts()
    {
        var bus = new Bus();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        using var server = new SiteLinkServer(demo, demo, bus.Server);
        server.Start();
        using var client = new RemoteSiteFeed(bus.AddClient(), "operator", clock: () => T0);
        var seen = new List<SiteSnapshot>();
        client.Changed += (s, e) => seen.Add(e);

        client.Start(false);

        Assert.True(client.ServerAnswering);
        Assert.Equal(3, client.Current.Panels.Count);
        Assert.Equal(LinkJson.Content(demo.Current), LinkJson.Content(client.Current));
        Assert.Same(client.Current, seen.Last());
    }

    [Fact]
    public async Task A_confirmed_action_reaches_the_server_and_the_change_comes_back_to_every_client()
    {
        var bus = new Bus();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        var log = new List<string>();
        using var server = new SiteLinkServer(demo, demo, bus.Server, (text, ex) => { lock (log) log.Add(text); });
        server.Start();
        using var first = new RemoteSiteFeed(bus.AddClient(), "LAB\\alex", clock: () => T0);
        using var second = new RemoteSiteFeed(bus.AddClient(), "LAB\\sam", clock: () => T0);
        first.Start(false);
        second.Start(false);
        PanelState headquarters = first.Current.Panels[0];
        AreaState lobby = headquarters.Areas.First(a => a.ArmState == ArmState.Disarmed);
        long before = server.Version;

        PanelReply reply = await first.SendAsync(new PanelRequest(headquarters.Id, PanelAction.AllOnDelay, new[] { lobby.Number }, Array.Empty<int>()), CancellationToken.None);

        Assert.True(reply.Succeeded, reply.Message);
        Assert.Equal(before + 1, server.Version);
        Assert.Equal(ArmState.AllOn, first.Current.Panels[0].Areas.Single(a => a.Number == lobby.Number).ArmState);
        Assert.Equal(ArmState.AllOn, second.Current.Panels[0].Areas.Single(a => a.Number == lobby.Number).ArmState);
        lock (log)
        {
            Assert.Contains(log, l => l.Contains("AllOnDelay") && l.Contains("requested by LAB\\alex"));
            Assert.Contains(log, l => l.EndsWith("was done."));
        }
    }

    [Fact]
    public async Task The_event_for_a_change_an_operator_asked_for_says_who_asked()
    {
        var bus = new Bus();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        var ledger = new XpIntrusion.Core.Events.ActionLedger();
        var history = new XpIntrusion.Core.Events.EventHistory();
        using var server = new SiteLinkServer(demo, demo, bus.Server, ledger: ledger, clock: () => T0);
        server.Start();
        using var events = new EventLinkServer(demo, history, bus.Server, () => T0, ledger: ledger);
        events.Start();
        using var client = new RemoteSiteFeed(bus.AddClient(), "LAB\\alex", clock: () => T0);
        client.Start(false);
        PanelState headquarters = client.Current.Panels[0];
        AreaState lobby = headquarters.Areas.First(a => a.ArmState == ArmState.Disarmed);

        PanelReply reply = await client.SendAsync(new PanelRequest(headquarters.Id, PanelAction.AllOnDelay, new[] { lobby.Number }, Array.Empty<int>()), CancellationToken.None);

        Assert.True(reply.Succeeded, reply.Message);
        XpIntrusion.Core.Events.PanelEvent armed = history.After(0, 100).Single(e => e.Kind == XpIntrusion.Core.Events.PanelEventKind.AreaAllOn);
        Assert.Equal((lobby.Number, "LAB\\alex"), (armed.AreaNumber, armed.By));
    }

    [Fact]
    public async Task What_a_panel_refuses_is_told_with_who_asked_and_why()
    {
        var bus = new Bus();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        var ledger = new XpIntrusion.Core.Events.ActionLedger();
        using var server = new SiteLinkServer(demo, new Refusing("A point in the area is open."), bus.Server, ledger: ledger, clock: () => T0);
        var told = new List<(string User, PanelAction Action, string Why)>();
        server.NotDone += (command, why) => { lock (told) told.Add((command.User, command.Request.Action, why.Message)); };
        server.Start();
        using var client = new RemoteSiteFeed(bus.AddClient(), "LAB\\alex", clock: () => T0);
        client.Start(false);
        Guid panel = client.Current.Panels[0].Id;

        await client.SendAsync(new PanelRequest(panel, PanelAction.AllOnDelay, new[] { 1 }, Array.Empty<int>()), CancellationToken.None);

        // The reply is sent after the telling, so by now it has happened.
        lock (told) Assert.Equal(("LAB\\alex", PanelAction.AllOnDelay, "A point in the area is open."), Assert.Single(told));

        // And the area arming a moment later, at the keypad, is not put down to the operator who was refused.
        var keypad = new XpIntrusion.Core.Events.PanelEvent(0, T0.AddSeconds(20), XpIntrusion.Core.Events.PanelEventKind.AreaAllOn, panel, "Headquarters", 1, "Lobby", 0, string.Empty);
        Assert.Equal(string.Empty, ledger.Name(keypad).By);
    }

    [Fact]
    public async Task A_refusal_comes_back_in_the_panels_words()
    {
        var bus = new Bus();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        using var server = new SiteLinkServer(demo, new Refusing("The panel would not arm. A point in the area is open or bypassed."), bus.Server);
        server.Start();
        using var client = new RemoteSiteFeed(bus.AddClient(), "operator", clock: () => T0);
        client.Start(false);

        PanelReply reply = await client.SendAsync(new PanelRequest(client.Current.Panels[0].Id, PanelAction.AllOnDelay, new[] { 1 }, Array.Empty<int>()), CancellationToken.None);

        Assert.Equal((false, "The panel would not arm. A point in the area is open or bypassed."), (reply.Succeeded, reply.Message));
    }

    [Fact]
    public async Task A_server_side_failure_is_reported_as_not_known_rather_than_done()
    {
        var bus = new Bus();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        using var server = new SiteLinkServer(demo, new Throwing(), bus.Server);
        server.Start();
        using var client = new RemoteSiteFeed(bus.AddClient(), "operator", clock: () => T0);
        client.Start(false);

        PanelReply reply = await client.SendAsync(new PanelRequest(client.Current.Panels[0].Id, PanelAction.Disarm, new[] { 1 }, Array.Empty<int>()), CancellationToken.None);

        Assert.False(reply.Succeeded);
        Assert.Contains("not known whether this was done", reply.Message);
    }

    [Fact]
    public void The_server_only_sends_when_something_really_changed()
    {
        var bus = new Bus();
        var feed = new FakeFeed();
        feed.Set(Panel("Home", ConnectionState.Online));
        using var server = new SiteLinkServer(feed, new Refusing("no"), bus.Server);
        server.Start();
        int afterStart = bus.Server.Sent.Count;

        // The half-minute read: same content, newer time.
        feed.Set(feed.Current.Panels[0], T0.AddSeconds(30));
        feed.Set(feed.Current.Panels[0], T0.AddSeconds(60));
        int afterRereads = bus.Server.Sent.Count;
        feed.Set(feed.Current.Panels[0] with { Connection = ConnectionState.Offline, Problem = "The panel closed the connection." }, T0.AddSeconds(61));

        Assert.Equal(1, afterStart);
        Assert.Equal(1, afterRereads);
        Assert.Equal(2, bus.Server.Sent.Count);
    }

    [Fact]
    public async Task A_request_delivered_twice_is_carried_out_once()
    {
        var bus = new Bus();
        var feed = new FakeFeed();
        var commands = new Counting();
        using var server = new SiteLinkServer(feed, commands, bus.Server);
        server.Start();
        Bus.End client = bus.AddClient();
        string text = LinkJson.Write(new CommandMessage("same-id", "operator", new PanelRequest(Guid.NewGuid(), PanelAction.Disarm, new[] { 1 }, Array.Empty<int>())));

        client.Send(LinkIds.CommandRequest, text);
        client.Send(LinkIds.CommandRequest, text);
        await commands.FirstCall.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(150);

        Assert.Equal(1, commands.Calls);
    }

    [Fact]
    public async Task A_request_the_server_cannot_read_is_not_carried_out()
    {
        var bus = new Bus();
        var commands = new Counting();
        using var server = new SiteLinkServer(new FakeFeed(), commands, bus.Server);
        server.Start();

        bus.AddClient().Send(LinkIds.CommandRequest, "{\"requestId\":\"x\",\"panel\":\"" + Guid.NewGuid() + "\",\"action\":\"OpenTheVault\"}");
        await Task.Delay(150);

        Assert.Equal(0, commands.Calls);
    }

    // ---- The client when the server is not there ----

    [Fact]
    public void Before_the_server_answers_the_client_says_connecting_and_then_says_it_is_not_answering()
    {
        DateTimeOffset now = T0;
        var bus = new Bus { Down = true };
        using var client = new RemoteSiteFeed(bus.AddClient(), "operator", clock: () => now);

        client.Start(false);
        SiteNotice? atStart = client.Current.Notice;
        now = T0.AddSeconds(3);
        client.Check();
        SiteNotice? afterThree = client.Current.Notice;
        now = T0.AddSeconds(7);
        client.Check();

        Assert.Equal(RemoteSiteFeed.ConnectingNotice, atStart);
        Assert.Equal(RemoteSiteFeed.ConnectingNotice, afterThree);
        Assert.Equal(RemoteSiteFeed.NeverAnsweredNotice, client.Current.Notice);
        Assert.Empty(client.Current.Panels);
        Assert.False(client.ServerAnswering);
    }

    [Fact]
    public void Until_the_first_answer_the_client_asks_every_two_seconds()
    {
        DateTimeOffset now = T0;
        var bus = new Bus { Down = true };
        Bus.End end = bus.AddClient();
        using var client = new RemoteSiteFeed(end, "operator", clock: () => now);
        client.Start(false);

        for (int second = 1; second <= 6; second++)
        {
            now = T0.AddSeconds(second);
            client.Check();
        }

        // At 0, 2, 4 and 6 seconds.
        Assert.Equal(4, end.Sent.Count(m => m.Id == LinkIds.SnapshotRequest));
    }

    [Fact]
    public async Task When_the_server_stops_answering_the_last_state_stays_but_is_marked_and_nothing_can_be_sent()
    {
        DateTimeOffset now = T0;
        var bus = new Bus();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        using var server = new SiteLinkServer(demo, demo, bus.Server);
        server.Start();
        Bus.End end = bus.AddClient();
        using var client = new RemoteSiteFeed(end, "operator", clock: () => now);
        client.Start(false);
        Guid panel = client.Current.Panels[0].Id;

        bus.Down = true;
        now = T0.AddSeconds(14);
        client.Check();
        bool stillLive = client.ServerAnswering && client.Current.Notice == null;
        now = T0.AddSeconds(16);
        client.Check();
        int sentBefore = end.Sent.Count;
        PanelReply reply = await client.SendAsync(new PanelRequest(panel, PanelAction.Disarm, new[] { 2 }, Array.Empty<int>()), CancellationToken.None);

        Assert.True(stillLive, "One missed answer is not yet a lost server.");
        Assert.False(client.ServerAnswering);
        Assert.Equal(RemoteSiteFeed.StoppedAnsweringNotice, client.Current.Notice);
        Assert.Equal(3, client.Current.Panels.Count);
        Assert.All(client.Current.Panels, p => Assert.Equal((ConnectionState.Offline, RemoteSiteFeed.StoppedAnsweringNotice.Detail), (p.Connection, p.Problem)));
        Assert.Empty(WorkspaceActions.For(client.Current, "p:" + panel.ToString("N")));
        Assert.False(reply.Succeeded);
        Assert.Contains("Nothing was sent", reply.Message);
        Assert.Equal(sentBefore, end.Sent.Count);

        // And when it comes back, so does the live state.
        bus.Down = false;
        now = T0.AddSeconds(22);
        client.Check();

        Assert.True(client.ServerAnswering);
        Assert.Null(client.Current.Notice);
        Assert.Equal(ConnectionState.Online, client.Current.Panels[0].Connection);
    }

    [Fact]
    public void A_server_that_refuses_this_client_is_said_to_be_refusing_with_what_to_do_about_it()
    {
        // Seen on a real system: four hours after signing in, XProtect no longer accepted the Smart
        // Client's sign-in, and the Event Server refused every message from it until it signed in again.
        DateTimeOffset now = T0;
        var bus = new Bus();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        using var server = new SiteLinkServer(demo, demo, bus.Server);
        server.Start();
        var channel = new Troubled(bus.AddClient());
        using var client = new RemoteSiteFeed(channel, "operator", clock: () => now);
        client.Start(false);

        channel.Error = new LinkRefusedException("The Event Server refused the message.", new InvalidOperationException("Unable to Transmit", new Exception("Token validation failed")));
        now = T0.AddSeconds(6);
        client.Check();
        bool stillLive = client.ServerAnswering && client.Current.Notice == null;
        now = T0.AddSeconds(16);
        client.Check();

        Assert.True(stillLive, "One refused question is not yet a lost server.");
        Assert.False(client.ServerAnswering);
        Assert.Same(RemoteSiteFeed.RefusedNotice, client.Current.Notice);
        Assert.Contains("sign in again", RemoteSiteFeed.RefusedNotice.Detail);
        Assert.All(client.Current.Panels, p => Assert.Equal((ConnectionState.Offline, RemoteSiteFeed.RefusedNotice.Detail), (p.Connection, p.Problem)));
        Assert.Equal("The Event Server refused the message. Unable to Transmit Token validation failed", client.SendProblem);

        // Signed in again: the questions are accepted, and the page is live.
        channel.Error = null;
        now = T0.AddSeconds(22);
        client.Check();

        Assert.True(client.ServerAnswering);
        Assert.Null(client.Current.Notice);
        Assert.Equal(string.Empty, client.SendProblem);
    }

    [Fact]
    public void A_server_that_cannot_be_reached_is_not_called_a_refusal()
    {
        DateTimeOffset now = T0;
        var bus = new Bus();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        using var server = new SiteLinkServer(demo, demo, bus.Server);
        server.Start();
        var channel = new Troubled(bus.AddClient());
        using var client = new RemoteSiteFeed(channel, "operator", clock: () => now);
        client.Start(false);

        channel.Error = new InvalidOperationException("Unable to reach EventServer");
        now = T0.AddSeconds(16);
        client.Check();

        Assert.Same(RemoteSiteFeed.StoppedAnsweringNotice, client.Current.Notice);
        Assert.Equal("Unable to reach EventServer", client.SendProblem);

        // From unreachable to refusing is a change worth saying: the remedy is a different one.
        channel.Error = new LinkRefusedException("The Event Server refused the message.");
        now = T0.AddSeconds(22);
        client.Check();

        Assert.Same(RemoteSiteFeed.RefusedNotice, client.Current.Notice);
    }

    [Fact]
    public void A_connection_replaced_underneath_is_followed_within_a_second()
    {
        // A Management Client signs out and in again without restarting when it reloads, and XProtect
        // closes the connection as it does. Found on the first real install: the page went out of date for good.
        DateTimeOffset now = T0;
        var bus = new Bus();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        using var server = new SiteLinkServer(demo, demo, bus.Server);
        server.Start();
        Bus.End end = bus.AddClient();
        var channel = new Replaceable(end);
        using var client = new RemoteSiteFeed(channel, "operator", clock: () => now);
        client.Start(false);
        int asked = end.Sent.Count;

        channel.CloseUnderneath();
        channel.NewOneReady = true;
        now = T0.AddSeconds(1);
        client.Check();

        Assert.Equal(1, channel.Restored);
        Assert.Equal(asked + 1, end.Sent.Count);   // Asked at once, not after the five-second interval.
        Assert.True(client.ServerAnswering);
        Assert.Null(client.Current.Notice);
    }

    [Fact]
    public void While_there_is_no_connection_to_follow_the_link_says_so_and_recovers_when_there_is_one()
    {
        DateTimeOffset now = T0;
        var bus = new Bus();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        using var server = new SiteLinkServer(demo, demo, bus.Server);
        server.Start();
        var channel = new Replaceable(bus.AddClient());
        using var client = new RemoteSiteFeed(channel, "operator", clock: () => now);
        client.Start(false);

        // Signed out: the old connection is closed, there is no new one, and asking for one fails.
        channel.CloseUnderneath();
        channel.Failing = true;
        now = T0.AddSeconds(16);
        client.Check();
        bool saidSo = !client.ServerAnswering && client.Current.Notice == RemoteSiteFeed.StoppedAnsweringNotice;

        channel.Failing = false;
        channel.NewOneReady = true;
        now = T0.AddSeconds(17);
        client.Check();

        Assert.True(saidSo);
        Assert.True(client.ServerAnswering);
        Assert.Null(client.Current.Notice);
        Assert.Equal(ConnectionState.Online, client.Current.Panels[0].Connection);
    }

    [Fact]
    public void A_restarted_server_is_never_mistaken_for_the_old_one()
    {
        DateTimeOffset now = T0;
        var bus = new Bus();
        var feed = new FakeFeed();
        feed.Set(Panel("Before", ConnectionState.Online));
        var oldServer = new SiteLinkServer(feed, new Refusing("no"), bus.Server);
        oldServer.Start();
        using var client = new RemoteSiteFeed(bus.AddClient(), "operator", clock: () => now);
        client.Start(false);
        oldServer.Dispose();

        // The new server has different content and has not announced it to this client.
        var newFeed = new FakeFeed();
        newFeed.Set(Panel("After", ConnectionState.Online));
        bus.Down = true;
        using var newServer = new SiteLinkServer(newFeed, new Refusing("no"), bus.Server);
        newServer.Start();
        bus.Down = false;
        now = T0.AddSeconds(5);
        client.Check();

        Assert.NotEqual(oldServer.Version, newServer.Version);
        Assert.Equal("After", client.Current.Panels.Single().Name);
    }

    [Fact]
    public void Nothing_changed_about_a_state_the_client_does_not_hold_makes_it_ask_for_everything()
    {
        DateTimeOffset now = T0;
        var bus = new Bus();
        var feed = new FakeFeed();
        feed.Set(Panel("Home", ConnectionState.Online));
        using var server = new SiteLinkServer(feed, new Refusing("no"), bus.Server);
        server.Start();
        Bus.End end = bus.AddClient();
        using var client = new RemoteSiteFeed(end, "operator", clock: () => now);
        client.Start(false);

        // A change this client never received, then an answer meant for someone else that says "you are current".
        bus.Down = true;
        feed.Set(Panel("Home", ConnectionState.Offline), T0.AddSeconds(1));
        bus.Down = false;
        end.Deliver(LinkIds.Snapshot, LinkJson.Write(new SnapshotMessage(server.Version, null)), null);
        ConnectionState whileWaiting = client.Current.Panels.Single().Connection;
        now = T0.AddSeconds(1);
        client.Check();

        Assert.Equal(ConnectionState.Online, whileWaiting);
        Assert.Equal(0, LinkJson.ReadSnapshotRequest(end.Sent.Last().Text, out DateTimeOffset? askedAt));
        Assert.Equal(now, askedAt);
        Assert.Equal(ConnectionState.Offline, client.Current.Panels.Single().Connection);
    }

    [Fact]
    public void A_server_with_no_panels_tells_the_operator_where_to_add_one()
    {
        var bus = new Bus();
        using var server = new SiteLinkServer(new FakeFeed(), new Refusing("no"), bus.Server);
        server.Start();
        using var client = new RemoteSiteFeed(bus.AddClient(), "operator", clock: () => T0);

        client.Start(false);

        Assert.True(client.ServerAnswering);
        Assert.Equal(RemoteSiteFeed.NoPanelsNotice, client.Current.Notice);
    }

    [Fact]
    public async Task An_action_the_server_never_answers_is_reported_as_not_known()
    {
        var bus = new Bus();
        var feed = new FakeFeed();
        feed.Set(Panel("Home", ConnectionState.Online));
        using var server = new SiteLinkServer(feed, new NeverAnswering(), bus.Server);
        server.Start();
        using var client = new RemoteSiteFeed(bus.AddClient(), "operator", commandTimeout: TimeSpan.FromMilliseconds(200), clock: () => T0);
        client.Start(false);

        PanelReply reply = await client.SendAsync(new PanelRequest(feed.Current.Panels[0].Id, PanelAction.Disarm, new[] { 1 }, Array.Empty<int>()), CancellationToken.None);

        Assert.False(reply.Succeeded);
        Assert.Equal("The Event Server did not answer, so it is not known whether this was done.", reply.Message);
    }

    // ---- Every configured panel behind one feed ----

    [Fact]
    public void Panels_appear_in_the_order_they_were_configured_under_their_configured_names()
    {
        var a = new FakeFeed();
        var b = new FakeFeed();
        a.Set(Panel("Name From Panel A", ConnectionState.Online));
        b.Set(Panel("Name From Panel B", ConnectionState.Online));
        Guid idA = Guid.NewGuid(), idB = Guid.NewGuid();
        using var hub = new PanelHub(() => T0);

        hub.Configure(new[] { Source(idB, "Warehouse", b), Source(idA, "Office", a) });

        Assert.Equal(new[] { "Warehouse", "Office" }, hub.Current.Panels.Select(p => p.Name));
        Assert.Equal(new[] { idB, idA }, hub.Current.Panels.Select(p => p.Id));
        Assert.True(a.Started && b.Started);
    }

    [Fact]
    public void A_change_on_any_panel_gives_one_new_snapshot_of_all_of_them()
    {
        var a = new FakeFeed();
        var b = new FakeFeed();
        a.Set(Panel("A", ConnectionState.Online));
        b.Set(Panel("B", ConnectionState.Connecting));
        using var hub = new PanelHub(() => T0);
        hub.Configure(new[] { Source(Guid.NewGuid(), "A", a), Source(Guid.NewGuid(), "B", b) });
        var seen = new List<SiteSnapshot>();
        hub.Changed += (s, e) => seen.Add(e);

        b.Set(Panel("B", ConnectionState.Online));

        SiteSnapshot only = Assert.Single(seen);
        Assert.Equal(new[] { ConnectionState.Online, ConnectionState.Online }, only.Panels.Select(p => p.Connection));
    }

    [Fact]
    public void A_panel_that_has_not_reported_yet_shows_as_connecting()
    {
        using var hub = new PanelHub(() => T0);

        hub.Configure(new[] { Source(Guid.NewGuid(), "New", new FakeFeed()) });

        Assert.Equal(ConnectionState.Connecting, hub.Current.Panels.Single().Connection);
    }

    [Fact]
    public void A_panel_whose_settings_are_incomplete_is_listed_with_the_reason_and_never_connected_to()
    {
        bool created = false;
        using var hub = new PanelHub(() => T0);

        hub.Configure(new[] { new PanelSource(Guid.NewGuid(), "Annex", "key", "Enter the panel's address in the Management Client.", () => { created = true; return new FakeFeed(); }) });

        PanelState panel = hub.Current.Panels.Single();
        Assert.Equal(("Annex", ConnectionState.Offline, "Enter the panel's address in the Management Client."), (panel.Name, panel.Connection, panel.Problem));
        Assert.False(created);
    }

    [Fact]
    public void Renaming_a_panel_keeps_its_connection()
    {
        var feed = new FakeFeed();
        feed.Set(Panel("x", ConnectionState.Online));
        int made = 0;
        Guid id = Guid.NewGuid();
        using var hub = new PanelHub(() => T0);
        hub.Configure(new[] { new PanelSource(id, "Old Name", "10.0.0.5:7700", string.Empty, () => { made++; return feed; }) });

        hub.Configure(new[] { new PanelSource(id, "New Name", "10.0.0.5:7700", string.Empty, () => { made++; return new FakeFeed(); }) });

        Assert.Equal(1, made);
        Assert.False(feed.Disposed);
        Assert.Equal(("New Name", ConnectionState.Online), (hub.Current.Panels.Single().Name, hub.Current.Panels.Single().Connection));
    }

    [Fact]
    public void Changing_the_address_lets_go_of_the_old_connection_before_making_the_new_one()
    {
        var order = new List<string>();
        var oldFeed = new FakeFeed { OnDispose = () => order.Add("old released") };
        Guid id = Guid.NewGuid();
        using var hub = new PanelHub(() => T0);
        hub.Configure(new[] { new PanelSource(id, "Panel", "10.0.0.5:7700", string.Empty, () => oldFeed) });

        hub.Configure(new[] { new PanelSource(id, "Panel", "10.0.0.9:7700", string.Empty, () => { order.Add("new made"); return new FakeFeed(); }) });

        Assert.Equal(new[] { "old released", "new made" }, order);
        Assert.True(oldFeed.Disposed);
    }

    [Fact]
    public void A_panel_that_was_removed_is_let_go_and_no_longer_listed()
    {
        var kept = new FakeFeed();
        var removed = new FakeFeed();
        Guid keptId = Guid.NewGuid();
        using var hub = new PanelHub(() => T0);
        hub.Configure(new[] { Source(keptId, "Kept", kept), Source(Guid.NewGuid(), "Removed", removed) });

        hub.Configure(new[] { Source(keptId, "Kept", kept) });
        int before = hub.Current.Panels.Count;
        removed.Set(Panel("Removed", ConnectionState.Online));

        Assert.True(removed.Disposed);
        Assert.False(kept.Disposed);
        Assert.Equal(1, before);
        Assert.Equal("Kept", hub.Current.Panels.Single().Name);
    }

    [Fact]
    public async Task An_action_goes_to_the_panel_it_is_for()
    {
        var a = new FakeFeed();
        var b = new FakeFeed();
        Guid idA = Guid.NewGuid(), idB = Guid.NewGuid();
        using var hub = new PanelHub(() => T0);
        hub.Configure(new[] { Source(idA, "A", a), Source(idB, "B", b) });

        PanelReply sent = await hub.SendAsync(new PanelRequest(idB, PanelAction.Disarm, new[] { 1 }, Array.Empty<int>()), CancellationToken.None);
        PanelReply unknown = await hub.SendAsync(new PanelRequest(Guid.NewGuid(), PanelAction.Disarm, new[] { 1 }, Array.Empty<int>()), CancellationToken.None);

        Assert.True(sent.Succeeded);
        Assert.Empty(a.Requests);
        Assert.Equal(idB, Assert.Single(b.Requests).PanelId);
        Assert.Equal((false, "The panel is not connected."), (unknown.Succeeded, unknown.Message));
    }

    [Fact]
    public void Shutting_down_lets_go_of_every_panel()
    {
        var a = new FakeFeed();
        var b = new FakeFeed();
        var hub = new PanelHub(() => T0);
        hub.Configure(new[] { Source(Guid.NewGuid(), "A", a), Source(Guid.NewGuid(), "B", b) });

        hub.Dispose();
        hub.Configure(new[] { Source(Guid.NewGuid(), "C", new FakeFeed()) });

        Assert.True(a.Disposed && b.Disposed);
    }

    // ---- Helpers ----

    private static PanelState Panel(string name, ConnectionState connection)
    {
        var area = new AreaState(1, "House", ArmState.Disarmed, 1, new[] { new PointState(1, "Front Door", PointKind.DoorContact, PointStatus.Normal, null) }, null);
        return new PanelState(Guid.Parse("11111111-2222-3333-4444-555555555555"), name, PanelModel.B9512G, connection, new[] { area });
    }

    private static PanelSource Source(Guid id, string name, FakeFeed feed) => new(id, name, "key", string.Empty, () => feed);

    /// <summary>A message bus in memory. Delivery happens at once, on the sender's thread.</summary>
    [Fact]
    public void When_answers_by_address_are_lost_but_the_server_is_there_the_client_asks_for_answers_to_everyone()
    {
        DateTimeOffset now = T0;
        var bus = new Bus();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        using var server = new SiteLinkServer(demo, demo, bus.Server);
        server.Start();
        var lossy = new Lossy(bus.AddClient());
        var said = new List<string>();
        using var client = new RemoteSiteFeed(lossy, "operator", clock: () => now) { Log = said.Add };
        client.Start(false);
        Assert.True(client.ServerAnswering);

        // From now on XProtect loses the server's answers to this client; what the server sends everyone still arrives.
        lossy.DropAnswers = true;
        foreach (int second in new[] { 5, 10, 15 })
        {
            now = T0.AddSeconds(second);
            client.Check();
            if (second == 10) bus.Server.Send(LinkIds.Snapshot, LinkJson.Write(new SnapshotMessage(VersionOf(client), null) { SentAt = now }));
        }

        Assert.False(lossy.RepliesToAll);
        now = T0.AddSeconds(16);
        client.Check();

        Assert.True(lossy.RepliesToAll);
        Assert.Contains(said, l => l.StartsWith("The Event Server's answers to this client are not arriving"));
        Assert.True(client.ServerAnswering);
        Assert.Null(client.Current.Notice);
    }

    [Fact]
    public void A_server_that_is_only_restarting_does_not_make_the_client_ask_for_answers_to_everyone()
    {
        DateTimeOffset now = T0;
        var bus = new Bus();
        using var demo = new DemoSiteFeed(() => T0);
        demo.Start();
        using var server = new SiteLinkServer(demo, demo, bus.Server);
        server.Start();
        var lossy = new Lossy(bus.AddClient());
        using var client = new RemoteSiteFeed(lossy, "operator", clock: () => now);
        client.Start(false);

        // Nothing at all comes from the server for a minute, then it answers again.
        bus.Down = true;
        for (int second = 5; second <= 60; second += 5)
        {
            now = T0.AddSeconds(second);
            client.Check();
        }

        Assert.Equal(RemoteSiteFeed.StoppedAnsweringNotice, client.Current.Notice);
        bus.Down = false;
        now = T0.AddSeconds(65);
        client.Check();

        Assert.False(lossy.RepliesToAll);
        Assert.True(client.ServerAnswering);
    }

    private static long VersionOf(RemoteSiteFeed client) =>
        (long)typeof(RemoteSiteFeed).GetField("_version", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(client)!;

    /// <summary>
    /// A client's channel on an XProtect message bus that loses the server's answers to this client (answers carry the
    /// time they were asked) until it asks for its answers to be sent to everyone; messages to everyone get through.
    /// </summary>
    private sealed class Lossy : IRepliesToAllChannel
    {
        private readonly Bus.End _inner;

        public Lossy(Bus.End inner)
        {
            _inner = inner;
            _inner.Received += (s, message) =>
            {
                if (DropAnswers && !RepliesToAll && message.Id == LinkIds.Snapshot && LinkJson.ReadSnapshot(message.Text).AskedAt != null) return;
                Received?.Invoke(this, message);
            };
        }

        public event EventHandler<LinkMessage>? Received;

        public bool DropAnswers { get; set; }

        public bool RepliesToAll { get; set; }

        public void Send(string id, string text, object? to = null) => _inner.Send(id, text, to);
    }

    private sealed class Bus
    {
        private readonly List<End> _clients = new();

        public Bus()
        {
            Server = new End(this, true);
        }

        public End Server { get; }

        /// <summary>While true, nothing gets through in either direction.</summary>
        public bool Down { get; set; }

        public End AddClient()
        {
            var client = new End(this, false);
            lock (_clients) _clients.Add(client);
            return client;
        }

        public sealed class End : IMessageChannel
        {
            private readonly Bus _bus;
            private readonly bool _isServer;
            private readonly List<(string Id, string Text)> _sent = new();

            public End(Bus bus, bool isServer)
            {
                _bus = bus;
                _isServer = isServer;
            }

            public event EventHandler<LinkMessage>? Received;

            public IReadOnlyList<(string Id, string Text)> Sent
            {
                get
                {
                    lock (_sent) return _sent.ToList();
                }
            }

            public void Send(string id, string text, object? to = null)
            {
                lock (_sent) _sent.Add((id, text));
                if (_bus.Down) return;

                if (!_isServer)
                {
                    _bus.Server.Deliver(id, text, this);
                    return;
                }

                List<End> targets;
                lock (_bus._clients) targets = to is End one ? new List<End> { one } : _bus._clients.ToList();
                foreach (End target in targets) target.Deliver(id, text, null);
            }

            public void Deliver(string id, string text, object? from) => Received?.Invoke(this, new LinkMessage(id, text, from));
        }
    }

    /// <summary>A client's channel that can be made to fail every send with a given error.</summary>
    private sealed class Troubled : IMessageChannel
    {
        private readonly Bus.End _inner;

        public Troubled(Bus.End inner)
        {
            _inner = inner;
            _inner.Received += (s, message) => Received?.Invoke(this, message);
        }

        public event EventHandler<LinkMessage>? Received;

        /// <summary>While set, sending throws this and nothing goes out.</summary>
        public Exception? Error { get; set; }

        public void Send(string id, string text, object? to = null)
        {
            if (Error != null) throw Error;
            _inner.Send(id, text, to);
        }
    }

    /// <summary>A client's channel whose connection can be closed underneath it, the way XProtect does on sign-out.</summary>
    private sealed class Replaceable : IRestorableChannel
    {
        private readonly Bus.End _inner;
        private bool _closed;

        public Replaceable(Bus.End inner)
        {
            _inner = inner;
            _inner.Received += (s, message) =>
            {
                if (!_closed) Received?.Invoke(this, message);
            };
        }

        public event EventHandler<LinkMessage>? Received;

        /// <summary>True once XProtect has made the connection that replaces the closed one.</summary>
        public bool NewOneReady { get; set; }

        /// <summary>While true, looking for the new connection throws, as it does while signed out.</summary>
        public bool Failing { get; set; }

        public int Restored { get; private set; }

        public void CloseUnderneath() => _closed = true;

        public void Send(string id, string text, object? to = null)
        {
            if (!_closed) _inner.Send(id, text, to);
        }

        public bool Restore()
        {
            if (Failing) throw new InvalidOperationException("Signed out.");
            if (!_closed || !NewOneReady) return false;
            _closed = false;
            NewOneReady = false;
            Restored++;
            return true;
        }
    }

    private sealed class FakeFeed : ISiteFeed, IPanelCommands
    {
        public SiteSnapshot Current { get; private set; } = SiteSnapshot.Empty;

        public event EventHandler<SiteSnapshot>? Changed;

        public bool Started { get; private set; }

        public bool Disposed { get; private set; }

        public Action? OnDispose { get; set; }

        public List<PanelRequest> Requests { get; } = new();

        public void Start() => Started = true;

        public void Set(PanelState panel, DateTimeOffset? at = null)
        {
            Current = new SiteSnapshot(new[] { panel }, at ?? T0, false);
            Changed?.Invoke(this, Current);
        }

        public Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(PanelReply.Done);
        }

        public void Dispose()
        {
            Disposed = true;
            OnDispose?.Invoke();
        }
    }

    private sealed class Refusing : IPanelCommands
    {
        private readonly string _why;

        public Refusing(string why) => _why = why;

        public Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken) => Task.FromResult(PanelReply.Failed(_why));
    }

    private sealed class Throwing : IPanelCommands
    {
        public Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken) => throw new InvalidOperationException("Something broke.");
    }

    private sealed class NeverAnswering : IPanelCommands
    {
        public Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken) => new TaskCompletionSource<PanelReply>().Task;
    }

    private sealed class Counting : IPanelCommands
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public TaskCompletionSource<bool> FirstCall { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            FirstCall.TrySetResult(true);
            return Task.FromResult(PanelReply.Done);
        }
    }
}
