using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Reports;

namespace XpIntrusion.Core.Tests;

public sealed class ReportTests : IDisposable
{
    /// <summary>A Wednesday afternoon. The last seven days are November 12 to 18.</summary>
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 15, 0, 0, TimeSpan.FromHours(-6));
    private static readonly DateTimeOffset Today = new(2026, 11, 18, 0, 0, 0, TimeSpan.FromHours(-6));
    private static readonly Guid Hq = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Annex = new("99999999-2222-3333-4444-555555555555");

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "xpintrusion-reports-" + Guid.NewGuid().ToString("N"));
    private long _number;

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    private static SiteSnapshot Site(bool two = true)
    {
        var panels = new List<PanelState> { new(Hq, "Headquarters", PanelModel.B9512G, ConnectionState.Online, Array.Empty<AreaState>()) };
        if (two) panels.Add(new PanelState(Annex, "Annex", PanelModel.B6512, ConnectionState.Online, Array.Empty<AreaState>()));
        return new SiteSnapshot(panels, Now, false);
    }

    /// <param name="daysAgo">Whole days before today.</param>
    /// <param name="hour">The time of that day, in hours after midnight.</param>
    private PanelEvent E(PanelEventKind kind, int daysAgo, double hour = 12, int point = 0, string pointName = "", int area = 1, Guid? panel = null, string by = "") =>
        new(++_number, Today.AddDays(-daysAgo).AddHours(hour), kind, panel ?? Hq, panel == Annex ? "Annex" : "Headquarters",
            area, area == 0 ? string.Empty : "Area " + area, point, pointName, by);

    private PanelEvent Alarm(int daysAgo, double hour = 2, int point = 14, string name = "Dock Door", int area = 1, Guid? panel = null) =>
        E(PanelEventKind.PointAlarm, daysAgo, hour, point, name, area, panel);

    private static Report Build(ReportKind kind, IReadOnlyList<PanelEvent> events, Guid? panel = null,
        ReportRange range = ReportRange.Last7Days, bool twoPanels = true) =>
        ReportBuilder.Build(new ReportQuery(kind, range, panel), events, Site(twoPanels), Now);

    // ---- The days a report covers ----

    [Fact]
    public void A_report_covers_whole_days_ending_with_today_in_the_readers_own_time()
    {
        Assert.Equal(new DateTimeOffset(2026, 11, 12, 0, 0, 0, TimeSpan.FromHours(-6)), ReportBuilder.From(ReportRange.Last7Days, Now));
        Assert.Equal(new DateTimeOffset(2026, 10, 20, 0, 0, 0, TimeSpan.FromHours(-6)), ReportBuilder.From(ReportRange.Last30Days, Now));
        Assert.Equal(new DateTimeOffset(2026, 11, 5, 0, 0, 0, TimeSpan.FromHours(-6)), ReportBuilder.LoadFrom(ReportRange.Last7Days, Now));

        Report report = Build(ReportKind.AlarmSummary, new[] { Alarm(0), Alarm(6), Alarm(7) });

        Assert.Equal(7, report.Bars.Count);
        Assert.Equal(("Nov 12", "Nov 18"), (report.Bars[0].Label, report.Bars[6].Label));
        Assert.Equal("2", report.Hero);
        Assert.Equal(90, Build(ReportKind.AlarmSummary, Array.Empty<PanelEvent>(), range: ReportRange.Last90Days).Bars.Count);
    }

    [Fact]
    public void A_day_is_the_readers_day_not_the_day_in_universal_time()
    {
        // 23:30 on November 17 where the reader is, which is already November 18 in universal time.
        Report report = Build(ReportKind.AlarmSummary, new[] { Alarm(1, 23.5) });

        Assert.Equal(("Nov 17", 1.0), (report.Bars[5].Label, report.Bars[5].Value));
        Assert.Equal(0, report.Bars[6].Value);
    }

    // ---- Alarms ----

    [Fact]
    public void The_alarm_summary_counts_by_day_and_compares_with_the_days_before()
    {
        var events = new[] { E(PanelEventKind.PointRestored, 14), Alarm(7), Alarm(2), Alarm(2, 3), Alarm(0) };

        Report report = Build(ReportKind.AlarmSummary, events);

        Assert.Equal((ReportKind.AlarmSummary, "Alarm Summary", ReportForm.Columns), (report.Kind, report.Name, report.Form));
        Assert.Equal(("3", "Alarms in the Last 7 Days"), (report.Hero, report.Caption));
        Assert.Equal("2 more than the 7 days before. The busiest day was Nov 16 with 2.", report.Summary);
        Assert.Equal(string.Empty, report.Note);
        Assert.Equal(("Nov 16", 2.0, "2", "Nov 16 · 2 Alarms"), (report.Bars[4].Label, report.Bars[4].Value, report.Bars[4].ValueText, report.Bars[4].Tip));
        Assert.Equal("Nov 18 · 1 Alarm", report.Bars[6].Tip);
    }

    [Fact]
    public void A_young_history_is_said_to_be_young_and_is_not_compared_with_days_it_does_not_have()
    {
        Report report = Build(ReportKind.AlarmSummary, new[] { Alarm(2), Alarm(2, 3) });

        Assert.Equal("The busiest day was Nov 16 with 2.", report.Summary);
        Assert.Equal("The history begins on Nov 16. The days before it are empty.", report.Note);
    }

    [Fact]
    public void With_nothing_recorded_a_report_says_so_and_still_has_its_days()
    {
        Report report = Build(ReportKind.AlarmSummary, Array.Empty<PanelEvent>());

        Assert.Equal(("0", "Alarms in the Last 7 Days", "No alarm was reported.", "Nothing has been recorded yet."), (report.Hero, report.Caption, report.Summary, report.Note));
        Assert.Equal(7, report.Bars.Count);
        Assert.Equal(1, report.Peak);
    }

    [Fact]
    public void Alarms_by_point_puts_the_worst_point_first_and_says_which_panel_when_there_are_several()
    {
        var events = new[]
        {
            Alarm(1), Alarm(2), Alarm(3),
            Alarm(1, point: 14, name: "Rear Door", panel: Annex),
            Alarm(4, point: 20, name: "Yard Gate"),
        };

        Report report = Build(ReportKind.AlarmsByPoint, events);

        Assert.Equal(ReportForm.Bars, report.Form);
        Assert.Equal(("3", "Alarms from P14 - Dock Door · Headquarters", "5 alarms came from 3 points."), (report.Hero, report.Caption, report.Summary));
        Assert.Equal(new[] { "P14 - Dock Door · Headquarters", "P14 - Rear Door · Annex", "P20 - Yard Gate · Headquarters" }, report.Bars.Select(b => b.Label));
        Assert.Equal("3 Alarms · 60 percent of 5", report.Bars[0].Tip);
    }

    [Fact]
    public void A_report_for_one_panel_counts_only_that_panel_and_does_not_name_it_on_every_line()
    {
        var events = new[] { Alarm(1), Alarm(2), Alarm(1, point: 14, name: "Rear Door", panel: Annex) };

        Report report = Build(ReportKind.AlarmsByPoint, events, panel: Annex);

        ReportBar only = Assert.Single(report.Bars);
        Assert.Equal(("P14 - Rear Door", 1.0), (only.Label, only.Value));
        Assert.Equal("1 alarm came from 1 point.", report.Summary);
    }

    [Fact]
    public void More_points_than_there_is_room_for_are_shown_together_as_one_last_bar()
    {
        var events = new List<PanelEvent>();
        for (int point = 1; point <= 11; point++)
        {
            for (int n = 0; n < (point <= 2 ? 3 : 1); n++) events.Add(Alarm(1, 2 + n, point, "Door " + point));
        }

        Report report = Build(ReportKind.AlarmsByPoint, events, twoPanels: false);

        Assert.Equal(9, report.Bars.Count);
        Assert.Equal(("All Other Points", 3.0), (report.Bars[8].Label, report.Bars[8].Value));
        Assert.Equal("15 alarms came from 11 points.", report.Summary);
    }

    [Fact]
    public void Alarms_by_time_of_day_finds_the_three_busiest_hours_in_a_row_round_midnight()
    {
        var events = new[] { Alarm(1, 23.5), Alarm(2, 0.2), Alarm(3, 1.4), Alarm(4, 14) };

        Report report = Build(ReportKind.AlarmsByTimeOfDay, events);

        Assert.Equal(24, report.Bars.Count);
        Assert.Equal(("3", "Alarms between 23:00 and 02:00", "That is 75 percent of the 4 alarms."), (report.Hero, report.Caption, report.Summary));
        Assert.Equal(("23:00", 1.0, "23:00 to 00:00 · 1 Alarm"), (report.Bars[23].Label, report.Bars[23].Value, report.Bars[23].Tip));
        Assert.Equal(0, report.Bars[12].Value);
    }

    // ---- Arming and people ----

    [Fact]
    public void Arming_activity_counts_every_arm_and_disarm()
    {
        var events = new[]
        {
            E(PanelEventKind.AreaAllOn, 1, 18), E(PanelEventKind.AreaAllOn, 2, 18), E(PanelEventKind.AreaPartOn, 3, 22),
            E(PanelEventKind.AreaDisarmed, 1, 7), E(PanelEventKind.AreaDisarmed, 2, 7), E(PanelEventKind.PointFaulted, 1, 9, 3, "Door"),
        };

        Report report = Build(ReportKind.ArmingActivity, events);

        Assert.Equal(("5", "Arm and Disarm Actions in the Last 7 Days", "3 times armed and 2 times disarmed."), (report.Hero, report.Caption, report.Summary));
        Assert.Equal("Nov 17 · 2 Actions", report.Bars[5].Tip);
        Assert.Equal("No area was armed or disarmed.", Build(ReportKind.ArmingActivity, Array.Empty<PanelEvent>()).Summary);
    }

    [Fact]
    public void Bypassed_points_counts_how_often_each_was_bypassed()
    {
        var events = new[]
        {
            E(PanelEventKind.PointBypassed, 1, 8, 15, "Roll-Up Door"), E(PanelEventKind.PointUnbypassed, 1, 17, 15, "Roll-Up Door"),
            E(PanelEventKind.PointBypassed, 2, 8, 15, "Roll-Up Door"), E(PanelEventKind.PointBypassed, 3, 8, 16, "Side Door"),
        };

        Report report = Build(ReportKind.BypassedPoints, events, twoPanels: false);

        Assert.Equal(("2", "Points Bypassed in the Last 7 Days", "P15 - Roll-Up Door was bypassed most often: 2 times."), (report.Hero, report.Caption, report.Summary));
        Assert.Equal(new[] { 2.0, 1.0 }, report.Bars.Select(b => b.Value));
        Assert.Equal(("0", "No point was bypassed."), (Build(ReportKind.BypassedPoints, Array.Empty<PanelEvent>()).Hero, Build(ReportKind.BypassedPoints, Array.Empty<PanelEvent>()).Summary));
    }

    [Fact]
    public void Activity_by_person_names_everyone_an_event_names_and_counts_the_rest_as_one()
    {
        var events = new[]
        {
            E(PanelEventKind.AreaDisarmed, 1, 7, by: "LAB\\alex"), E(PanelEventKind.AreaAllOn, 1, 18, by: "LAB\\alex"),
            E(PanelEventKind.PointBypassed, 2, 8, 15, "Door", by: "LAB\\sam"),
            E(PanelEventKind.AreaDisarmed, 2, 7), E(PanelEventKind.AreaAllOn, 2, 18), E(PanelEventKind.PointUnbypassed, 2, 17, 15, "Door"),
            E(PanelEventKind.PointFaulted, 2, 9, 3, "Door"),
        };

        Report report = Build(ReportKind.ActivityByPerson, events);

        Assert.Equal(("2", "People Who Worked a Panel in the Last 7 Days"), (report.Hero, report.Caption));
        Assert.Equal("LAB\\alex did the most: 2 actions. 3 more were not named: the panel did not say who, or did them by itself.", report.Summary);
        Assert.Equal(new[] { ("LAB\\alex", 2.0), ("LAB\\sam", 1.0), ("Not Named", 3.0) }, report.Bars.Select(b => (b.Label, b.Value)));
        Assert.Equal("Nothing was armed, disarmed, bypassed or switched, and no door was worked.", Build(ReportKind.ActivityByPerson, Array.Empty<PanelEvent>()).Summary);
    }

    // ---- System ----

    [Fact]
    public void Panel_connection_measures_each_outage_and_counts_a_lone_online_for_nothing()
    {
        var events = new[]
        {
            E(PanelEventKind.PointRestored, 14, 12, 3, "Door"),
            E(PanelEventKind.PanelOffline, 3, 13, area: 0), E(PanelEventKind.PanelOnline, 3, 13.5, area: 0),
            E(PanelEventKind.PanelOnline, 2, 9, area: 0),                                   // the Event Server starting
            E(PanelEventKind.PanelOffline, 0, 14, area: 0, panel: Annex),                   // still offline now, an hour later
        };

        Report report = Build(ReportKind.PanelConnection, events);

        Assert.Equal(("99.5%", "Time All Panels Were Connected", "Annex was offline for 60 minutes in all."), (report.Hero, report.Caption, report.Summary));
        Assert.Equal(new[] { ("Annex", 60.0, "60 min"), ("Headquarters", 30.0, "30 min") }, report.Bars.Select(b => (b.Label, b.Value, b.ValueText)));
        Assert.Equal("Annex · 60 Minutes Offline", report.Bars[0].Tip);
        Assert.Equal("Time the Event Server itself was stopped is not counted.", report.Note);
    }

    [Fact]
    public void A_panel_that_never_went_offline_was_connected_all_the_time()
    {
        Report report = Build(ReportKind.PanelConnection, new[] { E(PanelEventKind.PointRestored, 14, 12, 3, "Door") }, twoPanels: false);

        Assert.Equal(("100%", "Time the Panel Was Connected", "The panel did not go offline."), (report.Hero, report.Caption, report.Summary));
        Assert.Equal(("Headquarters", 0.0, "0 min"), (report.Bars[0].Label, report.Bars[0].Value, report.Bars[0].ValueText));
    }

    [Fact]
    public void An_outage_that_began_before_the_days_asked_for_counts_from_their_start()
    {
        var events = new[]
        {
            E(PanelEventKind.PointRestored, 14, 12, 3, "Door"),
            E(PanelEventKind.PanelOffline, 7, 23, area: 0), E(PanelEventKind.PanelOnline, 6, 3, area: 0),   // 23:00 on the 11th to 03:00 on the 12th
        };

        Report report = Build(ReportKind.PanelConnection, events, twoPanels: false);

        Assert.Equal((180.0, "3 h 00 min"), (report.Bars[0].Value, report.Bars[0].ValueText));
    }

    [Fact]
    public void Troubles_count_by_day_and_name_the_point_behind_most_of_them()
    {
        var events = new[]
        {
            E(PanelEventKind.PointTrouble, 1, 9, 6, "Reception Motion"), E(PanelEventKind.PointTrouble, 3, 9, 6, "Reception Motion"),
            E(PanelEventKind.PointTrouble, 3, 11, 9, "Hall Motion"),
        };

        Report report = Build(ReportKind.Troubles, events, twoPanels: false);

        Assert.Equal(("3", "Troubles in the Last 7 Days", "P6 - Reception Motion caused 2 of them."), (report.Hero, report.Caption, report.Summary));
        Assert.Equal(2, report.Bars[3].Value);
        Assert.Equal("No trouble was reported.", Build(ReportKind.Troubles, Array.Empty<PanelEvent>()).Summary);
    }

    [Fact]
    public void Every_report_in_the_catalog_can_be_made_from_nothing_at_all()
    {
        foreach (ReportCatalog.Entry entry in ReportCatalog.All)
        {
            Report report = ReportBuilder.Build(new ReportQuery(entry.Kind, ReportRange.Last30Days, null), Array.Empty<PanelEvent>(), SiteSnapshot.Empty, Now);

            Assert.Equal((entry.Kind, entry.Name), (report.Kind, report.Name));
            Assert.False(string.IsNullOrWhiteSpace(report.Hero));
            Assert.False(string.IsNullOrWhiteSpace(report.Caption));
            Assert.False(string.IsNullOrWhiteSpace(report.Summary));
        }

        Assert.Equal(12, ReportCatalog.All.Count);
        Assert.Equal(new[] { "Alarms", "Arming", "Doors", "People", "System" }, ReportCatalog.Groups);
    }

    // ---- The scale and the file ----

    [Theory]
    [InlineData(0, 4)]
    [InlineData(3, 4)]
    [InlineData(4, 4)]
    [InlineData(5, 5)]
    [InlineData(7, 10)]
    [InlineData(16, 20)]
    [InlineData(23, 40)]
    [InlineData(45, 50)]
    [InlineData(99, 100)]
    [InlineData(101, 200)]
    [InlineData(354, 400)]
    public void A_column_chart_stands_against_the_first_round_number_above_its_tallest_column(double peak, double top)
    {
        Assert.Equal(top, ReportScale.Top(peak));
    }

    [Fact]
    public void A_report_is_written_as_a_file_a_spreadsheet_opens_safely()
    {
        var report = new Report(ReportKind.AlarmsByPoint, "Alarms by Point", ReportForm.Bars, "3", "Alarms from Point 14 · Dock Door", "5 alarms came from 3 points.", string.Empty,
            "Point", "Alarms", new[]
            {
                new ReportBar("Point 14 · Dock Door, East", 3, "3", string.Empty),
                new ReportBar("=HYPERLINK(\"http://x\")", 1, "1", string.Empty),
            }, Today.AddDays(-6), Now);

        string[] lines = report.ToCsv().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("Alarms by Point,Alarms from Point 14 · Dock Door: 3", lines[0]);
        Assert.Equal("2026-11-12 to 2026-11-18,5 alarms came from 3 points.", lines[1]);
        Assert.Equal("Point,Alarms", lines[2]);
        Assert.Equal("\"Point 14 · Dock Door, East\",3", lines[3]);

        // A name that a spreadsheet would run as a formula is written as plain text.
        Assert.Equal("\"'=HYPERLINK(\"\"http://x\"\")\",1", lines[4]);
    }

    // ---- To the Event Server and back ----

    [Fact]
    public void A_report_and_the_request_for_it_survive_being_sent()
    {
        Report report = Build(ReportKind.PanelConnection, new[] { E(PanelEventKind.PanelOffline, 3, 13, area: 0), E(PanelEventKind.PanelOnline, 3, 13.5, area: 0) });

        Report? back = ReportLinkJson.ReadReply(ReportLinkJson.WriteReply("r1", report, string.Empty), out string id, out string problem);

        Assert.Equal(("r1", string.Empty), (id, problem));
        Assert.Equal(report with { Bars = Array.Empty<ReportBar>() }, back! with { Bars = Array.Empty<ReportBar>() });
        Assert.Equal(report.Bars, back.Bars);

        ReportLinkJson.ReadRequest(ReportLinkJson.WriteRequest("r2", new ReportQuery(ReportKind.Troubles, ReportRange.Last90Days, Annex), Now), out id, out ReportQuery query, out DateTimeOffset? now);
        Assert.Equal(("r2", new ReportQuery(ReportKind.Troubles, ReportRange.Last90Days, Annex), Now), (id, query, now));

        ReportLinkJson.ReadRequest(ReportLinkJson.WriteRequest("r3", new ReportQuery(ReportKind.Troubles, ReportRange.Last7Days, null), Now), out _, out query, out _);
        Assert.Null(query.PanelId);
    }

    [Fact]
    public void A_request_for_a_report_this_version_does_not_have_is_not_guessed_at()
    {
        Assert.Throws<FormatException>(() => ReportLinkJson.ReadRequest("{\"requestId\":\"r1\",\"kind\":\"Horoscope\",\"range\":\"Last7Days\"}", out _, out _, out _));
        Assert.Throws<FormatException>(() => ReportLinkJson.ReadRequest("{\"requestId\":\"r1\",\"kind\":\"3\",\"range\":\"Last7Days\"}", out _, out _, out _));
        Assert.Throws<FormatException>(() => ReportLinkJson.ReadRequest("{\"kind\":\"Troubles\"}", out _, out _, out _));
    }

    [Fact]
    public async Task A_client_asks_the_event_server_and_gets_the_report_for_its_own_days()
    {
        var wire = new Wire();
        var asked = new List<(ReportQuery Query, DateTimeOffset Now)>();
        using var server = new ReportLinkServer((query, now) =>
        {
            asked.Add((query, now));
            return Build(query.Kind, new[] { Alarm(0) });
        }, wire.Server, () => Now.ToOffset(TimeSpan.Zero)) { Inline = true };
        server.Start();
        using var client = new RemoteReports(wire.Client, clock: () => Now.AddMinutes(3));

        Report report = await client.GetAsync(new ReportQuery(ReportKind.AlarmSummary, ReportRange.Last7Days, Hq), CancellationToken.None);

        Assert.Equal(("Alarm Summary", "1"), (report.Name, report.Hero));
        (ReportQuery query, DateTimeOffset now) = Assert.Single(asked);
        Assert.Equal(new ReportQuery(ReportKind.AlarmSummary, ReportRange.Last7Days, Hq), query);

        // The server's own moment, told in the reader's time zone: the days are the reader's days.
        Assert.Equal((Now, TimeSpan.FromHours(-6)), (now, now.Offset));
    }

    [Fact]
    public async Task A_client_whose_clock_is_far_off_gets_the_servers_days()
    {
        var wire = new Wire();
        DateTimeOffset used = default;
        using var server = new ReportLinkServer((query, now) =>
        {
            used = now;
            return Build(query.Kind, Array.Empty<PanelEvent>());
        }, wire.Server, () => Now) { Inline = true };
        server.Start();
        using var client = new RemoteReports(wire.Client, clock: () => Now.AddDays(-40).ToOffset(TimeSpan.FromHours(9)));

        await client.GetAsync(new ReportQuery(ReportKind.Troubles, ReportRange.Last7Days, null), CancellationToken.None);

        Assert.Equal((Now, Now.Offset), (used, used.Offset));
    }

    [Fact]
    public async Task A_report_the_server_cannot_make_is_refused_in_words_and_no_answer_is_said_to_be_none()
    {
        var wire = new Wire();
        var log = new List<string>();
        using var server = new ReportLinkServer((query, now) => throw new IOException("disk"), wire.Server, log: (text, ex) => log.Add(text)) { Inline = true };
        server.Start();
        using var client = new RemoteReports(wire.Client, TimeSpan.FromMilliseconds(80));

        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync(new ReportQuery(ReportKind.Troubles, ReportRange.Last7Days, null), CancellationToken.None));
        Assert.Equal("The Event Server could not make this report. Its log says why.", failed.Message);
        Assert.Contains("Could not make the Troubles report.", log);

        server.Dispose();
        var silent = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync(new ReportQuery(ReportKind.Troubles, ReportRange.Last7Days, null), CancellationToken.None));
        Assert.Equal("The Event Server did not answer.", silent.Message);
    }

    [Fact]
    public void The_report_messages_are_not_named_the_way_xprotect_refuses_to_deliver()
    {
        Assert.False(ReportLinkIds.Request.EndsWith("Command", StringComparison.OrdinalIgnoreCase));
        Assert.False(ReportLinkIds.Reply.EndsWith("Command", StringComparison.OrdinalIgnoreCase));
    }

    // ---- The kept history ----

    [Fact]
    public void The_kept_history_is_read_for_the_days_asked_for_and_again_when_a_day_has_grown()
    {
        var store = new FileEventStore(_folder);
        var history = new EventHistory(store);
        history.Add(new[] { Alarm(40), Alarm(3), Alarm(3, 5), Alarm(1) with { By = "LAB\\alex" } });

        IReadOnlyList<PanelEvent> week = store.Load(Today.AddDays(-6), Now);

        Assert.Equal(3, week.Count);
        Assert.Equal(new[] { 2L, 3L, 4L }, week.Select(e => e.Number));
        Assert.Equal(("Dock Door", "Headquarters", "LAB\\alex"), (week[2].PointName, week[2].PanelName, week[2].By));

        // Something more happens on a day that was already read.
        history.Add(new[] { Alarm(1, 6), Alarm(0, 1) });

        Assert.Equal(5, store.Load(Today.AddDays(-6), Now).Count);
        Assert.Equal(6, store.Load(Today.AddDays(-60), Now).Count);
        Assert.Empty(store.Load(Today.AddDays(-30), Today.AddDays(-20)));
    }

    [Fact]
    public void Reading_the_kept_history_where_nothing_was_ever_kept_gives_nothing()
    {
        Assert.Empty(new FileEventStore(Path.Combine(_folder, "missing")).Load(Today.AddDays(-6), Now));
    }

    // ---- The made-up months behind the demo site ----

    [Fact]
    public void The_made_up_months_are_the_same_every_time_and_all_lie_before_today()
    {
        using var demo = new DemoSiteFeed(() => Now);
        demo.Start();

        IReadOnlyList<PanelEvent> first = DemoHistory.Events(demo.Current, Now);
        IReadOnlyList<PanelEvent> second = DemoHistory.Events(demo.Current, Now.AddHours(3));

        Assert.Equal(first, second);
        Assert.True(first.Count > 1000);
        Assert.All(first, e => Assert.True(e.At < Today && e.At >= Today.AddDays(-90)));
        Assert.Equal(first.OrderBy(e => e.At).Select(e => e.At), first.Select(e => e.At));
        Assert.Contains(first, e => e.Kind == PanelEventKind.PointAlarm);
        Assert.Contains(first, e => e.By.Length > 0);
        Assert.Contains(first, e => e.Kind == PanelEventKind.PanelOffline);
    }

    [Fact]
    public async Task The_made_up_months_give_the_reports_something_to_say()
    {
        using var demo = new DemoSiteFeed(() => Now);
        demo.Start();
        using var events = new LocalEventFeed(demo, DemoHistory.Events(demo.Current, Now).Concat(DemoEvents.Build(demo.Current)).ToList(), () => Now);
        events.Start();

        var reports = new LocalReports(query => ReportBuilder.Build(query, events.Events, demo.Current, Now));
        Report alarms = await reports.GetAsync(new ReportQuery(ReportKind.AlarmSummary, ReportRange.Last90Days, null), CancellationToken.None);
        Assert.NotEqual("0", alarms.Hero);
        Assert.Equal(string.Empty, alarms.Note);
    }

    /// <summary>A server and one client joined in memory. Delivery happens at once, on the sender's thread.</summary>
    private sealed class Wire
    {
        public Wire()
        {
            Server = new End(this, true);
            Client = new End(this, false);
        }

        public End Server { get; }

        public End Client { get; }

        public sealed class End : IMessageChannel
        {
            private readonly Wire _wire;
            private readonly bool _isServer;

            public End(Wire wire, bool isServer)
            {
                _wire = wire;
                _isServer = isServer;
            }

            public event EventHandler<LinkMessage>? Received;

            public void Send(string id, string text, object? to = null)
            {
                End other = _isServer ? _wire.Client : _wire.Server;
                other.Received?.Invoke(other, new LinkMessage(id, text, _isServer ? null : this));
            }
        }
    }
}
