using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using XpIntrusion.Drivers.Bosch;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// The name that comes after the event. A panel writes who armed an area into its log only when the
/// exit delay has run out, a minute or so after the area was reported armed and the event recorded.
/// These follow that name from the panel's log to the event that is already on file, and on to every
/// client's screen.
/// </summary>
public class LateNamesTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateTimeOffset T0 = new(2026, 11, 18, 22, 0, 0, TimeSpan.FromHours(-5));
    private static readonly Guid PanelId = new("11111111-2222-3333-4444-555555555555");

    // ---- The panel: who armed an area, read from its log when the exit delay ends ----

    private static Mode2Response Data(params byte[] bytes) => new(Mode2ResponseKind.Data, bytes, 0);

    private sealed class Transport : IMode2Transport
    {
        private readonly Func<byte, byte[], Mode2Response> _answer;

        public Transport(Func<byte, byte[], Mode2Response> answer) => _answer = answer;

        public List<byte> Sent { get; } = new();

        public Task<Mode2Response> SendAsync(byte command, byte[] data, CancellationToken cancellationToken)
        {
            Sent.Add(command);
            return Task.FromResult(_answer(command, data));
        }

        public void Dispose()
        {
        }
    }

    /// <summary>A panel with areas 1 and 2 and a point in each, that keeps a log the way a panel does.</summary>
    private sealed class LogPanel
    {
        private const int First = 500;
        private readonly List<byte[]> _lines = new();

        /// <summary>How the panel reports each area. 4 is disarmed, 7 all on with the exit delay running, 1 all on, 8 and 3 the same for part on.</summary>
        public Dictionary<int, byte> Arm { get; } = new() { [1] = 0x04, [2] = 0x04 };

        /// <summary>Run once after the panel has answered a question about its log: for a line that is written a moment later.</summary>
        public Action? AfterLogRead { get; set; }

        public Transport Transport { get; }

        public PanelLayout Layout { get; } = new(
            new[] { 1, 2 },
            new Dictionary<int, string> { [1] = "Office", [2] = "Warehouse" },
            new Dictionary<int, IReadOnlyList<int>> { [1] = new[] { 11 }, [2] = new[] { 21 } },
            new Dictionary<int, string> { [11] = "Front Door", [21] = "Dock Door" });

        public LogPanel()
        {
            // From before this connection.
            Write(67, 2, 9);
            Transport = new Transport((command, data) =>
            {
                switch (command)
                {
                    case 0x26: return Data(0x00, 0x01, Arm[1], 0x00, 0x02, Arm[2]);
                    case 0x28: return Data(0x00);
                    case 0x59:
                        var points = new List<byte>();
                        for (int i = 1; i + 1 < data.Length; i += 2)
                        {
                            int number = (data[i] << 8) | data[i + 1];
                            points.AddRange(new byte[] { data[i], data[i + 1], 0x03, (byte)(number < 20 ? 0 : 1), 0x05, 0x00 });
                        }

                        return Data(points.ToArray());
                    case 0x63:
                        long from = ((long)data[1] << 24) | ((long)data[2] << 16) | ((long)data[3] << 8) | data[4];
                        long next = First + _lines.Count;
                        long start = Math.Min(Math.Max(from, First), next);
                        List<byte[]> page = from >= next ? new List<byte[]>() : _lines.Skip((int)(start - First)).Take(Math.Min((int)data[0], 7)).ToList();
                        var reply = new List<byte> { (byte)page.Count, (byte)(start >> 24), (byte)(start >> 16), (byte)(start >> 8), (byte)start };
                        foreach (byte[] line in page) reply.AddRange(line);

                        Action? after = AfterLogRead;
                        AfterLogRead = null;
                        after?.Invoke();
                        return Data(reply.ToArray());
                    default: return new Mode2Response(Mode2ResponseKind.Nak, Array.Empty<byte>(), 0x03);
                }
            });
        }

        /// <param name="area">Counted from 1, as people count. The log itself counts from zero.</param>
        public void Write(int what, int area, int user)
        {
            var line = new byte[32];
            line[0] = (byte)(what >> 8);
            line[1] = (byte)what;
            line[3] = (byte)(area - 1);
            line[6] = (byte)(user >> 8);
            line[7] = (byte)user;
            _lines.Add(line);
        }

        public int LogRequests => Transport.Sent.Count(c => c == 0x63);
    }

    private static async Task<(LogPanel Panel, BoschPanelSession Session)> SignedInAsync()
    {
        var names = new Dictionary<int, string> { [1] = "Ana", [3] = "Sam" };
        var panel = new LogPanel();
        var session = new BoschPanelSession(new Mode2Client(panel.Transport), panel.Layout, new ChangeTracker(), null,
            number => names.TryGetValue(number, out string? name) ? name : null) { LogRetryDelay = TimeSpan.Zero };
        await session.RefreshAsync(T0, None);
        return (panel, session);
    }

    /// <summary>The panel changes how it reports an area and announces it, as a real one does.</summary>
    private static Task<bool> AnnounceAsync(LogPanel panel, BoschPanelSession session, int area, byte code, int seconds)
    {
        panel.Arm[area] = code;
        return session.ApplyAsync(new[] { new byte[] { 0x04, 0x01, 0x00, (byte)area, code } }, T0.AddSeconds(seconds), None);
    }

    private static (ArmState, string) Stands(BoschPanelSession session, int area) => (session.Areas[area - 1].ArmState, session.Areas[area - 1].ChangedBy);

    [Fact]
    public async Task An_area_armed_with_an_exit_delay_is_named_when_the_delay_runs_out_and_the_panel_writes_who()
    {
        var (panel, session) = await SignedInAsync();

        // Armed at a keypad. The exit delay is running and the log says nothing yet.
        Assert.True(await AnnounceAsync(panel, session, 2, 0x07, 5));
        Assert.Equal((ArmState.AllOn, string.Empty), Stands(session, 2));
        DateTimeOffset armedAt = session.Areas[1].LastChange!.Value;

        // A minute later the delay ends. The panel writes who armed it and reports the area differently, still all on.
        panel.Write(67, 2, 3);
        bool changed = await AnnounceAsync(panel, session, 2, 0x01, 65);

        Assert.True(changed);
        Assert.Equal((ArmState.AllOn, "Sam"), Stands(session, 2));
        Assert.Equal(armedAt, session.Areas[1].LastChange);
        Assert.Equal(string.Empty, session.Areas[0].ChangedBy);
    }

    [Fact]
    public async Task A_panel_that_does_not_announce_the_end_of_the_delay_is_caught_up_with_at_the_next_full_read()
    {
        var (panel, session) = await SignedInAsync();
        await AnnounceAsync(panel, session, 2, 0x07, 5);
        await AnnounceAsync(panel, session, 1, 0x08, 6);

        // Both delays run out. One was armed by a user, the other by another system.
        panel.Arm[2] = 0x01;
        panel.Arm[1] = 0x03;
        panel.Write(67, 2, 3);
        panel.Write(123, 1, 5003);
        await session.RefreshAsync(T0.AddSeconds(35), None);

        Assert.Equal((ArmState.AllOn, "Sam"), Stands(session, 2));
        Assert.Equal((ArmState.PartOn, "Automation"), Stands(session, 1));
    }

    [Fact]
    public async Task The_log_is_looked_at_once_more_when_the_delay_has_ended_and_the_line_is_not_there_yet()
    {
        var (panel, session) = await SignedInAsync();
        await AnnounceAsync(panel, session, 2, 0x07, 5);

        // The panel announces the end of the delay a moment before it writes the line.
        session.LogRetryDelay = TimeSpan.FromMilliseconds(1);
        panel.Transport.Sent.Clear();
        panel.AfterLogRead = () => panel.Write(67, 2, 3);
        await AnnounceAsync(panel, session, 2, 0x01, 65);

        Assert.Equal((ArmState.AllOn, "Sam"), Stands(session, 2));
        Assert.True(panel.LogRequests >= 2);

        // Named: an area reported differently again is not a reason to look in the log.
        panel.Transport.Sent.Clear();
        await AnnounceAsync(panel, session, 2, 0x05, 90);
        Assert.Equal(0, panel.LogRequests);
        Assert.Equal((ArmState.AllOn, "Sam"), Stands(session, 2));
    }

    [Fact]
    public async Task A_line_for_an_arming_that_has_since_been_undone_never_names_the_next_arming()
    {
        var (panel, session) = await SignedInAsync();
        await AnnounceAsync(panel, session, 2, 0x07, 5);

        // The delay ran out and the panel wrote who, but before that was read, another user disarmed the area.
        panel.Write(67, 2, 3);
        panel.Write(61, 2, 1);
        await AnnounceAsync(panel, session, 2, 0x04, 62);
        Assert.Equal((ArmState.Disarmed, "Ana"), Stands(session, 2));

        // Two seconds later someone arms it again with a delay. The line about the first arming is still
        // fresh, and it is not about this one.
        await AnnounceAsync(panel, session, 2, 0x07, 64);
        Assert.Equal((ArmState.AllOn, string.Empty), Stands(session, 2));

        // This arming's own line, when its delay ends, is.
        panel.Write(67, 2, 7);
        await AnnounceAsync(panel, session, 2, 0x01, 124);
        Assert.Equal((ArmState.AllOn, "User 7"), Stands(session, 2));
    }

    [Fact]
    public async Task The_same_holds_when_the_log_said_nothing_about_the_disarming_in_between()
    {
        var (panel, session) = await SignedInAsync();
        await AnnounceAsync(panel, session, 2, 0x07, 5);

        panel.Write(67, 2, 3);
        await AnnounceAsync(panel, session, 2, 0x04, 62);
        Assert.Equal((ArmState.Disarmed, string.Empty), Stands(session, 2));

        await AnnounceAsync(panel, session, 2, 0x07, 64);
        Assert.Equal((ArmState.AllOn, string.Empty), Stands(session, 2));
        await session.RefreshAsync(T0.AddSeconds(66), None);
        Assert.Equal((ArmState.AllOn, string.Empty), Stands(session, 2));
    }

    [Fact]
    public async Task Disarming_ends_the_wait_and_so_does_a_line_that_names_nobody()
    {
        var (panel, session) = await SignedInAsync();

        // Armed and disarmed again while the delay ran. A line about arming it that turns up later names nothing.
        await AnnounceAsync(panel, session, 2, 0x07, 5);
        await AnnounceAsync(panel, session, 2, 0x04, 20);
        panel.Write(67, 2, 3);
        await session.RefreshAsync(T0.AddSeconds(50), None);
        Assert.Equal((ArmState.Disarmed, string.Empty), Stands(session, 2));

        // Armed by the clock, which is nobody. That is the answer, and the area stops waiting for another.
        await AnnounceAsync(panel, session, 1, 0x07, 60);
        panel.Write(67, 1, 5001);
        await AnnounceAsync(panel, session, 1, 0x01, 120);
        panel.Write(67, 1, 3);
        await session.RefreshAsync(T0.AddSeconds(150), None);
        Assert.Equal((ArmState.AllOn, string.Empty), Stands(session, 1));
    }

    [Fact]
    public async Task An_area_that_has_waited_longer_than_any_exit_delay_lasts_is_not_named_any_more()
    {
        var (panel, session) = await SignedInAsync();
        await AnnounceAsync(panel, session, 2, 0x07, 5);
        panel.Arm[2] = 0x01;

        // Whatever is written about arming it after that long is about something else.
        panel.Write(67, 2, 3);
        await session.RefreshAsync(T0.AddSeconds(5) + BoschPanelSession.LateNameWindow + TimeSpan.FromSeconds(1), None);
        Assert.Equal((ArmState.AllOn, string.Empty), Stands(session, 2));

        panel.Write(67, 2, 3);
        await session.RefreshAsync(T0.AddMinutes(20), None);
        Assert.Equal((ArmState.AllOn, string.Empty), Stands(session, 2));
    }

    [Fact]
    public async Task An_arming_that_was_named_at_once_is_not_named_again_by_a_later_line()
    {
        var (panel, session) = await SignedInAsync();

        panel.Write(67, 2, 1);
        await AnnounceAsync(panel, session, 2, 0x01, 5);
        Assert.Equal((ArmState.AllOn, "Ana"), Stands(session, 2));

        panel.Write(67, 2, 3);
        await session.RefreshAsync(T0.AddSeconds(35), None);
        Assert.Equal((ArmState.AllOn, "Ana"), Stands(session, 2));
    }

    // ---- From two readings of the site to a name for an event that is already there ----

    private static SiteSnapshot Site(params PanelState[] panels) => new(panels, T0, false);

    private static PanelState Online(params AreaState[] areas) => new(PanelId, "Head Office", PanelModel.B9512G, ConnectionState.Online, areas);

    private static AreaState Area(int number, ArmState arm, string by = "", params PointState[] points) =>
        new(number, number == 2 ? "Warehouse" : "Area " + number, arm, points.Length, points, null, null, by);

    private static PointState Point(int number, PointStatus status, string by = "") => new(number, "Point " + number, PointKind.DoorContact, status, null, by);

    [Fact]
    public void A_name_that_appears_on_something_that_has_not_changed_is_a_name_for_the_event_already_recorded()
    {
        var doors = new[] { new DoorState(1, "Front Entrance", DoorMode.Unlocked, null), new DoorState(2, "Server Room", DoorMode.Locked, null) };
        SiteSnapshot before = Site(Online(Area(1, ArmState.PartOn), Area(2, ArmState.AllOn, "", Point(7, PointStatus.Bypassed), Point(8, PointStatus.Normal))) with { Doors = doors });
        SiteSnapshot after = Site(Online(Area(1, ArmState.PartOn, "Automation"), Area(2, ArmState.AllOn, "Sam", Point(7, PointStatus.Bypassed, "Ana"), Point(8, PointStatus.Normal, "Ana")))
            with { Doors = new[] { doors[0] with { ChangedBy = "Ana" }, doors[1] } });

        IReadOnlyList<EventNaming> names = EventDeriver.Names(before, after);

        // A point at rest got there by being restored or unbypassed, which is not known, so point 8 is left.
        Assert.Equal(new[]
        {
            new EventNaming(PanelId, PanelEventKind.AreaPartOn, 1, 0, "Automation"),
            new EventNaming(PanelId, PanelEventKind.AreaAllOn, 2, 0, "Sam"),
            new EventNaming(PanelId, PanelEventKind.PointBypassed, 2, 7, "Ana"),
            new EventNaming(PanelId, PanelEventKind.DoorUnlocked, 0, 1, "Ana"),
        }, names);

        // It is not something that happened: there is no event for it.
        Assert.Empty(EventDeriver.Between(before, after, T0));
    }

    [Fact]
    public void A_change_that_comes_with_its_name_is_an_event_and_other_changes_of_name_are_nothing()
    {
        SiteSnapshot armed = Site(Online(Area(2, ArmState.AllOn)));

        // Disarmed, and the panel said by whom at once: an event with the name on it, and no naming.
        SiteSnapshot disarmed = Site(Online(Area(2, ArmState.Disarmed, "Sam")));
        Assert.Empty(EventDeriver.Names(armed, disarmed));
        Assert.Equal("Sam", Assert.Single(EventDeriver.Between(armed, disarmed, T0)).By);

        // A name that was already there, one that went away, and one that was replaced.
        SiteSnapshot named = Site(Online(Area(2, ArmState.AllOn, "Sam")));
        Assert.Empty(EventDeriver.Names(named, named));
        Assert.Empty(EventDeriver.Names(named, armed));
        Assert.Empty(EventDeriver.Names(named, Site(Online(Area(2, ArmState.AllOn, "Ana")))));

        // A panel that was not online in both readings shows where things stand, not what happened.
        SiteSnapshot offline = Site(Online(Area(2, ArmState.AllOn)) with { Connection = ConnectionState.Offline });
        Assert.Empty(EventDeriver.Names(offline, named));
        Assert.Empty(EventDeriver.Names(armed, Site(Online(Area(2, ArmState.AllOn, "Sam")) with { Connection = ConnectionState.Offline })));
        Assert.Empty(EventDeriver.Names(SiteSnapshot.Empty, named));
    }

    // ---- The history: the event gets its name, and keeps it ----

    private static PanelEvent AreaEvent(PanelEventKind kind, int area, DateTimeOffset at, string by = "") =>
        new(0, at, kind, PanelId, "Head Office", area, area == 2 ? "Warehouse" : "Area " + area, 0, string.Empty, by);

    private sealed class Store : IEventStore, IEventAmendments
    {
        public List<PanelEvent> Saved { get; } = new();

        public List<PanelEvent> Amended { get; } = new();

        public IReadOnlyList<PanelEvent> LoadRecent(int max) => Saved.ToList();

        public void Append(IReadOnlyList<PanelEvent> events) => Saved.AddRange(events);

        public void Amend(PanelEvent named) => Amended.Add(named);
    }

    [Fact]
    public void A_late_name_goes_on_the_newest_event_about_that_area_when_that_is_the_change_it_names()
    {
        var store = new Store();
        var history = new EventHistory(store);
        history.Add(new[]
        {
            AreaEvent(PanelEventKind.AreaAllOn, 2, T0.AddHours(-3)),
            AreaEvent(PanelEventKind.AreaDisarmed, 2, T0.AddHours(-2)),
            AreaEvent(PanelEventKind.AreaAllOn, 2, T0),
            AreaEvent(PanelEventKind.AreaAllOn, 3, T0),
            new PanelEvent(0, T0.AddSeconds(10), PanelEventKind.PointFaulted, PanelId, "Head Office", 2, "Warehouse", 21, "Dock Door"),
        });

        PanelEvent? named = history.Name(new EventNaming(PanelId, PanelEventKind.AreaAllOn, 2, 0, " Sam "), T0.AddSeconds(60));

        Assert.Equal((3L, "Sam", PanelEventKind.AreaAllOn), (named!.Number, named.By, named.Kind));
        Assert.Equal(new[] { "", "", "Sam", "", "" }, history.After(0, 10).Select(e => e.By));
        Assert.Equal(named, Assert.Single(store.Amended));

        // It has a name now, and keeps it.
        Assert.Null(history.Name(new EventNaming(PanelId, PanelEventKind.AreaAllOn, 2, 0, "Ana"), T0.AddSeconds(70)));
        Assert.Equal("Sam", history.After(0, 10)[2].By);
        Assert.Single(store.Amended);
    }

    [Fact]
    public void A_late_name_that_fits_no_event_names_nothing()
    {
        var history = new EventHistory();
        history.Add(new[]
        {
            AreaEvent(PanelEventKind.AreaAllOn, 2, T0),
            AreaEvent(PanelEventKind.AreaDisarmed, 2, T0.AddSeconds(20)),
            AreaEvent(PanelEventKind.AreaAllOn, 3, T0),
            AreaEvent(PanelEventKind.AreaPartOn, 4, T0, "Dana"),
        });
        DateTimeOffset now = T0.AddSeconds(60);

        // The area has been disarmed since: the newest thing that happened to it is not what the name is for.
        Assert.Null(history.Name(new EventNaming(PanelId, PanelEventKind.AreaAllOn, 2, 0, "Sam"), now));

        // The wrong way of arming, another panel, an area nothing is known of, and nobody's name.
        Assert.Null(history.Name(new EventNaming(PanelId, PanelEventKind.AreaPartOn, 3, 0, "Sam"), now));
        Assert.Null(history.Name(new EventNaming(Guid.NewGuid(), PanelEventKind.AreaAllOn, 3, 0, "Sam"), now));
        Assert.Null(history.Name(new EventNaming(PanelId, PanelEventKind.AreaAllOn, 9, 0, "Sam"), now));
        Assert.Null(history.Name(new EventNaming(PanelId, PanelEventKind.AreaAllOn, 3, 0, "  "), now));

        // An operator asked for it from XProtect: that name is on it and stays on it.
        Assert.Null(history.Name(new EventNaming(PanelId, PanelEventKind.AreaPartOn, 4, 0, "Automation"), now));
        Assert.Equal("Dana", history.After(0, 10)[3].By);

        // Too long ago to be the exit delay ending.
        Assert.Null(history.Name(new EventNaming(PanelId, PanelEventKind.AreaAllOn, 3, 0, "Sam"), T0 + EventHistory.NameWithin + TimeSpan.FromSeconds(1)));
        Assert.NotNull(history.Name(new EventNaming(PanelId, PanelEventKind.AreaAllOn, 3, 0, "Sam"), T0 + EventHistory.NameWithin));
    }

    [Fact]
    public void A_point_or_a_door_is_named_by_its_own_number_whatever_area_it_is_in()
    {
        var history = new EventHistory();
        history.Add(new[]
        {
            new PanelEvent(0, T0, PanelEventKind.PointBypassed, PanelId, "Head Office", 2, "Warehouse", 7, "Roll-Up Door"),
            new PanelEvent(0, T0, PanelEventKind.DoorUnlocked, PanelId, "Head Office", 0, string.Empty, 7, "Front Entrance"),
            new PanelEvent(0, T0, PanelEventKind.AreaAllOn, PanelId, "Head Office", 7, "Yard", 0, string.Empty),
        });

        // Point 7, door 7 and area 7 are three different things.
        Assert.Equal(2L, history.Name(new EventNaming(PanelId, PanelEventKind.DoorUnlocked, 0, 7, "Ana"), T0.AddSeconds(5))!.Number);
        Assert.Equal(1L, history.Name(new EventNaming(PanelId, PanelEventKind.PointBypassed, 2, 7, "Sam"), T0.AddSeconds(5))!.Number);
        Assert.Equal(new[] { "Sam", "Ana", "" }, history.After(0, 10).Select(e => e.By));
    }

    private static string TempFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "xpintrusion-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public void The_name_is_kept_on_file_and_is_there_after_a_restart_in_the_archive_and_for_a_search()
    {
        string folder = TempFolder();
        try
        {
            var store = new FileEventStore(folder);
            var history = new EventHistory(store);
            history.Add(new[] { AreaEvent(PanelEventKind.AreaDisarmed, 2, T0.AddMinutes(-5), "Dana"), AreaEvent(PanelEventKind.AreaAllOn, 2, T0), AreaEvent(PanelEventKind.AreaAllOn, 3, T0) });

            // Read once before the name comes, the way a report or a search would have.
            Assert.Equal(new[] { "Dana", "", "" }, store.Load(T0.AddHours(-1), T0.AddHours(1)).Select(e => e.By));

            history.Name(new EventNaming(PanelId, PanelEventKind.AreaAllOn, 2, 0, "Sam"), T0.AddSeconds(60));

            // The event's own line is left as it was. The name is a line of its own after it.
            string[] lines = File.ReadAllLines(Directory.GetFiles(folder).Single());
            Assert.Equal(4, lines.Length);
            Assert.DoesNotContain("Sam", lines[1]);
            Assert.Equal("{\"amend\":2,\"by\":\"Sam\"}", lines[3]);
            Assert.False(LinkJson.TryReadEvent(lines[3], out _));

            // The archive, which had read the file before, reads it again and has the name.
            Assert.Equal(new[] { "Dana", "Sam", "" }, store.Load(T0.AddHours(-1), T0.AddHours(1)).Select(e => e.By));
            EventSearchResult found = EventSearch.Run(store.Load(T0.AddHours(-1), T0.AddHours(1)), new EventQuery(T0.AddHours(-1), T0.AddHours(1), EventTypeFilter.Arming, null));
            Assert.Contains(found.Events, e => e.Number == 2 && e.By == "Sam");

            // A restarted Event Server starts with it.
            var restarted = new EventHistory(new FileEventStore(folder));
            Assert.Equal(new[] { "Dana", "Sam", "" }, restarted.After(0, 10).Select(e => e.By));
            Assert.Equal(3, restarted.Last);

            // A naming line never puts a name over one that is there, and one for an event that is not in the file is nothing.
            File.AppendAllLines(Directory.GetFiles(folder).Single(), new[] { LinkJson.WriteEventName(1, "Eve"), LinkJson.WriteEventName(77, "Eve"), "{\"amend\":3}" });
            Assert.Equal(new[] { "Dana", "Sam", "" }, new FileEventStore(folder).LoadRecent(10).Select(e => e.By));
            Assert.Equal(new[] { "Dana", "Sam", "" }, store.Load(T0.AddHours(-1), T0.AddHours(1)).Select(e => e.By));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void The_messages_that_carry_names_read_back_as_written_and_older_messages_carry_none()
    {
        var named = new[] { new NamedEvent(812, "Sam"), new NamedEvent(815, "Automation") };

        Assert.Equal(named, LinkJson.ReadEventsNamed(LinkJson.WriteEventsNamed(named)));

        var message = new EventsMessage(800, 815, new[] { AreaEvent(PanelEventKind.AreaAllOn, 2, T0) with { Number = 815 } }, named);
        EventsMessage read = LinkJson.ReadEvents(LinkJson.Write(message));
        Assert.Equal(named, read.Named);
        Assert.Equal(815L, Assert.Single(read.Events).Number);

        // A message from before names could come late has none, and so has one with nothing named.
        string plain = LinkJson.Write(new EventsMessage(800, 815, Array.Empty<PanelEvent>()));
        Assert.DoesNotContain("named", plain);
        Assert.Empty(LinkJson.ReadEvents(plain).Named);

        // Entries that name nobody, or no event, are dropped.
        Assert.Empty(LinkJson.ReadEventsNamed("{\"named\":[{\"n\":0,\"by\":\"Sam\"},{\"n\":5,\"by\":\" \"},{\"by\":\"Sam\"}]}"));
        Assert.Empty(LinkJson.ReadEventsNamed("{}"));

        Assert.True(LinkJson.TryReadEventName(LinkJson.WriteEventName(812, "Sam"), out long number, out string by));
        Assert.Equal((812L, "Sam"), (number, by));
        Assert.False(LinkJson.TryReadEventName(LinkJson.WriteEvent(AreaEvent(PanelEventKind.AreaAllOn, 2, T0) with { Number = 5, AreaName = "amend" }), out _, out _));
        Assert.False(LinkJson.TryReadEventName("not json \"amend\"", out _, out _));
        Assert.False(LinkJson.TryReadEventName(string.Empty, out _, out _));

        // The message's name is not one XProtect drops.
        Assert.False(LinkIds.EventsNamed.EndsWith("Command", StringComparison.Ordinal));
    }

    // ---- The Event Server and its clients ----

    private sealed class SettableFeed : ISiteFeed
    {
        public SettableFeed(SiteSnapshot start) => Current = start;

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

            public End(Wire wire) => _wire = wire;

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

    [Fact]
    public void A_name_that_comes_late_reaches_the_event_a_client_already_shows_without_a_new_event()
    {
        DateTimeOffset now = T0;
        var feed = new SettableFeed(Site(Online(Area(2, ArmState.Disarmed))));
        var wire = new Wire();
        var store = new Store();
        var history = new EventHistory(store);
        var passedOn = new List<PanelEvent>();
        using var server = new EventLinkServer(feed, history, wire.Server, () => now, named: passedOn.Add);
        server.Start();
        using var client = new RemoteEventFeed(wire.Client, clock: () => now);
        client.Start(false);

        // Armed at a keypad with an exit delay: recorded and shown, and nobody is named.
        feed.Set(Site(Online(Area(2, ArmState.AllOn))));
        Assert.Equal((PanelEventKind.AreaAllOn, ""), (client.Events.Single().Kind, client.Events.Single().By));

        int changes = 0;
        client.Changed += (_, _) => changes++;
        wire.Server.Sent.Clear();

        // A minute later the panel says who.
        now = T0.AddSeconds(60);
        feed.Set(Site(Online(Area(2, ArmState.AllOn, "Sam"))));

        PanelEvent shown = Assert.Single(client.Events);
        Assert.Equal((1L, PanelEventKind.AreaAllOn, "Sam", T0), (shown.Number, shown.Kind, shown.By, shown.At));
        Assert.Equal(1, changes);
        Assert.Equal(new[] { LinkIds.EventsNamed }, wire.Server.Sent);
        Assert.Equal(1L, history.Last);
        Assert.Equal("Sam", Assert.Single(store.Amended).By);
        Assert.Equal((1L, "Sam"), (Assert.Single(passedOn).Number, passedOn[0].By));
        Assert.Equal("Warehouse · By Sam", EventList.Name(shown));

        // Said once. The same reading again is nothing new.
        feed.Set(Site(Online(Area(2, ArmState.AllOn, "Sam"))));
        Assert.Equal(1, changes);
        Assert.Single(passedOn);
    }

    [Fact]
    public void A_client_that_missed_the_news_takes_the_name_from_the_next_answer_and_a_new_client_gets_it_with_the_event()
    {
        DateTimeOffset now = T0;
        var feed = new SettableFeed(Site(Online(Area(2, ArmState.Disarmed))));
        var wire = new Wire();
        var history = new EventHistory();
        using var server = new EventLinkServer(feed, history, wire.Server, () => now);
        server.Start();
        using var client = new RemoteEventFeed(wire.Client, askEvery: TimeSpan.FromSeconds(30), clock: () => now);
        client.Start(false);
        feed.Set(Site(Online(Area(2, ArmState.AllOn))));

        // The link is down for a moment, just when the name comes.
        wire.Down = true;
        now = T0.AddSeconds(60);
        feed.Set(Site(Online(Area(2, ArmState.AllOn, "Sam"))));
        wire.Down = false;
        Assert.Equal(string.Empty, client.Events.Single().By);

        // The next time it asks whether there is anything new, the answer has the name.
        now = T0.AddSeconds(95);
        client.Check();
        Assert.Equal("Sam", client.Events.Single().By);

        // A client that starts afterwards gets the event as it now is.
        var later = new Wire();
        using var second = new EventLinkServer(feed, history, later.Server, () => now);
        second.Start();
        using var fresh = new RemoteEventFeed(later.Client, clock: () => now);
        fresh.Start(false);
        Assert.Equal("Sam", fresh.Events.Single().By);

        // After a while the name is no longer repeated in answers: by then every client has asked many times.
        now = T0.AddSeconds(60) + TimeSpan.FromMinutes(16);
        wire.Client.Sent.Clear();
        string? answer = null;
        wire.Client.Received += (_, m) => answer = m.Text;
        client.Check();
        Assert.NotNull(answer);
        Assert.DoesNotContain("named", answer);
    }

    [Fact]
    public void An_operators_name_on_an_event_is_never_replaced_by_what_the_panel_says_later()
    {
        DateTimeOffset now = T0;
        var feed = new SettableFeed(Site(Online(Area(2, ArmState.Disarmed))));
        var wire = new Wire();
        var ledger = new ActionLedger();
        var passedOn = new List<PanelEvent>();
        using var server = new EventLinkServer(feed, new EventHistory(), wire.Server, () => now, ledger: ledger, named: passedOn.Add);
        server.Start();
        using var client = new RemoteEventFeed(wire.Client, clock: () => now);
        client.Start(false);

        // Dana arms the area from XProtect, with the exit delay.
        ledger.Asked("r1", new PanelRequest(PanelId, PanelAction.AllOnDelay, new[] { 2 }, Array.Empty<int>()), "Dana", T0);
        feed.Set(Site(Online(Area(2, ArmState.AllOn))));
        Assert.Equal("Dana", client.Events.Single().By);

        // When the delay ends the panel's log says an automation system armed it, which is this one.
        wire.Server.Sent.Clear();
        now = T0.AddSeconds(60);
        feed.Set(Site(Online(Area(2, ArmState.AllOn, "Automation"))));

        Assert.Equal("Dana", client.Events.Single().By);
        Assert.Empty(wire.Server.Sent);
        Assert.Empty(passedOn);
    }

    [Fact]
    public async Task From_the_panels_log_to_the_clients_screen_in_one_piece()
    {
        // The driver's session names the area late; the site it publishes carries that; the Event Server
        // puts it on the event; the client's copy of the event shows it.
        SiteSnapshot Reading(IReadOnlyList<AreaState> areas) => new(new[] { new PanelState(PanelId, "Head Office", PanelModel.B9512G, ConnectionState.Online, areas) }, T0, false);

        DateTimeOffset now = T0;
        var (panel, session) = await SignedInAsync();
        var feed = new SettableFeed(Reading(session.Areas));
        var wire = new Wire();
        using var server = new EventLinkServer(feed, new EventHistory(), wire.Server, () => now);
        server.Start();
        using var client = new RemoteEventFeed(wire.Client, clock: () => now);
        client.Start(false);

        await AnnounceAsync(panel, session, 2, 0x07, 5);
        now = T0.AddSeconds(5);
        feed.Set(Reading(session.Areas));
        Assert.Equal((PanelEventKind.AreaAllOn, ""), (client.Events.Single().Kind, client.Events.Single().By));

        panel.Write(67, 2, 3);
        await AnnounceAsync(panel, session, 2, 0x01, 65);
        now = T0.AddSeconds(65);
        feed.Set(Reading(session.Areas));

        Assert.Equal((PanelEventKind.AreaAllOn, "Sam", T0.AddSeconds(5)), (client.Events.Single().Kind, client.Events.Single().By, client.Events.Single().At));
    }
}
