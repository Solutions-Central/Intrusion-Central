using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Tests;

public class EventTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 13, 17, 0, 0, TimeSpan.FromHours(-5));
    private static readonly Guid PanelId = new("11111111-2222-3333-4444-555555555555");

    // ---- What counts as an event ----

    [Fact]
    public void Nothing_changed_means_no_events()
    {
        SiteSnapshot site = Site(Online(Area(1, ArmState.Disarmed, Point(1, PointStatus.Normal))));

        Assert.Empty(EventDeriver.Between(site, site with { TakenAt = T0.AddSeconds(30) }, T0));
    }

    [Theory]
    [InlineData(PointStatus.Normal, PointStatus.Faulted, PanelEventKind.PointFaulted)]
    [InlineData(PointStatus.Faulted, PointStatus.Normal, PanelEventKind.PointRestored)]
    [InlineData(PointStatus.Faulted, PointStatus.Alarm, PanelEventKind.PointAlarm)]
    [InlineData(PointStatus.Alarm, PointStatus.Normal, PanelEventKind.PointRestored)]
    [InlineData(PointStatus.Normal, PointStatus.Trouble, PanelEventKind.PointTrouble)]
    [InlineData(PointStatus.Normal, PointStatus.Bypassed, PanelEventKind.PointBypassed)]
    [InlineData(PointStatus.Bypassed, PointStatus.Normal, PanelEventKind.PointUnbypassed)]
    [InlineData(PointStatus.Bypassed, PointStatus.Faulted, PanelEventKind.PointFaulted)]
    public void A_point_changing_status_is_one_event_named_for_where_it_ended_up(PointStatus from, PointStatus to, PanelEventKind expected)
    {
        SiteSnapshot before = Site(Online(Area(2, ArmState.Disarmed, Point(7, from))));
        SiteSnapshot after = Site(Online(Area(2, ArmState.Disarmed, Point(7, to))));

        PanelEvent e = Assert.Single(EventDeriver.Between(before, after, T0));

        Assert.Equal(expected, e.Kind);
        Assert.Equal((PanelId, "Head Office", 2, "Area 2", 7, "Point 7", T0), (e.PanelId, e.PanelName, e.AreaNumber, e.AreaName, e.PointNumber, e.PointName, e.At));
        Assert.Equal("Point 7", e.Subject);
    }

    [Theory]
    [InlineData(ArmState.Disarmed, ArmState.AllOn, PanelEventKind.AreaAllOn)]
    [InlineData(ArmState.Disarmed, ArmState.PartOn, PanelEventKind.AreaPartOn)]
    [InlineData(ArmState.AllOn, ArmState.Disarmed, PanelEventKind.AreaDisarmed)]
    [InlineData(ArmState.PartOn, ArmState.AllOn, PanelEventKind.AreaAllOn)]
    public void An_area_being_armed_or_disarmed_is_one_event(ArmState from, ArmState to, PanelEventKind expected)
    {
        SiteSnapshot before = Site(Online(Area(3, from, Point(1, PointStatus.Normal))));
        SiteSnapshot after = Site(Online(Area(3, to, Point(1, PointStatus.Normal))));

        PanelEvent e = Assert.Single(EventDeriver.Between(before, after, T0));

        Assert.Equal((expected, 3, 0, "Area 3"), (e.Kind, e.AreaNumber, e.PointNumber, e.Subject));
    }

    [Fact]
    public void A_panel_coming_back_is_one_event_and_what_it_then_shows_is_not_news()
    {
        // While it was away a door opened and an area was armed. Nobody knows when, so neither is reported
        // as having just happened.
        SiteSnapshot before = Site(Panel(ConnectionState.Connecting, Area(1, ArmState.Disarmed, Point(1, PointStatus.Normal))));
        SiteSnapshot after = Site(Online(Area(1, ArmState.AllOn, Point(1, PointStatus.Faulted))));

        PanelEvent e = Assert.Single(EventDeriver.Between(before, after, T0));

        Assert.Equal((PanelEventKind.PanelOnline, 0, 0, "Head Office"), (e.Kind, e.AreaNumber, e.PointNumber, e.Subject));
    }

    [Fact]
    public void A_panel_going_away_is_one_event_whatever_else_the_last_reading_said()
    {
        SiteSnapshot before = Site(Online(Area(1, ArmState.Disarmed, Point(1, PointStatus.Normal))));
        SiteSnapshot after = Site(Panel(ConnectionState.Offline));

        Assert.Equal(PanelEventKind.PanelOffline, Assert.Single(EventDeriver.Between(before, after, T0)).Kind);
    }

    [Fact]
    public void A_panel_or_point_seen_for_the_first_time_has_nothing_to_have_changed_from()
    {
        SiteSnapshot noPanels = SiteSnapshot.Empty;
        SiteSnapshot connecting = Site(Panel(ConnectionState.Connecting));
        SiteSnapshot onePoint = Site(Online(Area(1, ArmState.Disarmed, Point(1, PointStatus.Normal))));
        SiteSnapshot twoPoints = Site(Online(Area(1, ArmState.Disarmed, Point(1, PointStatus.Normal), Point(2, PointStatus.Faulted))));

        Assert.Empty(EventDeriver.Between(noPanels, connecting, T0));
        Assert.Empty(EventDeriver.Between(onePoint, twoPoints, T0));
    }

    [Fact]
    public void Several_things_at_once_are_several_events_in_panel_order()
    {
        SiteSnapshot before = Site(Online(
            Area(1, ArmState.Disarmed, Point(1, PointStatus.Normal), Point(2, PointStatus.Normal)),
            Area(2, ArmState.Disarmed, Point(9, PointStatus.Faulted))));
        SiteSnapshot after = Site(Online(
            Area(1, ArmState.AllOn, Point(1, PointStatus.Normal), Point(2, PointStatus.Alarm)),
            Area(2, ArmState.Disarmed, Point(9, PointStatus.Normal))));

        Assert.Equal(
            new[] { PanelEventKind.AreaAllOn, PanelEventKind.PointAlarm, PanelEventKind.PointRestored },
            EventDeriver.Between(before, after, T0).Select(e => e.Kind));
    }

    [Fact]
    public void Every_kind_of_event_has_a_name_and_an_id_of_its_own()
    {
        Assert.Equal(Enum.GetValues<PanelEventKind>().OrderBy(k => k), EventCatalog.All.Select(e => e.Kind).OrderBy(k => k));
        Assert.Equal(EventCatalog.All.Count, EventCatalog.All.Select(e => e.Id).Distinct().Count());
        Assert.Equal(EventCatalog.All.Count, EventCatalog.All.Select(e => e.Name).Distinct().Count());
        Assert.Equal(EventLevel.Alarm, EventCatalog.Of(PanelEventKind.PointAlarm).Level);
        Assert.Single(EventCatalog.All, e => e.Level == EventLevel.Alarm);
    }

    // ---- The history ----

    [Fact]
    public void The_history_numbers_events_as_they_come_and_keeps_only_the_newest()
    {
        var history = new EventHistory(capacity: 3);

        IReadOnlyList<PanelEvent> first = history.Add(new[] { Event(PanelEventKind.PointFaulted), Event(PanelEventKind.PointRestored) });
        history.Add(new[] { Event(PanelEventKind.AreaAllOn), Event(PanelEventKind.AreaDisarmed) });

        Assert.Equal(new long[] { 1, 2 }, first.Select(e => e.Number));
        Assert.Equal(4, history.Last);
        Assert.Equal(new long[] { 2, 3, 4 }, history.After(0, 10).Select(e => e.Number));
        Assert.Equal(new long[] { 4 }, history.After(3, 10).Select(e => e.Number));
        Assert.Equal(new long[] { 3, 4 }, history.After(0, 2).Select(e => e.Number));   // The newest, when there are too many.
        Assert.Empty(history.After(4, 10));
    }

    [Fact]
    public void A_restarted_server_carries_on_numbering_where_it_stopped()
    {
        string folder = NewFolder();
        try
        {
            var before = new EventHistory(new FileEventStore(folder));
            before.Add(new[] { Event(PanelEventKind.PointFaulted), Event(PanelEventKind.PointRestored) });

            var after = new EventHistory(new FileEventStore(folder));
            IReadOnlyList<PanelEvent> added = after.Add(new[] { Event(PanelEventKind.AreaAllOn) });

            Assert.Equal(3, Assert.Single(added).Number);
            Assert.Equal(new[] { PanelEventKind.PointFaulted, PanelEventKind.PointRestored, PanelEventKind.AreaAllOn }, after.After(0, 10).Select(e => e.Kind));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void An_event_is_one_line_in_the_file_whatever_its_names_contain()
    {
        string folder = NewFolder();
        try
        {
            var store = new FileEventStore(folder);
            PanelEvent odd = Event(PanelEventKind.PointAlarm) with { Number = 1, PointName = "Dock \"B\"\r\nRear · Ünïcode" };
            store.Append(new[] { odd, Event(PanelEventKind.PointRestored) with { Number = 2 } });

            string file = Assert.Single(Directory.GetFiles(folder));
            Assert.Equal("events-20261113.jsonl", Path.GetFileName(file));
            Assert.Equal(2, File.ReadAllLines(file).Length);
            Assert.Equal(odd, store.LoadRecent(10)[0]);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_damaged_line_is_skipped_and_the_rest_of_the_history_is_still_read()
    {
        string folder = NewFolder();
        try
        {
            var store = new FileEventStore(folder);
            store.Append(new[] { Event(PanelEventKind.PointFaulted) with { Number = 1 } });
            File.AppendAllText(Directory.GetFiles(folder)[0], "{\"n\":2,\"at\":\"2026-11-13T17:0\n");
            store.Append(new[] { Event(PanelEventKind.PointRestored) with { Number = 3 } });

            Assert.Equal(new long[] { 1, 3 }, store.LoadRecent(10).Select(e => e.Number));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Files_older_than_the_retention_period_are_deleted_and_recent_ones_are_read_across_days()
    {
        string folder = NewFolder();
        try
        {
            DateTime now = T0.UtcDateTime;
            var store = new FileEventStore(folder, keepDays: 30, utcNow: () => now);
            store.Append(new[] { Event(PanelEventKind.PointFaulted) with { Number = 1, At = T0.AddDays(-40) } });
            store.Append(new[] { Event(PanelEventKind.PointRestored) with { Number = 2, At = T0.AddDays(-1) } });

            // The clean-up runs once a day, so move to the next day and write again.
            now = now.AddDays(1);
            store.Append(new[] { Event(PanelEventKind.AreaAllOn) with { Number = 3, At = T0.AddDays(1) } });

            Assert.Equal(2, Directory.GetFiles(folder).Length);
            Assert.Equal(new long[] { 2, 3 }, store.LoadRecent(10).Select(e => e.Number));
            Assert.Equal(new long[] { 3 }, store.LoadRecent(1).Select(e => e.Number));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_history_that_cannot_be_saved_or_read_still_works_in_memory()
    {
        var log = new List<string>();
        var history = new EventHistory(new BrokenStore(), log: (text, ex) => log.Add(text));

        IReadOnlyList<PanelEvent> added = history.Add(new[] { Event(PanelEventKind.PointFaulted) });

        Assert.Single(added);
        Assert.True(added[0].Number > 1_000_000, "Numbers start above anything a client may hold from the lost history.");
        Assert.Single(history.After(0, 10));
        Assert.Equal(2, log.Count);
    }

    // ---- On the wire ----

    [Fact]
    public void Events_survive_the_trip_and_a_kind_from_a_newer_version_is_left_out()
    {
        PanelEvent e = Event(PanelEventKind.PointAlarm) with { Number = 638_000_000_000_000_001 };
        string text = LinkJson.Write(new EventsMessage(41, 638_000_000_000_000_001, new[] { e }));
        string newer = text.Replace("\"events\":[", "\"events\":[{\"n\":5,\"at\":\"2026-11-13T17:00:00.0000000-05:00\",\"kind\":\"DoorForced\",\"panel\":\"" + PanelId + "\"},");

        EventsMessage back = LinkJson.ReadEvents(newer);

        Assert.Equal((41L, 638_000_000_000_000_001L), (back.After, back.Last));
        Assert.Equal(e, Assert.Single(back.Events));
        Assert.Equal(new KeyValuePair<long, int>(12, 300), LinkJson.ReadEventsRequest(LinkJson.WriteEventsRequest(12, 300)));
        Assert.Equal(2000, LinkJson.ReadEventsRequest(LinkJson.WriteEventsRequest(0, 1_000_000)).Value);
    }

    // ---- Server and client together ----

    [Fact]
    public void How_things_stand_when_the_server_starts_is_not_an_event()
    {
        var feed = new SettableFeed(Site(Online(Area(1, ArmState.AllOn, Point(1, PointStatus.Faulted)))));
        var wire = new Wire();
        var history = new EventHistory();
        using var server = new EventLinkServer(feed, history, wire.Server, () => T0);
        server.Start();

        feed.Set(feed.Current with { TakenAt = T0.AddSeconds(30) });

        Assert.Equal(0, history.Last);
        Assert.Empty(wire.Server.Sent);
    }

    [Fact]
    public void A_change_is_kept_raised_once_and_reaches_a_client_that_was_already_listening()
    {
        var feed = new SettableFeed(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Normal)))));
        var wire = new Wire();
        var raised = new List<PanelEvent>();
        var history = new EventHistory();
        using var server = new EventLinkServer(feed, history, wire.Server, () => T0, raised.Add);
        server.Start();
        using var client = new RemoteEventFeed(wire.Client, clock: () => T0);
        int changes = 0;
        client.Changed += (s, e) => changes++;
        client.Start(false);

        feed.Set(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Faulted)))));
        feed.Set(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Normal)))));

        Assert.Equal(new[] { PanelEventKind.PointFaulted, PanelEventKind.PointRestored }, client.Events.Select(e => e.Kind));
        Assert.Equal(new long[] { 1, 2 }, client.Events.Select(e => e.Number));
        Assert.Equal(client.Events, raised);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void A_client_that_starts_later_gets_what_already_happened()
    {
        var feed = new SettableFeed(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Normal)))));
        var wire = new Wire();
        using var server = new EventLinkServer(feed, new EventHistory(), wire.Server, () => T0);
        server.Start();
        feed.Set(Site(Online(Area(1, ArmState.AllOn, Point(4, PointStatus.Normal)))));
        feed.Set(Site(Online(Area(1, ArmState.AllOn, Point(4, PointStatus.Alarm)))));

        using var client = new RemoteEventFeed(wire.Client, clock: () => T0);
        client.Start(false);

        Assert.Equal(new[] { PanelEventKind.AreaAllOn, PanelEventKind.PointAlarm }, client.Events.Select(e => e.Kind));
    }

    [Fact]
    public void News_that_shows_something_was_missed_makes_the_client_ask_for_the_gap()
    {
        DateTimeOffset now = T0;
        var feed = new SettableFeed(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Normal)))));
        var wire = new Wire();
        using var server = new EventLinkServer(feed, new EventHistory(), wire.Server, () => T0);
        server.Start();
        using var client = new RemoteEventFeed(wire.Client, clock: () => now);
        client.Start(false);

        wire.Down = true;
        feed.Set(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Faulted)))));   // Missed.
        wire.Down = false;
        feed.Set(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Normal)))));    // Arrives, but is event 2.
        bool heldBack = client.Events.Count == 0;
        now = T0.AddSeconds(1);
        client.Check();

        Assert.True(heldBack, "Showing event 2 without event 1 would leave a hole nobody could see.");
        Assert.Equal(new long[] { 1, 2 }, client.Events.Select(e => e.Number));
    }

    [Fact]
    public void A_history_that_was_started_again_replaces_what_the_client_held()
    {
        DateTimeOffset now = T0;
        var feed = new SettableFeed(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Normal)))));
        var wire = new Wire();
        var first = new EventLinkServer(feed, new EventHistory(), wire.Server, () => T0);
        first.Start();
        using var client = new RemoteEventFeed(wire.Client, clock: () => now);
        client.Start(false);
        feed.Set(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Faulted)))));
        feed.Set(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Normal)))));
        first.Dispose();

        // The server's files were lost: a new history, numbered from the start again.
        using var second = new EventLinkServer(feed, new EventHistory(), wire.Server, () => T0);
        second.Start();
        feed.Set(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Trouble)))));
        now = T0.AddSeconds(1);
        client.Check();

        Assert.Equal(new[] { PanelEventKind.PointTrouble }, client.Events.Select(e => e.Kind));
    }

    [Fact]
    public void The_client_keeps_only_as_many_events_as_it_was_told_to()
    {
        var feed = new SettableFeed(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Normal)))));
        var wire = new Wire();
        using var server = new EventLinkServer(feed, new EventHistory(), wire.Server, () => T0);
        server.Start();
        using var client = new RemoteEventFeed(wire.Client, keep: 3, clock: () => T0);
        client.Start(false);

        for (int i = 0; i < 5; i++)
        {
            feed.Set(Site(Online(Area(1, ArmState.Disarmed, Point(4, i % 2 == 0 ? PointStatus.Faulted : PointStatus.Normal)))));
        }

        Assert.Equal(new long[] { 3, 4, 5 }, client.Events.Select(e => e.Number));
    }

    // ---- The Events page ----

    [Fact]
    public void The_list_is_newest_first_with_a_heading_for_each_day_except_today_at_the_top()
    {
        DateTimeOffset now = T0;   // 5:00 PM
        var events = new[]
        {
            Event(PanelEventKind.PointFaulted) with { Number = 1, At = now.AddHours(-20) },    // Yesterday, 9:00 PM
            Event(PanelEventKind.PointRestored) with { Number = 2, At = now.AddHours(-19) },   // Yesterday, 10:00 PM
            Event(PanelEventKind.AreaAllOn) with { Number = 3, At = now.AddHours(-2), PointNumber = 0, PointName = string.Empty },
            Event(PanelEventKind.PointAlarm) with { Number = 4, At = now.AddMinutes(-5) },
        };

        EventListResult list = EventList.Build(events, EventTypeFilter.All, null, EventRange.Last24Hours, now);

        Assert.Equal(new[] { "Alarm", "All On", "Yesterday", "Restored", "Faulted" }, list.Rows.Select(r => r.IsDay ? r.DayText : r.Label));
        Assert.Equal((4, 4, "4 Events"), (list.Matching, list.Shown, EventList.Summary(list)));

        EventRow alarm = list.Rows[0];
        Assert.Equal(("4:55:00 PM", StatusTone.Alarm, "P4", "Point 4", "A1", "Head Office"), (alarm.TimeText, alarm.Tone, alarm.PointText, alarm.Name, alarm.Area, alarm.Panel));

        // An event about an area has no point number, and is named for the area.
        EventRow armed = list.Rows[1];
        Assert.Equal((string.Empty, "Area 1", StatusTone.Armed), (armed.PointText, armed.Name, armed.Tone));
    }

    [Fact]
    public void An_older_day_is_named_and_a_list_that_starts_on_an_older_day_says_so()
    {
        DateTimeOffset now = T0;
        var events = new[] { Event(PanelEventKind.PointFaulted) with { Number = 1, At = now.AddDays(-3) } };

        EventListResult list = EventList.Build(events, EventTypeFilter.All, null, EventRange.Last7Days, now);

        Assert.Equal("Tuesday, November 10", list.Rows[0].DayText);
        Assert.Equal(2, list.Rows.Count);
        Assert.Equal("1 Event", EventList.Summary(list));
    }

    [Theory]
    [InlineData(EventTypeFilter.All, 22)]
    [InlineData(EventTypeFilter.Alarms, 1)]
    [InlineData(EventTypeFilter.FaultsAndTroubles, 7)]
    [InlineData(EventTypeFilter.Arming, 3)]
    [InlineData(EventTypeFilter.Bypass, 2)]
    [InlineData(EventTypeFilter.PanelConnection, 2)]
    [InlineData(EventTypeFilter.DoorsAndOutputs, 7)]
    public void Each_event_type_choice_shows_its_own_kinds_and_together_they_cover_everything(EventTypeFilter type, int expected)
    {
        PanelEvent[] oneOfEach = Enum.GetValues<PanelEventKind>().Select((k, i) => Event(k) with { Number = i + 1, At = T0.AddMinutes(-i) }).ToArray();

        Assert.Equal(expected, EventList.Build(oneOfEach, type, null, EventRange.Last24Hours, T0).Matching);
        Assert.Equal(Enum.GetValues<EventTypeFilter>().Length, EventList.TypeChoices.Count);
        Assert.Equal(Enum.GetValues<EventRange>().Length, EventList.RangeChoices.Count);
    }

    [Fact]
    public void The_time_range_and_the_panel_narrow_the_list()
    {
        var other = new Guid("99999999-2222-3333-4444-555555555555");
        var events = new[]
        {
            Event(PanelEventKind.PointFaulted) with { Number = 1, At = T0.AddDays(-2) },
            Event(PanelEventKind.PointFaulted) with { Number = 2, At = T0.AddHours(-3) },
            Event(PanelEventKind.PointFaulted) with { Number = 3, At = T0.AddMinutes(-10), PanelId = other, PanelName = "Annex" },
            Event(PanelEventKind.PointFaulted) with { Number = 4, At = T0.AddMinutes(-5) },
        };

        Assert.Equal(new long[] { 4, 3 }, Numbers(EventList.Build(events, EventTypeFilter.All, null, EventRange.LastHour, T0)));
        Assert.Equal(new long[] { 4, 3, 2 }, Numbers(EventList.Build(events, EventTypeFilter.All, null, EventRange.Last24Hours, T0)));
        Assert.Equal(new long[] { 4, 3, 2, 1 }, Numbers(EventList.Build(events, EventTypeFilter.All, null, EventRange.Last7Days, T0)));
        Assert.Equal(new long[] { 3 }, Numbers(EventList.Build(events, EventTypeFilter.All, other, EventRange.Last7Days, T0)));
        Assert.Equal("No Events", EventList.Summary(EventList.Build(events, EventTypeFilter.Alarms, null, EventRange.Last7Days, T0)));

        static long[] Numbers(EventListResult list) => list.Rows.Where(r => !r.IsDay).Select(r => r.Number).ToArray();
    }

    [Fact]
    public void A_very_long_list_is_cut_to_the_newest_and_says_how_many_there_were()
    {
        PanelEvent[] many = Enumerable.Range(1, EventList.MostShown + 50)
            .Select(i => Event(PanelEventKind.PointFaulted) with { Number = i, At = T0.AddMinutes(-400).AddSeconds(i) })
            .ToArray();

        EventListResult list = EventList.Build(many, EventTypeFilter.All, null, EventRange.Last24Hours, T0);

        Assert.Equal((EventList.MostShown + 50, EventList.MostShown), (list.Matching, list.Shown));
        Assert.Equal(EventList.MostShown + 50, list.Rows[0].Number);
        Assert.Equal("350 Events", EventList.Summary(list));
    }

    [Fact]
    public void The_demo_history_agrees_with_what_the_demo_site_shows()
    {
        SiteSnapshot site = DemoSiteFeed.Build(T0);
        IReadOnlyList<PanelEvent> events = DemoEvents.Build(site);

        // Every point in alarm on the site has an alarm in the history, at the time the site says.
        var alarms = site.Panels.SelectMany(p => p.Areas.SelectMany(a => a.Points.Where(pt => pt.Status == PointStatus.Alarm).Select(pt => (p.Id, pt.Number, pt.LastChange)))).ToList();
        Assert.NotEmpty(alarms);
        Assert.All(alarms, a => Assert.Contains(events, e => e.Kind == PanelEventKind.PointAlarm && e.PanelId == a.Id && e.PointNumber == a.Number && e.At == a.LastChange));
        Assert.Equal(events.OrderBy(e => e.At), events);
        Assert.All(events, e => Assert.True(e.At <= T0));
    }

    [Fact]
    public void A_history_made_on_the_spot_starts_with_what_it_is_given_and_adds_what_happens()
    {
        var feed = new SettableFeed(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Normal)))));
        using var events = new LocalEventFeed(feed, new[] { Event(PanelEventKind.AreaDisarmed) with { At = T0.AddHours(-1) } }, () => T0);
        int changes = 0;
        events.Changed += (s, e) => changes++;
        events.Start();

        feed.Set(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Faulted)))));

        Assert.Equal(new[] { PanelEventKind.AreaDisarmed, PanelEventKind.PointFaulted }, events.Events.Select(e => e.Kind));
        Assert.Equal(new long[] { 1, 2 }, events.Events.Select(e => e.Number));
        Assert.Equal(1, changes);
    }

    // ---- Helpers ----

    // ---- Events from before the newest ----

    /// <summary>Twenty-five events, one every five hours, the last of them an hour ago: a little over five days.</summary>
    private static List<PanelEvent> Days(int count = 25) =>
        Enumerable.Range(1, count)
            .Select(n => new PanelEvent(n, T0.AddHours(-1 - 5 * (count - n)), PanelEventKind.PointFaulted, PanelId, "Head Office", 1, "Area 1", 4, "Point 4"))
            .ToList();

    private sealed class Kept : IEventStore, IEventArchive
    {
        private readonly List<PanelEvent> _events;

        public Kept(List<PanelEvent> events) => _events = events;

        public IReadOnlyList<PanelEvent> LoadRecent(int max) => _events.Skip(Math.Max(0, _events.Count - max)).ToList();

        public void Append(IReadOnlyList<PanelEvent> events) => _events.AddRange(events);

        public IReadOnlyList<PanelEvent> Load(DateTimeOffset from, DateTimeOffset to) => _events.Where(e => e.At >= from && e.At <= to).ToList();
    }

    private static EventLinkServer ServerOver(Kept kept, Wire wire, int inMemory = 5)
    {
        var server = new EventLinkServer(new SettableFeed(Site()), new EventHistory(kept, inMemory), wire.Server, () => T0, archive: kept) { Inline = true };
        server.Start();
        return server;
    }

    [Fact]
    public void A_client_gets_the_newest_events_first_and_then_what_came_before_a_page_at_a_time()
    {
        var wire = new Wire();
        using EventLinkServer server = ServerOver(new Kept(Days()), wire);
        using var client = new RemoteEventFeed(wire.Client, keep: 100, clock: () => T0, page: 10);
        int changes = 0;
        client.Changed += (s, e) => changes++;

        client.Start(false);
        Assert.Equal(new long[] { 21, 22, 23, 24, 25 }, client.Events.Select(e => e.Number));
        Assert.Equal("Fetching Older Events", client.Note);

        client.Check();
        Assert.Equal(Enumerable.Range(11, 15).Select(n => (long)n), client.Events.Select(e => e.Number));
        Assert.True(client.IsFetchingOlder);

        client.Check();
        Assert.Equal(Enumerable.Range(1, 25).Select(n => (long)n), client.Events.Select(e => e.Number));

        // The server said nothing came before those, so the week is whole and nothing is said about it.
        Assert.Equal((false, false, string.Empty), (client.IsFetchingOlder, client.IsCutShort, client.Note));
        Assert.Equal(3, changes);

        // And nothing more is asked for after that.
        int sent = wire.Client.Sent.Count;
        client.Check();
        Assert.Equal(sent, wire.Client.Sent.Count);
    }

    [Fact]
    public void Older_events_are_fetched_only_as_far_back_as_the_events_page_looks()
    {
        var wire = new Wire();
        using EventLinkServer server = ServerOver(new Kept(Days(60)), wire);     // twelve days of them
        using var client = new RemoteEventFeed(wire.Client, keep: 100, clock: () => T0, page: 50);

        client.Start(false);
        for (int i = 0; i < 4; i++) client.Check();

        Assert.All(client.Events, e => Assert.True(e.At >= T0.AddDays(-7)));
        Assert.Equal(T0.AddHours(-1 - 5 * 33), client.Events[0].At);              // the oldest inside the week
        Assert.Equal(34, client.Events.Count);
        Assert.Equal(string.Empty, client.Note);
    }

    [Fact]
    public void A_week_with_more_events_than_are_kept_is_cut_short_and_says_so()
    {
        var wire = new Wire();
        using EventLinkServer server = ServerOver(new Kept(Days()), wire);
        using var client = new RemoteEventFeed(wire.Client, keep: 12, clock: () => T0, page: 10);

        client.Start(false);
        for (int i = 0; i < 4; i++) client.Check();

        // The newest twelve: the five it began with and the seven that join on to them.
        Assert.Equal(Enumerable.Range(14, 12).Select(n => (long)n), client.Events.Select(e => e.Number));
        Assert.Equal((false, true, "Only the Newest 12 Are Held Here"), (client.IsFetchingOlder, client.IsCutShort, client.Note));
    }

    [Fact]
    public void A_server_that_keeps_no_files_has_nothing_older_to_give()
    {
        var wire = new Wire();
        var feed = new SettableFeed(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Normal)))));
        using var server = new EventLinkServer(feed, new EventHistory(), wire.Server, () => T0) { Inline = true };
        server.Start();
        feed.Set(Site(Online(Area(1, ArmState.Disarmed, Point(4, PointStatus.Faulted)))));
        using var client = new RemoteEventFeed(wire.Client, clock: () => T0);

        client.Start(false);
        client.Check();

        Assert.Single(client.Events);
        Assert.Equal((false, string.Empty), (client.IsFetchingOlder, client.Note));
    }

    [Fact]
    public void An_answer_about_older_events_that_no_longer_fits_is_left_alone()
    {
        var wire = new Wire();
        using EventLinkServer server = ServerOver(new Kept(Days()), wire);
        using var client = new RemoteEventFeed(wire.Client, keep: 100, clock: () => T0, page: 10);
        client.Start(false);

        // A page that says it comes before event 9, when the oldest held is 21.
        wire.Server.Send(LinkIds.OlderEvents, LinkJson.WriteOlderEvents(9, false, Days().Take(8).ToList()));

        Assert.Equal(new long[] { 21, 22, 23, 24, 25 }, client.Events.Select(e => e.Number));
        Assert.True(client.IsFetchingOlder);
    }

    [Fact]
    public void A_request_for_older_events_and_its_answer_survive_being_sent()
    {
        LinkJson.ReadOlderEventsRequest(LinkJson.WriteOlderEventsRequest(812, T0.AddDays(-7), 1_000_000), out long before, out DateTimeOffset? from, out int max);
        Assert.Equal((812L, T0.AddDays(-7), 2000), (before, from, max));

        List<PanelEvent> page = Days(3);
        IReadOnlyList<PanelEvent> back = LinkJson.ReadOlderEvents(LinkJson.WriteOlderEvents(4, true, page), out before, out bool more);
        Assert.Equal((4L, true), (before, more));
        Assert.Equal(page, back);

        Assert.False(LinkIds.OlderEventsRequest.EndsWith("Command", StringComparison.OrdinalIgnoreCase));
        Assert.False(LinkIds.OlderEvents.EndsWith("Command", StringComparison.OrdinalIgnoreCase));
    }

    // ---- A range the operator chooses ----

    [Fact]
    public void A_search_finds_what_lies_between_two_moments_and_hands_back_the_newest()
    {
        List<PanelEvent> all = Days();     // one every five hours, 25 of them, the last an hour ago
        var query = new EventQuery(T0.AddHours(-51), T0.AddHours(-6), EventTypeFilter.All, null, Max: 4);

        EventSearchResult found = EventSearch.Run(all, query);

        // Events 15 to 24 lie in it: ten. The newest four are handed back, oldest first.
        Assert.Equal(10, found.Total);
        Assert.Equal(new long[] { 21, 22, 23, 24 }, found.Events.Select(e => e.Number));
    }

    [Fact]
    public void A_search_keeps_to_the_kind_of_event_and_the_panel_asked_for()
    {
        Guid other = Guid.NewGuid();
        var all = new List<PanelEvent>
        {
            new(1, T0.AddHours(-3), PanelEventKind.PointAlarm, PanelId, "Head Office", 1, "Area 1", 4, "Point 4"),
            new(2, T0.AddHours(-2), PanelEventKind.PointFaulted, PanelId, "Head Office", 1, "Area 1", 4, "Point 4"),
            new(3, T0.AddHours(-1), PanelEventKind.PointAlarm, other, "Annex", 1, "Area 1", 2, "Point 2"),
        };

        Assert.Equal(new long[] { 1, 3 }, EventSearch.Run(all, new EventQuery(T0.AddDays(-1), T0, EventTypeFilter.Alarms, null)).Events.Select(e => e.Number));
        Assert.Equal(new long[] { 3 }, EventSearch.Run(all, new EventQuery(T0.AddDays(-1), T0, EventTypeFilter.Alarms, other)).Events.Select(e => e.Number));
        Assert.Equal(0, EventSearch.Run(all, new EventQuery(T0.AddDays(-9), T0.AddDays(-8), EventTypeFilter.All, null)).Total);
    }

    [Fact]
    public void What_a_search_found_is_listed_with_its_days_and_the_count_of_all_that_matched()
    {
        List<PanelEvent> newest = Days().Skip(21).ToList();

        EventListResult result = EventList.Build(newest, EventTypeFilter.All, null, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, T0, matching: 180);

        Assert.Equal((180, 4), (result.Matching, result.Shown));
        Assert.Equal("180 Events", EventList.Summary(result));
        Assert.Contains("Custom Range", EventList.RangeChoices);
        Assert.Equal(3, (int)EventRange.Custom);
    }

    [Theory]
    [InlineData("8", 8, 0)]
    [InlineData("8:30", 8, 30)]
    [InlineData("8:30 pm", 20, 30)]
    [InlineData("8:30PM", 20, 30)]
    [InlineData("8p", 20, 0)]
    [InlineData("12 am", 0, 0)]
    [InlineData("12:15 p.m.", 12, 15)]
    [InlineData("0830", 8, 30)]
    [InlineData("830", 8, 30)]
    [InlineData("20:30", 20, 30)]
    [InlineData(" 23:59 ", 23, 59)]
    [InlineData("0", 0, 0)]
    public void A_time_of_day_is_read_the_ways_people_type_it(string typed, int hour, int minute)
    {
        Assert.True(TimeOfDay.TryParse(typed, out TimeSpan time));
        Assert.Equal(new TimeSpan(hour, minute, 0), time);
    }

    [Theory]
    [InlineData("")]
    [InlineData("25")]
    [InlineData("8:75")]
    [InlineData("13 pm")]
    [InlineData("0 am")]
    [InlineData("8:3")]
    [InlineData("noon")]
    [InlineData("8:30:15")]
    [InlineData("pm")]
    public void What_is_not_a_time_of_day_is_not_guessed_at(string typed)
    {
        Assert.False(TimeOfDay.TryParse(typed, out _));
    }

    [Fact]
    public void A_time_of_day_is_shown_back_the_way_the_page_shows_times()
    {
        Assert.Equal("8:30 AM", TimeOfDay.Format(new TimeSpan(8, 30, 0)));
        Assert.Equal("12:00 AM", TimeOfDay.Format(TimeSpan.Zero));
        Assert.Equal("11:59 PM", TimeOfDay.Format(new TimeSpan(23, 59, 0)));
    }

    [Fact]
    public async Task A_client_searches_the_whole_kept_history_on_the_event_server()
    {
        var wire = new Wire();
        using EventLinkServer server = ServerOver(new Kept(Days(60)), wire);      // twelve days; only five events in memory
        using var client = new RemoteEventSearch(wire.Client);

        EventSearchResult found = await client.SearchAsync(new EventQuery(T0.AddDays(-11), T0.AddDays(-9), EventTypeFilter.All, null, Max: 3), CancellationToken.None);

        // Further back than a client ever holds, and still found.
        Assert.Equal(10, found.Total);
        Assert.Equal(3, found.Events.Count);
        Assert.All(found.Events, e => Assert.InRange(e.At, T0.AddDays(-11), T0.AddDays(-9)));
    }

    [Fact]
    public async Task A_search_that_cannot_be_answered_says_so_in_words()
    {
        var wire = new Wire();
        using var client = new RemoteEventSearch(wire.Client, TimeSpan.FromMilliseconds(60));

        var silent = await Assert.ThrowsAsync<InvalidOperationException>(() => client.SearchAsync(new EventQuery(T0.AddDays(-1), T0, EventTypeFilter.All, null), CancellationToken.None));
        Assert.Equal("The Event Server did not answer.", silent.Message);

        wire.Server.Received += (s, m) => wire.Server.Send(LinkIds.EventSearchReply, LinkJson.WriteEventSearchReply(
            XpIntrusion.Core.Text.Json.Parse(m.Text)["requestId"].Text!, null, "The Event Server could not look through its history. Its log says why."));
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => client.SearchAsync(new EventQuery(T0.AddDays(-1), T0, EventTypeFilter.All, null), CancellationToken.None));
        Assert.Equal("The Event Server could not look through its history. Its log says why.", failed.Message);
    }

    [Fact]
    public void A_search_and_what_it_found_survive_being_sent()
    {
        var query = new EventQuery(T0.AddDays(-30), T0.AddDays(-2), EventTypeFilter.Arming, PanelId, 250);
        Assert.Equal(query, LinkJson.ReadEventSearchRequest(LinkJson.WriteEventSearchRequest("r1", query), out string id));
        Assert.Equal("r1", id);
        Assert.Null(LinkJson.ReadEventSearchRequest(LinkJson.WriteEventSearchRequest("r2", query with { PanelId = null }), out _).PanelId);

        var found = new EventSearchResult(180, Days(3));
        EventSearchResult? back = LinkJson.ReadEventSearchReply(LinkJson.WriteEventSearchReply("r1", found, string.Empty), out id, out string problem);
        Assert.Equal(("r1", string.Empty, 180), (id, problem, back!.Total));
        Assert.Equal(found.Events, back.Events);

        // A kind of event this version does not know to filter by is refused, not answered with everything.
        Assert.Throws<FormatException>(() => LinkJson.ReadEventSearchRequest(LinkJson.WriteEventSearchRequest("r3", query).Replace("Arming", "Weather"), out _));
        Assert.False(LinkIds.EventSearchRequest.EndsWith("Command", StringComparison.OrdinalIgnoreCase));
    }

    private static string NewFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "xpintrusion-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static PanelEvent Event(PanelEventKind kind) => new(0, T0, kind, PanelId, "Head Office", 1, "Area 1", 4, "Point 4");

    private static SiteSnapshot Site(params PanelState[] panels) => new(panels, T0, false);

    private static PanelState Online(params AreaState[] areas) => Panel(ConnectionState.Online, areas);

    private static PanelState Panel(ConnectionState connection, params AreaState[] areas) =>
        new(PanelId, "Head Office", PanelModel.B9512G, connection, areas);

    private static AreaState Area(int number, ArmState arm, params PointState[] points) =>
        new(number, "Area " + number, arm, points.Length, points, null);

    private static PointState Point(int number, PointStatus status) => new(number, "Point " + number, PointKind.DoorContact, status, null);

    private sealed class SettableFeed : ISiteFeed
    {
        public SettableFeed(SiteSnapshot start)
        {
            Current = start;
        }

        public SiteSnapshot Current { get; private set; }

        public event EventHandler<SiteSnapshot>? Changed;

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

    private sealed class BrokenStore : IEventStore
    {
        public IReadOnlyList<PanelEvent> LoadRecent(int max) => throw new IOException("The disk is not there.");

        public void Append(IReadOnlyList<PanelEvent> events) => throw new IOException("The disk is not there.");
    }

    /// <summary>One server and one client joined in memory. Delivery happens at once, on the sender's thread.</summary>
    private sealed class Wire
    {
        public Wire()
        {
            Server = new End(this);
            Client = new End(this);
        }

        public End Server { get; }

        public End Client { get; }

        /// <summary>While true, nothing gets through in either direction.</summary>
        public bool Down { get; set; }

        public sealed class End : IMessageChannel
        {
            private readonly Wire _wire;

            public End(Wire wire)
            {
                _wire = wire;
            }

            public event EventHandler<LinkMessage>? Received;

            public List<string> Sent { get; } = new();

            public void Send(string id, string text, object? to = null)
            {
                Sent.Add(id);
                if (_wire.Down) return;
                End other = ReferenceEquals(this, _wire.Server) ? _wire.Client : _wire.Server;
                other.Received?.Invoke(other, new LinkMessage(id, text, this));
            }
        }
    }
}
