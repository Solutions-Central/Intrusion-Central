using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XpIntrusion.Core.Programming
{
    /// <summary>
    /// Values of programming cells to and from text, in the forms <see cref="ColumnKind"/> describes. The
    /// one place that writes them, so a value read from a panel and the same value typed by an operator
    /// always compare equal.
    /// </summary>
    public static class ProgrammingCells
    {
        public static string Bool(bool value) => value ? "true" : "false";

        public static bool IsTrue(string? value) => value == "true";

        public static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

        public static int? ToNumber(string? value) =>
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : (int?)null;

        public static string Time(int hour, int minute) => hour.ToString("00", CultureInfo.InvariantCulture) + ":" + minute.ToString("00", CultureInfo.InvariantCulture);

        public static string MonthDay(int month, int day) =>
            month < 1 || day < 1 ? string.Empty : month.ToString("00", CultureInfo.InvariantCulture) + "-" + day.ToString("00", CultureInfo.InvariantCulture);

        /// <summary>Days in the schema's Mon..Sun order.</summary>
        public static string Days(IEnumerable<DayOfWeek> days)
        {
            var set = new HashSet<DayOfWeek>(days ?? Array.Empty<DayOfWeek>());
            return string.Join(",", Week.Where(set.Contains).Select(d => ProgrammingSchema.DayNames[Array.IndexOf(Week, d)]));
        }

        public static IReadOnlyList<DayOfWeek> ToDays(string? value)
        {
            var list = new List<DayOfWeek>();
            foreach (string part in Split(value))
            {
                int i = IndexOfDay(part);
                if (i >= 0) list.Add(Week[i]);
            }

            return list;
        }

        /// <summary>Numbers ascending, joined with ",".</summary>
        public static string Numbers(IEnumerable<int> numbers) =>
            string.Join(",", (numbers ?? Array.Empty<int>()).Distinct().OrderBy(n => n).Select(Number));

        public static IReadOnlyList<int> ToNumbers(string? value) =>
            Split(value).Select(ToNumber).Where(n => n != null).Select(n => n!.Value).Distinct().OrderBy(n => n).ToList();

        /// <summary>Area levels "area=level", areas ascending, level 0 left out.</summary>
        public static string AreaLevels(IEnumerable<KeyValuePair<int, int>> levels) =>
            string.Join(",", (levels ?? Array.Empty<KeyValuePair<int, int>>()).Where(l => l.Value > 0).OrderBy(l => l.Key).Select(l => Number(l.Key) + "=" + Number(l.Value)));

        public static IReadOnlyDictionary<int, int> ToAreaLevels(string? value, int areas)
        {
            var map = new Dictionary<int, int>();
            foreach (string pair in Split(value))
            {
                if (ProgrammingSchema.TryAreaLevel(pair, areas, out int area, out int level)) map[area] = level;
            }

            return map;
        }

        /// <summary>Dates "MM-dd" ascending.</summary>
        public static string Dates(IEnumerable<(int Month, int Day)> dates) =>
            string.Join(",", (dates ?? Array.Empty<(int, int)>()).Distinct().OrderBy(d => d.Month).ThenBy(d => d.Day).Select(d => MonthDay(d.Month, d.Day)));

        public static IReadOnlyList<(int Month, int Day)> ToDates(string? value)
        {
            var list = new List<(int, int)>();
            foreach (string part in Split(value))
            {
                if (ProgrammingSchema.TryMonthDay(part, out int month, out int day)) list.Add((month, day));
            }

            return list.Distinct().OrderBy(d => d.Item1).ThenBy(d => d.Item2).ToList();
        }

        /// <summary>
        /// The value written the one way it is always written, for comparing what an operator typed with what
        /// a panel holds (" 3, 1" and "1,3" are the same areas). Unreadable text is kept as it is.
        /// </summary>
        public static string Normalize(ColumnKind kind, string? value)
        {
            string v = (value ?? string.Empty).Trim();
            switch (kind)
            {
                case ColumnKind.Areas: return Numbers(ToNumbers(v));
                case ColumnKind.Days: return Days(ToDays(v));
                case ColumnKind.Dates: return Dates(ToDates(v));
                case ColumnKind.AreaLevels: return AreaLevels(ToAreaLevels(v, 255).Select(p => p));
                case ColumnKind.Flags: return string.Join(",", Split(v).Distinct().OrderBy(f => ToNumber(f) ?? int.MaxValue).ThenBy(f => f, StringComparer.Ordinal));
                case ColumnKind.Time: return ProgrammingSchema.TryTime(v, out int h, out int m) ? Time(h, m) : v;
                case ColumnKind.MonthDay: return ProgrammingSchema.TryMonthDay(v, out int mo, out int d) ? MonthDay(mo, d) : v;
                case ColumnKind.Number: return ToNumber(v) is int n ? Number(n) : v;
                case ColumnKind.Boolean: return v.Equals("true", StringComparison.OrdinalIgnoreCase) ? "true" : v.Equals("false", StringComparison.OrdinalIgnoreCase) ? "false" : v;
                default: return value ?? string.Empty;
            }
        }

        private static readonly DayOfWeek[] Week =
        {
            DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday,
        };

        private static int IndexOfDay(string name)
        {
            for (int i = 0; i < ProgrammingSchema.DayNames.Count; i++)
            {
                if (string.Equals(ProgrammingSchema.DayNames[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            }

            return -1;
        }

        private static IEnumerable<string> Split(string? value) =>
            (value ?? string.Empty).Split(',').Select(p => p.Trim()).Where(p => p.Length > 0);
    }
}
