using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Reports;
using Xunit;
using Xunit.Abstractions;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// The history at the size of a large site: searched through its indexes, reported on from its rollups,
/// and the same answers as working through every event. Plus how long it takes, with budgets generous
/// enough to fail only when something goes back to reading everything.
/// </summary>
public sealed class HistoryScaleTests : IDisposable
{
    private static readonly DateTime FirstDay = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "xpintrusion-history-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _output;

    public HistoryScaleTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
            // Left for the system to clear.
        }
    }

    /// <summary>
    /// Writes days of made-up history the way the Event Server does: a few events at a time, and the
    /// name of who armed an area a moment later for some of them. Returns every event as it now stands.
    /// </summary>
    private static List<PanelEvent> Fill(FileEventStore store, int panels, int days, DateTimeOffset? until = null, int batch = 50)
    {
        IReadOnlyList<SyntheticHistory.Panel> made = SyntheticHistory.Panels(panels);
        var all = new List<PanelEvent>();
        long last = 0;
        for (int d = 0; d < days; d++)
        {
            List<PanelEvent> day = SyntheticHistory.Day(made, FirstDay.AddDays(d), seed: d + 1);
            if (until != null) day.RemoveAll(e => e.At > until.Value);

            // Every seventh arming is named only afterwards, as a panel does once the exit delay has run out.
            var late = new List<int>();
            for (int i = 0; i < day.Count; i++)
            {
                bool arming = day[i].Kind == PanelEventKind.AreaAllOn || day[i].Kind == PanelEventKind.AreaPartOn || day[i].Kind == PanelEventKind.AreaDisarmed;
                if (arming && i % 7 == 0)
                {
                    day[i] = day[i] with { By = string.Empty };
                    late.Add(i);
                }
            }

            List<PanelEvent> numbered = SyntheticHistory.Numbered(day, ref last);
            for (int i = 0; i < numbered.Count; i += batch) store.Append(numbered.GetRange(i, Math.Min(batch, numbered.Count - i)));
            foreach (int i in late)
            {
                numbered[i] = numbered[i] with { By = i % 2 == 0 ? "Late User" : "late user" };
                store.Amend(numbered[i]);
            }

            // A second name for an event that has one changes nothing.
            if (late.Count > 0) store.Amend(numbered[late[0]] with { By = "Someone Else" });
            all.AddRange(numbered);
        }

        return all;
    }

    private static string Text(IEnumerable<PanelEvent> events) => string.Join("\n", events.Select(LinkJson.WriteEvent));

    private static void SameSearch(IReadOnlyList<PanelEvent> all, IEventIndex index, EventQuery query)
    {
        EventSearchResult expected = EventSearch.Run(all, query);
        EventSearchResult actual = index.Search(query);
        Assert.Equal(expected.Total, actual.Total);
        Assert.Equal(Text(expected.Events), Text(actual.Events));
    }

    private static IEnumerable<EventQuery> Queries(IReadOnlyList<PanelEvent> all)
    {
        DateTimeOffset start = new DateTimeOffset(FirstDay, TimeSpan.Zero), end = all.Max(e => e.At);
        Guid panel = all[all.Count / 2].PanelId;
        yield return new EventQuery(start, end, EventTypeFilter.All, null);
        yield return new EventQuery(start, end, EventTypeFilter.Alarms, panel);
        yield return new EventQuery(start, end, EventTypeFilter.Arming, null, Find: "User 1");
        yield return new EventQuery(start, end, EventTypeFilter.All, null, Find: "kitchen window");
        yield return new EventQuery(start, end, EventTypeFilter.All, panel, Find: "12");
        yield return new EventQuery(start, end, EventTypeFilter.All, null, Find: "late");
        yield return new EventQuery(start, end, EventTypeFilter.All, null, Find: "bypassed");
        yield return new EventQuery(start, end, EventTypeFilter.All, null, Find: "Panel 002 Door", Max: 40);
        yield return new EventQuery(start.AddDays(1).AddHours(6), start.AddDays(2).AddHours(3), EventTypeFilter.DoorsAndOutputs, null, Max: 25);
        yield return new EventQuery(start, end, EventTypeFilter.All, Guid.NewGuid());
        yield return new EventQuery(start, end, EventTypeFilter.All, null, Find: "nothing-is-called-this");
    }

    [Fact]
    public void A_search_through_the_indexes_is_the_search_through_every_event()
    {
        DateTimeOffset now = new DateTimeOffset(FirstDay.AddDays(4), TimeSpan.Zero);
        List<PanelEvent> all;
        using (var store = new FileEventStore(_folder, utcNow: () => now.UtcDateTime))
        {
            all = Fill(store, 4, 4);
            foreach (EventQuery query in Queries(all)) SameSearch(all, store, query);
        }

        // After a restart, from the files alone.
        using (var restarted = new FileEventStore(_folder, utcNow: () => now.UtcDateTime))
        {
            foreach (EventQuery query in Queries(all)) SameSearch(all, restarted, query);
        }
    }

    [Fact]
    public void The_newest_events_older_pages_and_a_stretch_are_read_through_the_indexes()
    {
        DateTimeOffset now = new DateTimeOffset(FirstDay.AddDays(3), TimeSpan.Zero);
        using var store = new FileEventStore(_folder, utcNow: () => now.UtcDateTime);
        List<PanelEvent> all = Fill(store, 3, 3);
        List<PanelEvent> byNumber = all.OrderBy(e => e.Number).ToList();

        Assert.Equal(Text(byNumber.Skip(byNumber.Count - 100)), Text(store.LoadRecent(100)));

        long before = byNumber[byNumber.Count / 2].Number;
        DateTimeOffset from = new DateTimeOffset(FirstDay.AddDays(1), TimeSpan.Zero);
        List<PanelEvent> older = byNumber.Where(e => e.Number < before && e.At >= from).ToList();
        Assert.Equal(Text(older.Skip(older.Count - 50)), Text(store.Before(before, from, 50)));

        DateTimeOffset a = from.AddHours(5), b = from.AddHours(9);
        Assert.Equal(Text(byNumber.Where(e => e.At >= a && e.At <= b)), Text(store.Load(a, b)));
    }

    [Theory]
    [InlineData(-6)]
    [InlineData(1)]
    public void Every_report_from_the_rollups_is_the_report_from_every_event(int offsetHours)
    {
        // Today and yesterday are still being written; the days before are over and have their rollups.
        DateTimeOffset now = new DateTimeOffset(FirstDay.AddDays(9).AddHours(15), TimeSpan.Zero).ToOffset(TimeSpan.FromHours(offsetHours));
        List<PanelEvent> all;
        using (var store = new FileEventStore(_folder, utcNow: () => now.UtcDateTime))
        {
            all = Fill(store, 3, 10, until: now);
            SameReports(all, store, now);
        }

        // Again from the rollups on disk, and once more with them deleted, so they are made again from the indexes.
        using (var restarted = new FileEventStore(_folder, utcNow: () => now.UtcDateTime))
        {
            SameReports(all, restarted, now);
        }

        foreach (string rollup in Directory.GetFiles(Path.Combine(_folder, "index"), "*.rollup")) File.Delete(rollup);
        using (var rebuilt = new FileEventStore(_folder, utcNow: () => now.UtcDateTime))
        {
            SameReports(all, rebuilt, now);
        }
    }

    private static void SameReports(IReadOnlyList<PanelEvent> all, IEventIndex index, DateTimeOffset now)
    {
        Guid first = all[0].PanelId;
        var sites = new[]
        {
            SiteSnapshot.Empty,
            new SiteSnapshot(new[] { new PanelState(first, "Renamed Panel", PanelModel.B9512G, ConnectionState.Online, Array.Empty<AreaState>()) }, now, false),
        };

        foreach (ReportKind kind in Enum.GetValues(typeof(ReportKind)))
        {
            foreach (ReportRange range in new[] { ReportRange.Last7Days, ReportRange.Last30Days })
            {
                foreach (Guid? panel in new Guid?[] { null, first })
                {
                    var query = new ReportQuery(kind, range, panel);
                    DateTimeOffset from = ReportBuilder.LoadFrom(range, now);
                    List<PanelEvent> raw = all.Where(e => e.At >= from && e.At <= now).OrderBy(e => e.Number).ToList();
                    IReadOnlyList<PanelEvent> facts = index.ReportFacts(query, now);
                    foreach (SiteSnapshot site in sites)
                    {
                        string expected = ReportLinkJson.WriteReply("r", ReportBuilder.Build(query, raw, site, now), string.Empty);
                        string actual = ReportLinkJson.WriteReply("r", ReportBuilder.Build(query, facts, site, now), string.Empty);
                        Assert.True(expected == actual, kind + " " + range + " " + (panel == null ? "all panels" : "one panel") + ":\n" + expected + "\n" + actual);
                    }
                }
            }
        }
    }

    [Fact]
    public void A_history_with_no_indexes_or_a_damaged_one_is_indexed_again_and_answers_the_same()
    {
        DateTimeOffset now = new DateTimeOffset(FirstDay.AddDays(5), TimeSpan.Zero);
        List<PanelEvent> all;
        using (var store = new FileEventStore(_folder, utcNow: () => now.UtcDateTime))
        {
            all = Fill(store, 2, 3);
        }

        // As an older version left it: day files and nothing else.
        Directory.Delete(Path.Combine(_folder, "index"), true);
        using (var fresh = new FileEventStore(_folder, utcNow: () => now.UtcDateTime))
        {
            Assert.Equal(3, fresh.IndexOldDays());
            foreach (EventQuery query in Queries(all)) SameSearch(all, fresh, query);
        }

        // Power lost while writing: the index and the names cut short, and the day's last line cut in half.
        string day = Path.Combine(_folder, "events-" + FirstDay.AddDays(2).ToString("yyyyMMdd") + ".jsonl");
        string index = Path.Combine(_folder, "index", Path.GetFileNameWithoutExtension(day) + ".idx");
        string names = Path.Combine(_folder, "index", Path.GetFileNameWithoutExtension(day) + ".names");
        using (var f = new FileStream(index, FileMode.Open)) f.SetLength(f.Length - 30);
        using (var f = new FileStream(names, FileMode.Open)) f.SetLength(f.Length - 3);
        byte[] bytes = File.ReadAllBytes(day);
        int lastLine = Array.LastIndexOf(bytes, (byte)'\n', bytes.Length - 2) + 1;
        string cut = Encoding.UTF8.GetString(bytes, lastLine, bytes.Length - lastLine);
        File.WriteAllBytes(day, bytes.Take(lastLine + 20).ToArray());

        // The line cut in half is lost; nothing else is. It is the day's last: a second name for an event that had one, which changed nothing.
        List<PanelEvent> left = all.ToList();
        Assert.True(LinkJson.TryReadEventName(cut.TrimEnd('\n', '\r'), out _, out string second));
        Assert.Equal("Someone Else", second);

        using (var repaired = new FileEventStore(_folder, utcNow: () => now.UtcDateTime))
        {
            foreach (EventQuery query in Queries(left)) SameSearch(left, repaired, query);

            // And it carries on: a new line goes after the broken one, on a line of its own.
            PanelEvent next = left[left.Count - 1] with { Number = left.Max(e => e.Number) + 1 };
            repaired.Append(new[] { next });
            left.Add(next);
            foreach (EventQuery query in Queries(left)) SameSearch(left, repaired, query);
        }
    }

    [Fact]
    public void Days_written_by_the_version_before_are_read_as_they_are_and_left_as_they_were()
    {
        // The older version wrote lines with Windows line ends, one append at a time, and names as lines of their own.
        IReadOnlyList<SyntheticHistory.Panel> made = SyntheticHistory.Panels(2);
        long last = 0;
        List<PanelEvent> day = SyntheticHistory.Numbered(SyntheticHistory.Day(made, FirstDay, seed: 3), ref last);
        int unnamed = day.FindIndex(e => e.Kind == PanelEventKind.AreaAllOn);
        day[unnamed] = day[unnamed] with { By = string.Empty };
        string file = Path.Combine(_folder, "events-" + FirstDay.ToString("yyyyMMdd") + ".jsonl");
        File.WriteAllText(file, string.Join("\r\n", day.Select(LinkJson.WriteEvent)) + "\r\n" + LinkJson.WriteEventName(day[unnamed].Number, "Robin") + "\r\n", new UTF8Encoding(false));
        byte[] before = File.ReadAllBytes(file);
        day[unnamed] = day[unnamed] with { By = "Robin" };

        DateTimeOffset now = new DateTimeOffset(FirstDay.AddDays(3), TimeSpan.Zero);
        using (var store = new FileEventStore(_folder, utcNow: () => now.UtcDateTime))
        {
            foreach (EventQuery query in Queries(day)) SameSearch(day, store, query);
            Assert.Equal(Text(day.Skip(day.Count - 10)), Text(store.LoadRecent(10)));
            Assert.Contains(store.Search(new EventQuery(now.AddDays(-5), now, EventTypeFilter.All, null, Find: "Robin")).Events, e => e.Number == day[unnamed].Number);
        }

        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public void A_day_past_the_retention_period_goes_with_its_index_and_rollup()
    {
        DateTime now = FirstDay.AddDays(2);
        using var store = new FileEventStore(_folder, keepDays: 2, utcNow: () => now);
        Fill(store, 1, 3);
        store.ReportFacts(new ReportQuery(ReportKind.AlarmSummary, ReportRange.Last7Days, null), new DateTimeOffset(now, TimeSpan.Zero));
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(_folder, "index"), "events-" + FirstDay.ToString("yyyyMMdd") + ".*"));

        now = now.AddDays(1);
        store.Append(new[] { new PanelEvent(999999, new DateTimeOffset(now, TimeSpan.Zero), PanelEventKind.PanelOnline, Guid.NewGuid(), "P", 0, string.Empty, 0, string.Empty) });

        Assert.Empty(Directory.GetFiles(_folder, "events-" + FirstDay.ToString("yyyyMMdd") + ".*"));
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "index"), "events-" + FirstDay.ToString("yyyyMMdd") + ".*"));
        Assert.NotEmpty(Directory.GetFiles(_folder, "events-" + FirstDay.AddDays(2).ToString("yyyyMMdd") + ".*"));
    }

    [Fact]
    public void A_day_is_left_open_for_late_events_and_its_rollup_follows_them()
    {
        DateTime now = FirstDay.AddDays(1).AddHours(1);
        var panel = Guid.NewGuid();
        PanelEvent Alarm(long n, DateTime at) => new PanelEvent(n, new DateTimeOffset(at, TimeSpan.Zero), PanelEventKind.PointAlarm, panel, "P", 1, "A", 5, "Door");
        var query = new ReportQuery(ReportKind.AlarmSummary, ReportRange.Last7Days, null);
        int Alarms(FileEventStore s) => s.ReportFacts(query, new DateTimeOffset(now, TimeSpan.Zero)).Where(e => e.Kind == PanelEventKind.PointAlarm).Sum(e => e.Weight);

        using var store = new FileEventStore(_folder, utcNow: () => now);
        store.Append(new[] { Alarm(1, FirstDay.AddHours(20)) });
        Assert.Equal(1, Alarms(store));

        // A late event for yesterday, and two days on one that arrives for a day already closed.
        store.Append(new[] { Alarm(2, FirstDay.AddHours(23)) });
        Assert.Equal(2, Alarms(store));
        now = now.AddDays(2);
        store.Append(new[] { Alarm(3, now) });
        Assert.Equal(3, Alarms(store));
        store.Append(new[] { Alarm(4, FirstDay.AddHours(22)) });
        Assert.Equal(4, Alarms(store));
        Assert.Equal(4, Alarms(new FileEventStore(_folder, utcNow: () => now)));
    }

    // ---- Working out events from the site ----

    [Fact]
    public void Panels_handed_on_unchanged_are_skipped_when_working_out_what_happened()
    {
        SiteSnapshot site = ScaleTests.Site(300);
        SiteSnapshot next = ScaleTests.WithOneChange(site, 42, PointStatus.Alarm);
        var copied = site with { Panels = site.Panels.Select(p => p with { }).ToList() };

        PanelEvent alarm = Assert.Single(EventDeriver.Between(site, next, DateTimeOffset.Now));
        Assert.Equal(PanelEventKind.PointAlarm, alarm.Kind);
        Assert.Equal(site.Panels[42].Id, alarm.PanelId);
        Assert.Empty(EventDeriver.Between(site, copied, DateTimeOffset.Now));
        Assert.Empty(EventDeriver.Names(site, next));

        // Every panel compared (as before the hub kept unchanged panels), and only the one that changed.
        double all = Fastest(20, () => EventDeriver.Between(site, copied, DateTimeOffset.Now));
        double one = Fastest(20, () => EventDeriver.Between(site, next, DateTimeOffset.Now));
        _output.WriteLine($"Working out events at 300 panels: every panel {all:0.00} ms, one changed {one:0.000} ms.");
        Assert.True(one < 2, $"One change among 300 panels took {one:0.000} ms to work out (budget 2 ms).");
    }

    // ---- How long it takes ----

    private static double Fastest(int runs, Action act)
    {
        double best = double.MaxValue;
        for (int i = 0; i < runs; i++)
        {
            var watch = Stopwatch.StartNew();
            act();
            best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
        }

        return best;
    }

    /// <summary>
    /// Ten panels for three days by default, so the tests stay quick. XPI_HISTORY_PANELS and
    /// XPI_HISTORY_DAYS run it at a large site's size (300 panels, 90 days is about 19 million events);
    /// the budgets grow with it. The numbers are written to the test output.
    /// </summary>
    [Fact]
    public void Writing_searching_and_reporting_keep_up_with_a_large_site()
    {
        int panels = int.TryParse(Environment.GetEnvironmentVariable("XPI_HISTORY_PANELS"), out int p) ? p : 10;
        int days = int.TryParse(Environment.GetEnvironmentVariable("XPI_HISTORY_DAYS"), out int d) ? d : 3;
        double scale = Math.Max(1, panels / 10.0);
        DateTimeOffset now = new DateTimeOffset(FirstDay.AddDays(days).AddHours(-1), TimeSpan.Zero);

        var watch = Stopwatch.StartNew();
        List<PanelEvent> all;
        using (var store = new FileEventStore(_folder, utcNow: () => now.UtcDateTime))
        {
            all = Fill(store, panels, days, batch: 20);
        }

        double perSecond = all.Count / watch.Elapsed.TotalSeconds;
        _output.WriteLine($"{panels} panels, {days} days: {all.Count:N0} events written at {perSecond:N0} a second.");

        // 400,000 a day is under 5 a second. Written a few at a time, the store must manage far more.
        Assert.True(perSecond > 5000, $"Writing managed only {perSecond:N0} events a second.");

        using var reopened = new FileEventStore(_folder, utcNow: () => now.UtcDateTime);
        Guid panel = all[all.Count / 3].PanelId;
        double recent = Fastest(1, () => reopened.LoadRecent(2000));
        double search = Fastest(3, () => reopened.Search(new EventQuery(now.AddHours(-24), now, EventTypeFilter.Alarms, panel)));
        double find = Fastest(3, () => reopened.Search(new EventQuery(now.AddDays(-7), now, EventTypeFilter.All, null, Find: "Kitchen")));
        double report = Fastest(2, () => ReportBuilder.Build(new ReportQuery(ReportKind.ActivityByPerson, ReportRange.Last90Days, null),
            reopened.ReportFacts(new ReportQuery(ReportKind.ActivityByPerson, ReportRange.Last90Days, null), now), SiteSnapshot.Empty, now));
        double doors = Fastest(2, () => ReportBuilder.Build(new ReportQuery(ReportKind.DoorActivity, ReportRange.Last90Days, null),
            reopened.ReportFacts(new ReportQuery(ReportKind.DoorActivity, ReportRange.Last90Days, null), now), SiteSnapshot.Empty, now));
        _output.WriteLine($"Start-up (newest 2,000) {recent:0} ms; alarms of one panel in 24 hours {search:0} ms; 'Kitchen' in 7 days {find:0} ms; "
            + $"90-day people report {report:0} ms; 90-day doors report {doors:0} ms.");

        Assert.True(recent < 2000 * scale, $"Reading the newest 2,000 events took {recent:0} ms.");
        Assert.True(search < 500 * scale, $"A 24-hour search took {search:0} ms.");
        Assert.True(find < 1500 * scale, $"A 7-day search took {find:0} ms.");
        Assert.True(report < 1000 * scale, $"A 90-day report took {report:0} ms.");
        Assert.True(doors < 1000 * scale, $"A 90-day report took {doors:0} ms.");
    }
}
