using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Reports;
using XpIntrusion.Core.Tests;
using Process = System.Diagnostics.Process;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace XpIntrusion.Bench
{
    /// <summary>
    /// The Event Server's history at a large site's size: made-up days for each panel (about 700 events
    /// a panel a day, as a B9512G makes), written, then searched and reported on as the clients ask.
    ///
    ///   XpIntrusion.Bench.exe --history 300 --days 90 [--folder D:\bench]
    ///
    /// The days are made once and kept in the folder (several GB for 300 panels and 90 days), so a
    /// second run only measures. Delete the folder to make them again.
    /// </summary>
    internal static class HistoryBench
    {
        public static int Run(int panels, int days, string? folder)
        {
            folder ??= Path.Combine(Path.GetTempPath(), "xpi-history-bench-" + panels + "x" + days);
            DateTime today = DateTime.UtcNow.Date;
            DateTime first = today.AddDays(1 - days);
            DateTimeOffset now = DateTimeOffset.Now;
            Console.WriteLine($"History of {panels} panels for {days} days in {folder}");

            string made = Path.Combine(folder, "made.txt");
            if (!File.Exists(made))
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                Directory.CreateDirectory(folder);
                IReadOnlyList<SyntheticHistory.Panel> list = SyntheticHistory.Panels(panels);
                long last = 0, count = 0;
                var watch = Stopwatch.StartNew();
                using (var store = new FileEventStore(folder, keepDays: 120))
                {
                    for (int d = 0; d < days; d++)
                    {
                        List<PanelEvent> day = SyntheticHistory.Day(list, first.AddDays(d), seed: d + 1);
                        day.RemoveAll(e => e.At > now);
                        List<PanelEvent> numbered = SyntheticHistory.Numbered(day, ref last);
                        for (int i = 0; i < numbered.Count; i += 5000) store.Append(numbered.GetRange(i, Math.Min(5000, numbered.Count - i)));
                        count += numbered.Count;
                        if (d % 10 == 9 || d == days - 1) Console.WriteLine($"  made {d + 1} days, {count:N0} events, {count / watch.Elapsed.TotalSeconds:N0} a second");
                    }
                }

                File.WriteAllText(made, count.ToString(CultureInfo.InvariantCulture));
            }

            long events = long.Parse(File.ReadAllText(made), CultureInfo.InvariantCulture);
            long bytes = Directory.GetFiles(folder, "events-*.jsonl").Sum(f => new FileInfo(f).Length);
            Console.WriteLine($"  {events:N0} events, {bytes / 1048576.0:N0} MB of day files");
            Console.WriteLine();

            // Writing as the Event Server does: a few events at a time, as they happen.
            string live = Path.Combine(Path.GetTempPath(), "xpi-history-bench-live");
            if (Directory.Exists(live)) Directory.Delete(live, true);
            using (var store = new FileEventStore(live))
            {
                List<PanelEvent> sample = SyntheticHistory.Day(SyntheticHistory.Panels(panels), today, seed: 99).Take(40000).ToList();
                long n = 0;
                sample = SyntheticHistory.Numbered(sample, ref n);
                var watch = Stopwatch.StartNew();
                for (int i = 0; i < sample.Count; i += 4) store.Append(sample.GetRange(i, Math.Min(4, sample.Count - i)));
                Line("Write, 4 events at a time", watch.Elapsed.TotalMilliseconds / sample.Count * 1000, "µs an event", $"{sample.Count / watch.Elapsed.TotalSeconds:N0} a second; {panels} panels make {panels * 700 / 86400.0:0.0} a second");
            }

            Directory.Delete(live, true);

            // A day written by the version before: no index, no rollup. Indexed and rolled up on the first start after the upgrade.
            string upgrade = Path.Combine(Path.GetTempPath(), "xpi-history-bench-upgrade");
            if (Directory.Exists(upgrade)) Directory.Delete(upgrade, true);
            Directory.CreateDirectory(upgrade);
            string oldDay = Directory.GetFiles(folder, "events-*.jsonl").OrderBy(f => f, StringComparer.Ordinal).First();
            File.Copy(oldDay, Path.Combine(upgrade, Path.GetFileName(oldDay)));
            using (var fresh = new FileEventStore(upgrade, keepDays: 120))
            {
                var watch = Stopwatch.StartNew();
                fresh.IndexOldDays();
                Line("Upgrade: index and roll up one day the version before wrote", watch.Elapsed.TotalMilliseconds, "ms", $"{new FileInfo(oldDay).Length / 1048576.0:N0} MB day file; done in the background after start-up");
            }

            Directory.Delete(upgrade, true);

            long before = Process.GetCurrentProcess().PrivateMemorySize64;
            var kept = new FileEventStore(folder, keepDays: 120);
            Time("Index the days kept (first start after the upgrade; then nothing to do)", () => kept.IndexOldDays(), runs: 1);
            Time("Start-up: the newest 2,000 events", () => kept.LoadRecent(2000), runs: 3);

            Guid panel = SyntheticHistory.Panels(panels)[panels / 2].Id;
            Time("Search: one panel's alarms, last 24 hours", () => kept.Search(new EventQuery(now.AddHours(-24), now, EventTypeFilter.Alarms, panel)));
            Time("Search: everything, last 24 hours (newest 300 + total)", () => kept.Search(new EventQuery(now.AddHours(-24), now, EventTypeFilter.All, null)));
            Time("Search: arming by 'User 1', last 7 days", () => kept.Search(new EventQuery(now.AddDays(-7), now, EventTypeFilter.Arming, null, Find: "User 1")));
            Time("Search: 'Kitchen', last 7 days", () => kept.Search(new EventQuery(now.AddDays(-7), now, EventTypeFilter.All, null, Find: "Kitchen")));
            Time("Search: one panel, 30 days", () => kept.Search(new EventQuery(now.AddDays(-30), now, EventTypeFilter.All, panel)));
            long newest = kept.LoadRecent(1)[0].Number;
            Time("Older page: 2,000 before the newest, within 8 days", () => kept.Before(newest - 50000, now.AddDays(-8), 2000));

            Console.WriteLine();
            foreach (ReportRange range in new[] { ReportRange.Last90Days, ReportRange.Last30Days, ReportRange.Last7Days })
            {
                foreach (ReportKind kind in new[] { ReportKind.AlarmSummary, ReportKind.ActivityByPerson, ReportKind.DoorActivity, ReportKind.PanelConnection, ReportKind.AlarmsByPoint })
                {
                    var query = new ReportQuery(kind, range, null);
                    Time($"Report: {kind}, {ReportCatalog.RangeText(range)}", () => ReportBuilder.Build(query, kept.ReportFacts(query, now), SiteSnapshot.Empty, now));
                }
            }

            var one = new ReportQuery(ReportKind.DoorActivity, ReportRange.Last90Days, panel);
            Time("Report: DoorActivity, 90 days, one panel", () => ReportBuilder.Build(one, kept.ReportFacts(one, now), SiteSnapshot.Empty, now));

            long rollups = Directory.GetFiles(Path.Combine(folder, "index"), "*.rollup").Sum(f => new FileInfo(f).Length);
            long indexes = Directory.GetFiles(Path.Combine(folder, "index"), "*.idx").Sum(f => new FileInfo(f).Length);
            GC.Collect();
            Console.WriteLine();
            Console.WriteLine($"Indexes {indexes / 1048576.0:N0} MB, rollups {rollups / 1048576.0:N0} MB on disk; "
                + $"memory held {GC.GetTotalMemory(true) / 1048576.0:N0} MB managed, process grew {(Process.GetCurrentProcess().PrivateMemorySize64 - before) / 1048576.0:N0} MB.");
            GC.KeepAlive(kept);
            return 0;
        }

        private static void Time(string what, Action act, int runs = 3)
        {
            var watch = Stopwatch.StartNew();
            act();
            double firstMs = watch.Elapsed.TotalMilliseconds;
            double best = firstMs;
            for (int i = 1; i < runs; i++)
            {
                watch.Restart();
                act();
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            }

            Line(what, best, "ms", runs > 1 ? $"first {firstMs:N0} ms" : string.Empty);
        }

        private static void Line(string what, double value, string unit, string note) =>
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  {0,-72} {1,8:N1} {2,-12} {3}", what, value, unit, note));
    }
}
