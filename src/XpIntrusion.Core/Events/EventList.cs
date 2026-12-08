using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Events
{
    /// <summary>The Events page's "Event Type" choices, in the order they are listed.</summary>
    public enum EventTypeFilter
    {
        All = 0,
        Alarms,
        FaultsAndTroubles,
        Arming,
        Bypass,
        PanelConnection,
        DoorsAndOutputs,
    }

    /// <summary>The Events page's time range choices, in the order they are listed.</summary>
    public enum EventRange
    {
        Last24Hours = 0,
        LastHour,
        Last7Days,

        /// <summary>From and to a date and time the operator chooses. As far back as the Event Server keeps its history.</summary>
        Custom,
    }

    /// <summary>One line of the Events list: an event, or the heading for the day the events under it happened on.</summary>
    public sealed record EventRow(bool IsDay, string DayText, long Number, string TimeText, string Label, StatusTone Tone, string PointText, string Name, string Area, string Panel);

    public sealed class EventListResult
    {
        public EventListResult(IReadOnlyList<EventRow> rows, int matching, int shown)
        {
            Rows = rows;
            Matching = matching;
            Shown = shown;
        }

        public IReadOnlyList<EventRow> Rows { get; }

        /// <summary>How many events match the filters.</summary>
        public int Matching { get; }

        /// <summary>How many of them are in <see cref="Rows"/>. Fewer than <see cref="Matching"/> when the list was cut short.</summary>
        public int Shown { get; }
    }

    /// <summary>Turns the history into the lines of the Events page: newest first, filtered, grouped by day.</summary>
    public static class EventList
    {
        /// <summary>The most events listed at once. More than this is slow to draw and nobody reads it.</summary>
        public const int MostShown = 300;

        public static IReadOnlyList<string> TypeChoices { get; } = new[] { "All Event Types", "Alarms", "Faults and Troubles", "Arming", "Bypass", "Panel Connection", "Doors and Outputs" };

        public static IReadOnlyList<string> RangeChoices { get; } = new[] { "Last 24 Hours", "Last Hour", "Last 7 Days", "Custom Range" };

        /// <param name="panel">Only this panel's events, or null for every panel.</param>
        /// <param name="now">The moment the ranges count back from. Its offset decides where one day ends and the next begins.</param>
        /// <param name="find">Words the operator typed to narrow the list by. See <see cref="Finds"/>.</param>
        public static EventListResult Build(IReadOnlyList<PanelEvent> events, EventTypeFilter type, Guid? panel, EventRange range, DateTimeOffset now, string? find = null)
        {
            DateTimeOffset from = now - (range == EventRange.LastHour ? TimeSpan.FromHours(1) : range == EventRange.Last7Days ? TimeSpan.FromDays(7) : TimeSpan.FromHours(24));
            return Build(events, type, panel, from, DateTimeOffset.MaxValue, now, null, find);
        }

        /// <summary>
        /// Whether an event is one the operator is looking for. Every word typed has to be found
        /// somewhere in it: in the name of its point, door or output, its area, its panel, who did it,
        /// or what happened. A number also finds the point or area with exactly that number. Case does
        /// not matter. Nothing typed finds everything.
        /// </summary>
        public static bool Finds(PanelEvent e, string? find)
        {
            if (e is null) throw new ArgumentNullException(nameof(e));
            if (string.IsNullOrWhiteSpace(find)) return true;

            foreach (string word in find!.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                bool number = int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out int n);
                bool found = (number && (e.PointNumber == n || e.AreaNumber == n))
                    || Has(e.PointName, word) || Has(e.AreaName, word) || Has(e.PanelName, word) || Has(e.By, word)
                    || Has(Label(e.Kind), word) || Has(EventCatalog.Of(e.Kind).Name, word);
                if (!found) return false;
            }

            return true;
        }

        private static bool Has(string text, string word) => text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>The lines for the events between two moments.</summary>
        /// <param name="matching">
        /// How many events match in all, when <paramref name="events"/> is only the newest of them:
        /// the answer to a search, which the Event Server cuts to what a list can show.
        /// </param>
        public static EventListResult Build(IReadOnlyList<PanelEvent> events, EventTypeFilter type, Guid? panel, DateTimeOffset from, DateTimeOffset to,
            DateTimeOffset now, int? matching = null, string? find = null)
        {
            List<PanelEvent> found = Select(events, type, panel, from, to, find);
            return Rows(found, Math.Max(found.Count, matching ?? 0), now);
        }

        /// <summary>The events the filters ask for, newest first: all of them, however many the page can show.</summary>
        public static List<PanelEvent> Select(IReadOnlyList<PanelEvent> events, EventTypeFilter type, Guid? panel, DateTimeOffset from, DateTimeOffset to, string? find = null)
        {
            if (events is null) throw new ArgumentNullException(nameof(events));

            return events
                .Where(e => e.At >= from && e.At <= to && (panel == null || e.PanelId == panel.Value) && Matches(type, e.Kind) && Finds(e, find))
                .OrderByDescending(e => e.At)
                .ThenByDescending(e => e.Number)
                .ToList();
        }

        /// <summary>The events for one of the fixed time ranges.</summary>
        public static List<PanelEvent> Select(IReadOnlyList<PanelEvent> events, EventTypeFilter type, Guid? panel, EventRange range, DateTimeOffset now, string? find = null)
        {
            DateTimeOffset from = now - (range == EventRange.LastHour ? TimeSpan.FromHours(1) : range == EventRange.Last7Days ? TimeSpan.FromDays(7) : TimeSpan.FromHours(24));
            return Select(events, type, panel, from, DateTimeOffset.MaxValue, find);
        }

        /// <summary>
        /// Events as a file a spreadsheet opens: one line each, in the order given, with the times in
        /// the reader's own time zone. A cell a spreadsheet would run as a formula is made plain text,
        /// because names come from panels and users.
        /// </summary>
        public static string ToCsv(IEnumerable<PanelEvent> events, TimeSpan offset)
        {
            if (events is null) throw new ArgumentNullException(nameof(events));

            var text = new System.Text.StringBuilder();
            void Line(params string[] cells) => text.Append(string.Join(",", cells.Select(Cell))).Append("\r\n");

            Line("Date", "Time", "Event", "Number", "Name", "Area", "Panel", "By");
            foreach (PanelEvent e in events)
            {
                DateTimeOffset local = e.At.ToOffset(offset);
                Line(local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), local.ToString("HH:mm:ss", CultureInfo.InvariantCulture), EventCatalog.Of(e.Kind).Name,
                    Numbered(e), e.Subject, UnitNames.AreaOf(e), e.PanelName, e.By);
            }

            return text.ToString();
        }

        private static string Cell(string value)
        {
            string v = value ?? string.Empty;
            if (v.Length > 0 && "=+-@".IndexOf(v[0]) >= 0) v = "'" + v;
            return v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        }

        private static EventListResult Rows(List<PanelEvent> matching, int total, DateTimeOffset now)
        {

            var rows = new List<EventRow>();
            DateTime today = now.Date;
            DateTime? day = null;
            int shown = 0;
            foreach (PanelEvent e in matching.Take(MostShown))
            {
                DateTimeOffset local = e.At.ToOffset(now.Offset);
                if (day != local.Date)
                {
                    day = local.Date;

                    // Today needs no heading while it is the first thing on the page.
                    if (!(rows.Count == 0 && local.Date == today)) rows.Add(Day(DayText(local.Date, today)));
                }

                rows.Add(new EventRow(false, string.Empty, e.Number,
                    local.ToString("h:mm:ss tt", CultureInfo.InvariantCulture),
                    Label(e.Kind), Tone(e.Kind),
                    Numbered(e), Name(e), UnitNames.AreaOf(e), e.PanelName));
                shown++;
            }

            return new EventListResult(rows, total, shown);
        }

        /// <summary>
        /// The number in the Point column: the point, door or output. A device's number is only an id
        /// ("Keypad 2" is 7002), so it is left out; its name says which device it is.
        /// </summary>
        /// <summary>The number of what it happened to, as the part is called: "P11", "D1", "O2". Empty for an area, the panel or a keypad.</summary>
        private static string Numbered(PanelEvent e) =>
            e.PointNumber <= 0 || e.IsAboutDevice ? string.Empty
            : e.IsAboutDoor ? UnitNames.DoorNumber(e.PointNumber)
            : e.IsAboutOutput ? UnitNames.OutputNumber(e.PointNumber)
            : UnitNames.PointNumber(e.PointNumber);

        /// <summary>
        /// What the event happened to and, when an operator asked for it from here, who: "Warehouse · By Operator 3". The
        /// list shows a point's, door's or output's number in a column of its own, so the name goes without it.
        /// </summary>
        public static string Name(PanelEvent e)
        {
            if (e is null) throw new ArgumentNullException(nameof(e));
            string subject = Numbered(e).Length > 0 ? UnitNames.WithoutCode(e.Subject) : e.Subject;
            return e.By.Length > 0 ? subject + " · By " + e.By : subject;
        }

        public static string Summary(EventListResult result) =>
            result.Matching == 0 ? "No Events" : result.Matching == 1 ? "1 Event" : result.Matching.ToString("N0", CultureInfo.InvariantCulture) + " Events";

        /// <summary>The word on the event's pill. Short, because the Point, Area and Panel columns say what it happened to.</summary>
        public static string Label(PanelEventKind kind)
        {
            switch (kind)
            {
                case PanelEventKind.PointAlarm: return "Alarm";
                case PanelEventKind.PointTrouble: return "Trouble";
                case PanelEventKind.PointFaulted: return "Faulted";
                case PanelEventKind.PointRestored: return "Restored";
                case PanelEventKind.PointBypassed: return "Bypassed";
                case PanelEventKind.PointUnbypassed: return "Unbypassed";
                case PanelEventKind.AreaAllOn: return "All On";
                case PanelEventKind.AreaPartOn: return "Part On";
                case PanelEventKind.AreaDisarmed: return "Disarmed";
                case PanelEventKind.PanelOnline: return "Online";
                case PanelEventKind.OutputOn: return "Output On";
                case PanelEventKind.OutputOff: return "Output Off";
                case PanelEventKind.DoorCycled: return "Door Cycled";
                case PanelEventKind.DoorUnlocked: return "Door Unlocked";
                case PanelEventKind.DoorLocked: return "Door Locked";
                case PanelEventKind.DoorSecured: return "Door Secured";
                case PanelEventKind.DoorTrouble: return "Door Trouble";
                case PanelEventKind.PanelTrouble: return "Panel Trouble";
                case PanelEventKind.PanelTroubleCleared: return "Trouble Cleared";
                case PanelEventKind.DeviceTrouble: return "Device Trouble";
                case PanelEventKind.DeviceRestored: return "Device Restored";
                default: return "Offline";
            }
        }

        /// <summary>The pill's color. The same tones as the Workspace, so one glance reads the same on both pages.</summary>
        public static StatusTone Tone(PanelEventKind kind)
        {
            switch (kind)
            {
                case PanelEventKind.PointAlarm: return StatusTone.Alarm;
                case PanelEventKind.PointTrouble:
                case PanelEventKind.DoorTrouble:
                case PanelEventKind.DeviceTrouble:
                case PanelEventKind.PanelTrouble:
                case PanelEventKind.PanelOffline: return StatusTone.Trouble;
                case PanelEventKind.PointFaulted: return StatusTone.Faulted;
                case PanelEventKind.PointBypassed: return StatusTone.Bypassed;
                case PanelEventKind.AreaAllOn:
                case PanelEventKind.AreaPartOn: return StatusTone.Armed;
                case PanelEventKind.PointRestored:
                case PanelEventKind.DoorLocked:
                case PanelEventKind.PanelTroubleCleared:
                case PanelEventKind.DeviceRestored:
                case PanelEventKind.PanelOnline: return StatusTone.Normal;
                default: return StatusTone.Quiet;
            }
        }

        /// <summary>Whether a kind of event is one of those an Event Type choice shows.</summary>
        public static bool Matches(EventTypeFilter type, PanelEventKind kind)
        {
            switch (type)
            {
                case EventTypeFilter.Alarms: return kind == PanelEventKind.PointAlarm;
                case EventTypeFilter.FaultsAndTroubles:
                    return kind == PanelEventKind.PointFaulted || kind == PanelEventKind.PointTrouble || kind == PanelEventKind.PointRestored
                        || kind == PanelEventKind.PanelTrouble || kind == PanelEventKind.PanelTroubleCleared
                        || EventCatalog.IsAboutDevice(kind);
                case EventTypeFilter.Arming: return kind == PanelEventKind.AreaAllOn || kind == PanelEventKind.AreaPartOn || kind == PanelEventKind.AreaDisarmed;
                case EventTypeFilter.Bypass: return kind == PanelEventKind.PointBypassed || kind == PanelEventKind.PointUnbypassed;
                case EventTypeFilter.PanelConnection: return kind == PanelEventKind.PanelOnline || kind == PanelEventKind.PanelOffline;
                case EventTypeFilter.DoorsAndOutputs: return EventCatalog.IsAboutDoor(kind) || EventCatalog.IsAboutOutput(kind);
                default: return true;
            }
        }

        private static EventRow Day(string text) => new EventRow(true, text, 0, string.Empty, string.Empty, StatusTone.Quiet, string.Empty, string.Empty, string.Empty, string.Empty);

        private static string DayText(DateTime day, DateTime today) =>
            day == today ? "Today"
            : day == today.AddDays(-1) ? "Yesterday"
            : day.ToString("dddd, MMMM d", CultureInfo.InvariantCulture);
    }
}
