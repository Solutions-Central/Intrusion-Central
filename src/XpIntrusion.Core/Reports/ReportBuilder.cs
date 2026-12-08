using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Reports
{
    /// <summary>
    /// Works a report out from the history. It has no state and reads no clock of
    /// its own: the same history and moment always give the same report. What a report
    /// says in words is only what its numbers say; nothing is guessed.
    /// </summary>
    public static partial class ReportBuilder
    {
        /// <summary>A report with one bar for each thing counted shows this many, and the rest together as one.</summary>
        private const int MostBars = 8;

        /// <summary>The first moment a report covers: the start of the day, that many days back, in the reader's own time.</summary>
        public static DateTimeOffset From(ReportRange range, DateTimeOffset now) =>
            new DateTimeOffset(now.Date, now.Offset).AddDays(1 - ReportCatalog.Days(range));

        /// <summary>
        /// How far back the history is wanted for a report: its own stretch and the same stretch
        /// before it, which is what "5 fewer than the 30 days before" is counted from.
        /// </summary>
        public static DateTimeOffset LoadFrom(ReportRange range, DateTimeOffset now) => From(range, now).AddDays(-ReportCatalog.Days(range));

        /// <param name="events">The history from <see cref="LoadFrom"/> on. More does no harm; less shows as empty days.</param>
        /// <param name="site">The panels as they now are, for their names.</param>
        /// <param name="earliest">When the history begins, when the caller knows it better than the events do (they may be rollups). Null works it out from the events.</param>
        public static Report Build(ReportQuery query, IReadOnlyList<PanelEvent> events, SiteSnapshot site, DateTimeOffset now, DateTimeOffset? earliest = null)
        {
            if (query is null) throw new ArgumentNullException(nameof(query));
            if (events is null) throw new ArgumentNullException(nameof(events));
            if (site is null) throw new ArgumentNullException(nameof(site));

            var c = new Context(query, events, site, now, earliest);
            switch (query.Kind)
            {
                case ReportKind.AlarmsByPoint: return AlarmsByPoint(c);
                case ReportKind.AlarmsByTimeOfDay: return AlarmsByTimeOfDay(c);
                case ReportKind.ArmingActivity: return ArmingActivity(c);
                case ReportKind.BypassedPoints: return BypassedPoints(c);
                case ReportKind.ActivityByPerson: return ActivityByPerson(c);
                case ReportKind.UsersByGroup: return UsersByGroup(c);
                case ReportKind.DoorActivity: return DoorActivity(c);
                case ReportKind.PanelConnection: return PanelConnection(c);
                case ReportKind.Troubles: return Troubles(c);
                case ReportKind.Devices: return Devices(c);
                case ReportKind.Schedules: return Schedules(c);
                default: return AlarmSummary(c);
            }
        }

        // ---- Alarms ----

        private static Report AlarmSummary(Context c)
        {
            List<PanelEvent> alarms = c.Of(PanelEventKind.PointAlarm);
            List<ReportBar> bars = c.PerDay(alarms, "Alarm", "Alarms");
            var said = new List<string>();
            int total = W(alarms);
            if (total == 0)
            {
                said.Add("No alarm was reported.");
            }
            else
            {
                if (c.CoversTheStretchBefore)
                {
                    int before = W(c.Before.Where(e => e.Kind == PanelEventKind.PointAlarm));
                    int more = total - before;
                    string than = " than the " + c.Days.Count + " days before.";
                    said.Add(more == 0 ? "The same as the " + c.Days.Count + " days before." : more > 0 ? Number(more) + " more" + than : Number(-more) + " fewer" + than);
                }

                ReportBar busiest = bars.OrderByDescending(b => b.Value).First();
                if (total > 1) said.Add("The busiest day was " + busiest.Label + " with " + busiest.ValueText + ".");
            }

            return c.Report(ReportForm.Columns, Number(total), (total == 1 ? "Alarm" : "Alarms") + " in the " + c.RangeText, said, "Day", "Alarms", bars);
        }

        private static Report AlarmsByPoint(Context c)
        {
            List<PanelEvent> alarms = c.Of(PanelEventKind.PointAlarm);
            List<ReportBar> bars = c.PerPoint(alarms, "Alarm", "Alarms", out int points);
            if (W(alarms) == 0)
            {
                return c.Report(ReportForm.Bars, "0", "Alarms in the " + c.RangeText, new[] { "No alarm was reported." }, "Point", "Alarms", bars);
            }

            string summary = Count(W(alarms), "alarm", "alarms") + " came from " + Count(points, "point", "points") + ".";
            return c.Report(ReportForm.Bars, bars[0].ValueText, "Alarms from " + bars[0].Label, new[] { summary }, "Point", "Alarms", bars);
        }

        private static Report AlarmsByTimeOfDay(Context c)
        {
            List<PanelEvent> alarms = c.Of(PanelEventKind.PointAlarm);
            var hours = new int[24];
            foreach (PanelEvent e in alarms) hours[e.At.ToOffset(c.Now.Offset).Hour] += e.Weight;

            var bars = new List<ReportBar>();
            for (int h = 0; h < 24; h++)
            {
                bars.Add(new ReportBar(Hour(h), hours[h], Number(hours[h]), Hour(h) + " to " + Hour(h + 1) + " · " + Count(hours[h], "Alarm", "Alarms")));
            }

            if (W(alarms) == 0)
            {
                return c.Report(ReportForm.Columns, "0", "Alarms in the " + c.RangeText, new[] { "No alarm was reported." }, "Hour", "Alarms", bars);
            }

            // The three hours in a row with the most alarms, going round midnight.
            int start = 0, most = -1;
            for (int h = 0; h < 24; h++)
            {
                int sum = hours[h] + hours[(h + 1) % 24] + hours[(h + 2) % 24];
                if (sum > most)
                {
                    most = sum;
                    start = h;
                }
            }

            string share = "That is " + Percent(most, W(alarms)) + " of the " + Count(W(alarms), "alarm", "alarms") + ".";
            return c.Report(ReportForm.Columns, Number(most), "Alarms between " + Hour(start) + " and " + Hour(start + 3), new[] { share }, "Hour", "Alarms", bars);
        }

        // ---- Arming ----

        private static Report ArmingActivity(Context c)
        {
            List<PanelEvent> actions = c.Events.Where(e => IsArming(e.Kind)).ToList();
            int disarmed = W(actions.Where(e => e.Kind == PanelEventKind.AreaDisarmed));
            int all = W(actions);
            string summary = all == 0
                ? "No area was armed or disarmed."
                : Times(all - disarmed) + " armed and " + Times(disarmed) + " disarmed.";
            return c.Report(ReportForm.Columns, Number(all), "Arm and Disarm Actions in the " + c.RangeText, new[] { summary },
                "Day", "Actions", c.PerDay(actions, "Action", "Actions"));
        }

        private static Report BypassedPoints(Context c)
        {
            List<PanelEvent> bypasses = c.Of(PanelEventKind.PointBypassed);
            List<ReportBar> bars = c.PerPoint(bypasses, "Time Bypassed", "Times Bypassed", out int points);
            string summary = W(bypasses) == 0 ? "No point was bypassed."
                : bars[0].Label + " was bypassed most often: " + Times((int)bars[0].Value) + ".";
            return c.Report(ReportForm.Bars, Number(points), (points == 1 ? "Point" : "Points") + " Bypassed in the " + c.RangeText, new[] { summary }, "Point", "Times Bypassed", bars);
        }

        // ---- People, doors and how a panel is set up: see ReportBuilder.More.cs ----

        // ---- System ----

        private static Report PanelConnection(Context c)
        {
            // Measured over the time there is a history for, so a short history does not flatter the number.
            DateTimeOffset start = c.Earliest != null && c.Earliest.Value > c.From ? c.Earliest.Value : c.From;
            TimeSpan measured = c.Now > start ? c.Now - start : TimeSpan.Zero;

            var names = new Dictionary<Guid, string>();
            foreach (PanelState panel in c.Site.Panels.Where(p => c.Query.PanelId == null || p.Id == c.Query.PanelId.Value)) names[panel.Id] = panel.Name;
            foreach (PanelEvent e in c.All.Where(e => c.Query.PanelId == null || e.PanelId == c.Query.PanelId.Value))
            {
                if (!names.ContainsKey(e.PanelId)) names[e.PanelId] = e.PanelName;
            }

            // Each panel's changes, gathered once: with hundreds of panels, looking through everything for each would be most of the work.
            Dictionary<Guid, List<PanelEvent>> byPanel = c.All
                .Where(e => e.Kind == PanelEventKind.PanelOffline || e.Kind == PanelEventKind.PanelOnline)
                .GroupBy(e => e.PanelId)
                .ToDictionary(g => g.Key, g => g.OrderBy(e => e.At).ThenBy(e => e.Number).ToList());

            var offline = new List<(string Name, double Minutes)>();
            foreach (KeyValuePair<Guid, string> panel in names)
            {
                // Offline runs from each "offline" to the next "online". An "online" by itself is the Event
                // Server starting, not the end of an outage, so it counts for nothing.
                List<PanelEvent> changes = byPanel.TryGetValue(panel.Key, out List<PanelEvent>? found) ? found : new List<PanelEvent>();
                TimeSpan total = TimeSpan.Zero;
                for (int i = 0; i < changes.Count; i++)
                {
                    if (changes[i].Kind != PanelEventKind.PanelOffline) continue;
                    DateTimeOffset from = changes[i].At < start ? start : changes[i].At;
                    DateTimeOffset to = i + 1 < changes.Count ? changes[i + 1].At : c.Now;
                    if (to > c.Now) to = c.Now;
                    if (to > from) total += to - from;
                }

                offline.Add((panel.Value, total.TotalMinutes));
            }

            List<ReportBar> bars = offline.OrderByDescending(p => p.Minutes).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(p => new ReportBar(p.Name, Math.Round(p.Minutes), Minutes(p.Minutes), p.Name + " · " + Count((int)Math.Round(p.Minutes), "Minute Offline", "Minutes Offline")))
                .ToList();

            double all = offline.Sum(p => p.Minutes);
            double possible = measured.TotalMinutes * Math.Max(1, offline.Count);
            double connected = possible <= 0 ? 100 : Math.Max(0, 100 - 100 * all / possible);
            string hero = all < 0.5 ? "100%" : Math.Min(99.9, Math.Floor(connected * 10) / 10).ToString("0.0", CultureInfo.InvariantCulture) + "%";

            string summary = offline.Count == 0 ? "No panel is set up."
                : all < 0.5 ? (offline.Count == 1 ? "The panel did not go offline." : "No panel went offline.")
                : bars[0].Label + " was offline for " + Count((int)Math.Round(bars[0].Value), "minute", "minutes") + " in all.";
            return c.Report(ReportForm.Bars, hero, offline.Count == 1 ? "Time the Panel Was Connected" : "Time All Panels Were Connected", new[] { summary },
                "Panel", "Offline", bars, "Time the Event Server itself was stopped is not counted.");
        }

        private static Report Troubles(Context c)
        {
            List<PanelEvent> troubles = c.Of(PanelEventKind.PointTrouble);
            string summary = "No trouble was reported.";
            int count = W(troubles);
            if (count > 0)
            {
                ReportBar worst = c.PerPoint(troubles, "Trouble", "Troubles", out _)[0];
                summary = worst.Label + " caused " + worst.ValueText + " of them.";
            }

            return c.Report(ReportForm.Columns, Number(count), (count == 1 ? "Trouble" : "Troubles") + " in the " + c.RangeText, new[] { summary },
                "Day", "Troubles", c.PerDay(troubles, "Trouble", "Troubles"));
        }

        // ---- The words and numbers ----

        /// <summary>How many events these stand for: one each as they happened, more for a rollup.</summary>
        private static int W(IEnumerable<PanelEvent> events) => events.Sum(e => e.Weight);

        private static bool IsArming(PanelEventKind kind) =>
            kind == PanelEventKind.AreaAllOn || kind == PanelEventKind.AreaPartOn || kind == PanelEventKind.AreaDisarmed;

        /// <summary>The largest few as bars, largest first, and whatever is left together as one last bar.</summary>
        private static List<ReportBar> TopBars(IEnumerable<(string Label, int Count)> counted, string one, string many, string rest)
        {
            List<(string Label, int Count)> ordered = counted.OrderByDescending(x => x.Count).ThenBy(x => x.Label, StringComparer.OrdinalIgnoreCase).ToList();
            int total = ordered.Sum(x => x.Count);
            ReportBar Bar(string label, int count) => new ReportBar(label, count, Number(count), Count(count, one, many) + " · " + Percent(count, total) + " of " + Number(total));

            List<ReportBar> bars = ordered.Take(MostBars).Select(x => Bar(x.Label, x.Count)).ToList();
            int others = ordered.Skip(MostBars).Sum(x => x.Count);
            if (others > 0) bars.Add(Bar(rest, others));
            return bars;
        }

        private static string Number(int n) => n.ToString("N0", CultureInfo.InvariantCulture);

        /// <summary>"1 alarm", "23 alarms" inside a sentence; "1 Alarm", "23 Alarms" as a label. The words decide which.</summary>
        private static string Count(int n, string one, string many) => Number(n) + " " + (n == 1 ? one : many);

        private static string Times(int n) => n == 1 ? "1 time" : Number(n) + " times";

        private static string Percent(int part, int whole) =>
            (whole <= 0 ? 0 : (int)Math.Round(100.0 * part / whole)).ToString(CultureInfo.InvariantCulture) + " percent";

        private static string Minutes(double minutes)
        {
            int whole = (int)Math.Round(minutes);
            return whole < 120 ? Number(whole) + " min" : (whole / 60).ToString(CultureInfo.InvariantCulture) + " h " + (whole % 60).ToString("00", CultureInfo.InvariantCulture) + " min";
        }

        private static string Hour(int hour) => (hour % 24).ToString("00", CultureInfo.InvariantCulture) + ":00";

        private static string DayLabel(DateTime day) => day.ToString("MMM d", CultureInfo.InvariantCulture);

        /// <summary>Everything a report is worked out from, already narrowed to the panel and the days asked for.</summary>
        private sealed class Context
        {
            public Context(ReportQuery query, IReadOnlyList<PanelEvent> events, SiteSnapshot site, DateTimeOffset now, DateTimeOffset? earliest)
            {
                Query = query;
                Site = site;
                Now = now;
                From = ReportBuilder.From(query.Range, now);
                DateTimeOffset loadFrom = LoadFrom(query.Range, now);
                All = events;

                Days = new List<DateTime>();
                for (DateTime day = From.Date; day <= now.Date; day = day.AddDays(1)) Days.Add(day);

                bool Wanted(Guid panel) => query.PanelId == null || panel == query.PanelId.Value;
                Panels = site.Panels.Where(p => Wanted(p.Id)).ToList();
                Events = events.Where(e => Wanted(e.PanelId) && e.At >= From && e.At <= now).ToList();
                Before = events.Where(e => Wanted(e.PanelId) && e.At >= loadFrom && e.At < From).ToList();
                Earliest = earliest ?? (events.Count == 0 ? (DateTimeOffset?)null : events.Min(e => e.At));
                CoversTheStretchBefore = Earliest != null && Earliest.Value <= loadFrom.AddDays(1);
                ManyPanels = query.PanelId == null && (site.Panels.Count > 1 || events.Select(e => e.PanelId).Distinct().Skip(1).Any());
            }

            public ReportQuery Query { get; }

            public SiteSnapshot Site { get; }

            public DateTimeOffset Now { get; }

            public DateTimeOffset From { get; }

            /// <summary>The panels the report is about: the one asked for, or every one.</summary>
            public List<PanelState> Panels { get; }

            /// <summary>The days the report covers, oldest first, in the reader's own time.</summary>
            public List<DateTime> Days { get; }

            /// <summary>Everything that was handed over, whatever panel and day.</summary>
            public IReadOnlyList<PanelEvent> All { get; }

            public List<PanelEvent> Events { get; }

            /// <summary>The same number of days just before the report's own.</summary>
            public List<PanelEvent> Before { get; }

            /// <summary>When the history begins, or null when there is none.</summary>
            public DateTimeOffset? Earliest { get; }

            /// <summary>True when the history reaches back far enough to compare with the days before.</summary>
            public bool CoversTheStretchBefore { get; }

            /// <summary>True when what is counted can come from more than one panel, so a point's label says which.</summary>
            public bool ManyPanels { get; }

            public string RangeText => ReportCatalog.RangeText(Query.Range);

            /// <summary>The panel a report on how things are set up is about, as the end of its caption: its name, or "All Panels".</summary>
            public string Where => Panels.Count == 1 ? Panels[0].Name : "All Panels";

            public List<PanelEvent> Of(PanelEventKind kind) => Events.Where(e => e.Kind == kind).ToList();

            public string PointLabel(PanelEvent e) =>
                UnitNames.Point(e.PointNumber, e.PointName) + (ManyPanels ? " · " + e.PanelName : string.Empty);

            /// <summary>One column for each day, empty days included.</summary>
            public List<ReportBar> PerDay(List<PanelEvent> events, string one, string many)
            {
                Dictionary<DateTime, int> counts = events.GroupBy(e => e.At.ToOffset(Now.Offset).Date).ToDictionary(g => g.Key, g => g.Sum(e => e.Weight));
                var bars = new List<ReportBar>();
                foreach (DateTime day in Days)
                {
                    counts.TryGetValue(day, out int count);
                    bars.Add(new ReportBar(DayLabel(day), count, Number(count), DayLabel(day) + " · " + Count(count, one, many)));
                }

                return bars;
            }

            /// <summary>One bar for each point, largest first. A point keeps the name it had the last time it was counted.</summary>
            public List<ReportBar> PerPoint(List<PanelEvent> events, string one, string many, out int points)
            {
                var groups = events.GroupBy(e => (e.PanelId, e.PointNumber))
                    .Select(g => (PointLabel(g.OrderByDescending(e => e.At).ThenByDescending(e => e.Number).First()), g.Sum(e => e.Weight)))
                    .ToList();
                points = groups.Count;
                return TopBars(groups, one, many, "All Other Points");
            }

            /// <param name="detail">A fuller table for a report whose lines carry several facts each.</param>
            /// <param name="fromHistory">
            /// False for a report on how a panel is set up now. It is not worked out from the history,
            /// so nothing is said about how far back the history goes.
            /// </param>
            public Report Report(ReportForm form, string hero, string caption, IEnumerable<string> summary, string labelHeading, string valueHeading,
                List<ReportBar> bars, string note = "", ReportTable? detail = null, bool fromHistory = true)
            {
                // Said when the history is younger than the days asked for, so empty days are not read as quiet ones.
                var notes = new List<string>();
                if (note.Length > 0) notes.Add(note);
                if (fromHistory && Earliest == null) notes.Add("Nothing has been recorded yet.");
                else if (fromHistory && Earliest!.Value.ToOffset(Now.Offset).Date > From.Date)
                {
                    notes.Add("The history begins on " + DayLabel(Earliest.Value.ToOffset(Now.Offset).Date) + ". The days before it are empty.");
                }

                return new Report(Query.Kind, ReportCatalog.Of(Query.Kind).Name, form, hero, caption, string.Join(" ", summary), string.Join(" ", notes),
                    labelHeading, valueHeading, bars, From, Now) { Detail = detail };
            }
        }
    }
}
