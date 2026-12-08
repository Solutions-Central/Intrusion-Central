using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace XpIntrusion.Core.Reports
{
    /// <summary>The reports there are. Each is worked out from the history the Event Server keeps, or from how a panel is set up.</summary>
    public enum ReportKind
    {
        // Each keeps the number it has had. 4 (False Alarms), 7 (Incidents by Outcome) and 8 (Response Times)
        // were reports on incidents, which were taken out on 2026-11-20.
        AlarmSummary = 1,
        AlarmsByPoint = 2,
        AlarmsByTimeOfDay = 3,
        ArmingActivity = 5,
        BypassedPoints = 6,

        /// <summary>Who armed, disarmed, bypassed and worked doors and outputs: XProtect operators and the panel's own users alike.</summary>
        ActivityByPerson = 9,
        PanelConnection,
        Troubles,

        /// <summary>The panel's users, by the user group each is in. How the panel is set up, not what happened.</summary>
        UsersByGroup,
        DoorActivity,

        /// <summary>The keypads and modules on the panel's bus and how they stand. How the panel is set up, not what happened.</summary>
        Devices,

        /// <summary>The schedules that are set up on the panel and when they run. How the panel is set up, not what happened.</summary>
        Schedules,
    }

    /// <summary>How a report is drawn: upright columns over time, or one bar across for each thing counted.</summary>
    public enum ReportForm
    {
        Columns = 0,
        Bars,
    }

    /// <summary>The stretch of time a report covers. Always whole days, ending with today.</summary>
    public enum ReportRange
    {
        Last7Days = 0,
        Last30Days,
        Last90Days,
    }

    /// <param name="PanelId">Only this panel, or null for every panel.</param>
    public sealed record ReportQuery(ReportKind Kind, ReportRange Range, Guid? PanelId);

    /// <summary>One column or one bar of a report.</summary>
    /// <param name="Label">What it stands for: a day, an hour, a point, a panel, an operator.</param>
    /// <param name="ValueText">The value as it is written beside the bar and in the table.</param>
    /// <param name="Tip">What is said when the mouse rests on it.</param>
    public sealed record ReportBar(string Label, double Value, string ValueText, string Tip);

    /// <summary>
    /// A table with more to say about each line than a chart can: a user with their group and their
    /// authority, a door with each thing that was done to it. Every row has a cell for every heading.
    /// </summary>
    public sealed record ReportTable(IReadOnlyList<string> Headings, IReadOnlyList<IReadOnlyList<string>> Rows);

    /// <summary>A finished report: one large number, what it counts, a sentence or two, and the bars behind it.</summary>
    /// <param name="Hero">The large number.</param>
    /// <param name="Caption">What the large number counts.</param>
    /// <param name="Summary">One or two plain sentences on what stands out. Only what the data says.</param>
    /// <param name="Note">Something the reader should know about how far the data goes. Empty when there is nothing to say.</param>
    /// <param name="LabelHeading">The table's first column heading.</param>
    /// <param name="ValueHeading">The table's second column heading.</param>
    public sealed record Report(ReportKind Kind, string Name, ReportForm Form, string Hero, string Caption, string Summary, string Note,
        string LabelHeading, string ValueHeading, IReadOnlyList<ReportBar> Bars, DateTimeOffset From, DateTimeOffset To)
    {
        /// <summary>
        /// For a report whose lines carry several facts each: the table that is shown, saved and
        /// printed in place of the two columns the bars make. Null for a report that is all in its bars.
        /// </summary>
        public ReportTable? Detail { get; init; }

        /// <summary>The largest value, for giving the bars their lengths. Never zero, so an empty report still divides.</summary>
        public double Peak => Bars.Count == 0 ? 1 : Math.Max(1, Bars.Max(b => b.Value));

        /// <summary>The report as a file a spreadsheet opens: what it is, then one line for each bar.</summary>
        public string ToCsv()
        {
            var text = new StringBuilder();
            void Line(params string[] cells) => text.Append(string.Join(",", cells.Select(Cell))).Append("\r\n");

            Line(Name, Caption + ": " + Hero);
            Line(From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " to " + To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Summary);
            Line(LabelHeading, ValueHeading);
            foreach (ReportBar bar in Bars) Line(bar.Label, bar.ValueText);

            // The fuller table follows, after an empty line, with its own headings.
            if (Detail != null)
            {
                text.Append("\r\n");
                Line(Detail.Headings.ToArray());
                foreach (IReadOnlyList<string> row in Detail.Rows) Line(row.ToArray());
            }

            return text.ToString();
        }

        private static string Cell(string value)
        {
            string v = value ?? string.Empty;

            // A cell that a spreadsheet would run as a formula is made plain text. Names come from panels and users.
            if (v.Length > 0 && "=+-@".IndexOf(v[0]) >= 0) v = "'" + v;
            return v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        }
    }

    /// <summary>The scale a column chart is drawn against.</summary>
    public static class ReportScale
    {
        /// <summary>
        /// The value at the top of the chart: the first round number at or above the tallest column,
        /// and never less than four, so a chart of ones and twos is not drawn as a wall.
        /// </summary>
        public static double Top(double peak)
        {
            if (double.IsNaN(peak) || peak <= 4) return 4;
            double power = Math.Pow(10, Math.Floor(Math.Log10(peak)));
            foreach (double step in new[] { 1.0, 2.0, 4.0, 5.0, 10.0 })
            {
                if (peak <= step * power) return step * power;
            }

            return 10 * power;
        }
    }

    /// <summary>The reports in the order and the groups they are offered in.</summary>
    public static class ReportCatalog
    {
        public sealed class Entry
        {
            internal Entry(ReportKind kind, string group, string name, bool coversTime = true)
            {
                Kind = kind;
                Group = group;
                Name = name;
                CoversTime = coversTime;
            }

            public ReportKind Kind { get; }

            public string Group { get; }

            public string Name { get; }

            /// <summary>
            /// False for a report on how a panel is set up now: its users, devices or schedules. The
            /// time range means nothing to it, so the page does not offer one.
            /// </summary>
            public bool CoversTime { get; }
        }

        public static IReadOnlyList<Entry> All { get; } = new[]
        {
            new Entry(ReportKind.AlarmSummary, "Alarms", "Alarm Summary"),
            new Entry(ReportKind.AlarmsByPoint, "Alarms", "Alarms by Point"),
            new Entry(ReportKind.AlarmsByTimeOfDay, "Alarms", "Alarms by Time of Day"),
            new Entry(ReportKind.ArmingActivity, "Arming", "Arming Activity"),
            new Entry(ReportKind.BypassedPoints, "Arming", "Bypassed Points"),
            new Entry(ReportKind.DoorActivity, "Doors", "Door Activity"),
            new Entry(ReportKind.ActivityByPerson, "People", "Activity by Person"),
            new Entry(ReportKind.UsersByGroup, "People", "Users by Group", coversTime: false),
            new Entry(ReportKind.PanelConnection, "System", "Panel Connection"),
            new Entry(ReportKind.Troubles, "System", "Troubles"),
            new Entry(ReportKind.Devices, "System", "Devices", coversTime: false),
            new Entry(ReportKind.Schedules, "System", "Schedules", coversTime: false),
        };

        public static IReadOnlyList<string> Groups { get; } = All.Select(e => e.Group).Distinct().ToList();

        public static IReadOnlyList<string> RangeChoices { get; } = new[] { "Last 7 Days", "Last 30 Days", "Last 90 Days" };

        public static Entry Of(ReportKind kind) => All.First(e => e.Kind == kind);

        public static int Days(ReportRange range) => range == ReportRange.Last7Days ? 7 : range == ReportRange.Last90Days ? 90 : 30;

        /// <summary>"Last 30 Days", as it reads inside a caption.</summary>
        public static string RangeText(ReportRange range) => RangeChoices[(int)range];
    }
}
