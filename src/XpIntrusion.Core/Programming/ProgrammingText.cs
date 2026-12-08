using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Programming
{
    /// <summary>Names the programming pages show for numbers: areas, authority levels, user groups, output profiles.</summary>
    public sealed class ProgrammingNames
    {
        public static ProgrammingNames None { get; } = new ProgrammingNames(null, null, null, null);

        private readonly IReadOnlyDictionary<int, string> _areas;
        private readonly IReadOnlyDictionary<int, string> _levels;
        private readonly IReadOnlyDictionary<int, string> _groups;
        private readonly IReadOnlyDictionary<int, string> _profiles;

        public ProgrammingNames(IReadOnlyDictionary<int, string>? areas, IReadOnlyDictionary<int, string>? levels, IReadOnlyDictionary<int, string>? groups, IReadOnlyDictionary<int, string>? outputProfiles)
        {
            _areas = areas ?? new Dictionary<int, string>();
            _levels = levels ?? new Dictionary<int, string>();
            _groups = groups ?? new Dictionary<int, string>();
            _profiles = outputProfiles ?? new Dictionary<int, string>();
        }

        /// <summary>The names as a sheet holds them (its Areas, AuthorityLevels, UserGroups and OutputProfiles tables).</summary>
        public static ProgrammingNames From(ProgrammingSheet sheet, IReadOnlyDictionary<int, string>? fallbackAreas = null)
        {
            Dictionary<int, string> Names(ProgrammingTable t) =>
                sheet.Rows(t).Where(r => r.Cell("name").Trim().Length > 0).ToDictionary(r => r.Number, r => r.Cell("name").Trim());
            var areas = Names(ProgrammingTable.Areas);
            if (fallbackAreas != null) foreach (var a in fallbackAreas) if (!areas.ContainsKey(a.Key)) areas[a.Key] = a.Value;
            return new ProgrammingNames(areas, Names(ProgrammingTable.AuthorityLevels), Names(ProgrammingTable.UserGroups), Names(ProgrammingTable.OutputProfiles));
        }

        public IReadOnlyDictionary<int, string> Areas => _areas;

        public IReadOnlyDictionary<int, string> Levels => _levels;

        public IReadOnlyDictionary<int, string> Groups => _groups;

        public IReadOnlyDictionary<int, string> OutputProfiles => _profiles;

        public string Area(int n) => UnitNames.Area(n, _areas.TryGetValue(n, out string? name) ? name : null);

        public string AreaShort(int n) => _areas.TryGetValue(n, out string? name) ? name : "Area " + n;

        public string Level(int n) => _levels.TryGetValue(n, out string? name) ? name : "Level " + n;

        public string Group(int n) => n == 0 ? "No User Group" : _groups.TryGetValue(n, out string? name) ? n + " · " + name : "Group " + n;

        public string OutputProfile(int n) => n == 0 ? "None" : _profiles.TryGetValue(n, out string? name) ? n + " · " + name : "Profile " + n;
    }

    /// <summary>
    /// Turns a cell's value (as <see cref="ColumnKind"/> writes it) into the words the tables show, and what
    /// an operator types or pastes back into a value. Pure, so it is tested without the screens.
    /// </summary>
    public static class ProgrammingText
    {
        private static readonly string[] Months = CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedMonthNames;

        /// <summary>True for columns that are edited in a box of their own rather than in the cell.</summary>
        public static bool NeedsEditor(ProgrammingColumn column) =>
            column.Kind == ColumnKind.Secret || column.Kind == ColumnKind.Flags || column.Kind == ColumnKind.Days
            || column.Kind == ColumnKind.Areas || column.Kind == ColumnKind.AreaLevels || column.Kind == ColumnKind.Dates;

        /// <summary>The choices a cell offers in a drop-down, or null when it is typed into.</summary>
        public static IReadOnlyList<ProgrammingChoice>? Options(ProgrammingColumn column, ProgrammingNames names, ProgrammingSchema.Limits limits)
        {
            switch (column.Kind)
            {
                case ColumnKind.Boolean:
                    return new[] { new ProgrammingChoice("true", "Yes"), new ProgrammingChoice("false", "No") };
                case ColumnKind.Choice:
                    return column.Choices;
                case ColumnKind.Number when column.Key == "group":
                    return Enumerable.Range(column.Min, Math.Max(0, column.Max - column.Min + 1))
                        .Select(n => new ProgrammingChoice(n.ToString(CultureInfo.InvariantCulture), names.Group(n))).ToList();
                case ColumnKind.Number when column.Key == "profile" && column.Source != ColumnSource.PanelReadOnly:
                    return Enumerable.Range(0, limits.OutputProfiles + 1)
                        .Select(n => new ProgrammingChoice(n.ToString(CultureInfo.InvariantCulture), names.OutputProfile(n))).ToList();
                default:
                    return null;
            }
        }

        private static bool IsHolidayLists(ProgrammingColumn column) => column.Key == "holidays";

        /// <summary>The words a table shows for a value.</summary>
        public static string Display(ProgrammingColumn column, string? value, ProgrammingNames names)
        {
            value ??= string.Empty;
            switch (column.Kind)
            {
                case ColumnKind.Secret:
                    return value.Length > 0 ? "New Passcode" : "••••••";
                case ColumnKind.Boolean:
                    return value == "true" ? "Yes" : value == "false" ? "No" : value;
                case ColumnKind.Choice:
                    return column.Choices?.FirstOrDefault(c => c.Value == value)?.Label ?? value;
                case ColumnKind.Flags:
                    if (value.Length == 0) return "Nothing";
                    return string.Join(", ", value.Split(',').Select(v => column.Choices?.FirstOrDefault(c => c.Value == v)?.Label ?? v));
                case ColumnKind.Number:
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return value;
                    if (column.Key == "group") return names.Group(n);
                    if (column.Key == "area") return names.Area(n);
                    if (column.Key == "profile" && column.Source != ColumnSource.PanelReadOnly) return names.OutputProfile(n);
                    return value;
                case ColumnKind.Days:
                    return Days(value);
                case ColumnKind.MonthDay:
                    return value.Length == 0 ? "—" : MonthDay(value);
                case ColumnKind.Dates:
                    if (value.Length == 0) return "No Dates";
                    var dates = value.Split(',');
                    return (dates.Length == 1 ? "1 date: " : dates.Length + " dates: ") + string.Join(", ", dates.Select(MonthDay));
                case ColumnKind.Areas:
                    if (value.Length == 0) return "None";
                    return string.Join(", ", value.Split(',').Select(a => int.TryParse(a, out int x)
                        ? (IsHolidayLists(column) ? "List " + x : names.AreaShort(x)) : a));
                case ColumnKind.AreaLevels:
                    return AreaLevels(value, names);
                default:
                    return value;
            }
        }

        /// <summary>The longer words a cell's tooltip shows, where the table's words are shortened.</summary>
        public static string Detail(ProgrammingColumn column, string? value, ProgrammingNames names)
        {
            value ??= string.Empty;
            if (column.Kind == ColumnKind.AreaLevels)
            {
                var pairs = Pairs(value);
                return pairs.Count == 0 ? "No access in any area" : string.Join("\n", pairs.Select(p => names.AreaShort(p.Area) + ": " + names.Level(p.Level)));
            }

            return Display(column, value, names);
        }

        private static string Days(string value)
        {
            if (value.Length == 0) return "No Days";
            var days = value.Split(',').ToList();
            var names = ProgrammingSchema.DayNames;
            if (days.Count == 7) return "Every Day";
            if (days.SequenceEqual(names.Take(5))) return "Mon–Fri";
            if (days.SequenceEqual(names.Skip(5))) return "Sat, Sun";

            // Runs of three or more days in a row read as a range.
            var index = days.Select(d => names.ToList().IndexOf(d)).Where(i => i >= 0).OrderBy(i => i).ToList();
            var parts = new List<string>();
            for (int i = 0; i < index.Count;)
            {
                int j = i;
                while (j + 1 < index.Count && index[j + 1] == index[j] + 1) j++;
                parts.Add(j - i >= 2 ? names[index[i]] + "–" + names[index[j]] : string.Join(", ", index.Skip(i).Take(j - i + 1).Select(k => names[k])));
                i = j + 1;
            }

            return string.Join(", ", parts);
        }

        private static string MonthDay(string value) =>
            ProgrammingSchema.TryMonthDay(value, out int month, out int day) ? Months[month - 1] + " " + day : value;

        private static string AreaLevels(string value, ProgrammingNames names)
        {
            var pairs = Pairs(value);
            if (pairs.Count == 0) return "No Access";
            var levels = pairs.Select(p => p.Level).Distinct().ToList();
            if (levels.Count == 1 && pairs.Count > 1 && names.Areas.Count > 0 && pairs.Count >= names.Areas.Count) return "All Areas: " + names.Level(levels[0]);
            return string.Join(", ", pairs.Select(p => names.AreaShort(p.Area) + ": L" + p.Level));
        }

        /// <summary>The area=level pairs of an AreaLevels value, ascending by area; pairs that cannot be read are left out.</summary>
        public static IReadOnlyList<(int Area, int Level)> Pairs(string? value)
        {
            var pairs = new List<(int, int)>();
            foreach (string p in (value ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (ProgrammingSchema.TryAreaLevel(p.Trim(), 64, out int area, out int level)) pairs.Add((area, level));
            }

            return pairs.OrderBy(p => p.Item1).ToList();
        }

        /// <summary>Writes area=level pairs as an AreaLevels value (level 0 left out).</summary>
        public static string AreaLevelsValue(IEnumerable<(int Area, int Level)> pairs) =>
            string.Join(",", pairs.Where(p => p.Level > 0).OrderBy(p => p.Area).Select(p => p.Area.ToString(CultureInfo.InvariantCulture) + "=" + p.Level.ToString(CultureInfo.InvariantCulture)));

        /// <summary>Writes days (any order) as a Days value, Mon to Sun.</summary>
        public static string DaysValue(IEnumerable<string> days)
        {
            var set = new HashSet<string>(days, StringComparer.OrdinalIgnoreCase);
            return string.Join(",", ProgrammingSchema.DayNames.Where(set.Contains));
        }

        /// <summary>Writes numbers as an Areas value, ascending, each once.</summary>
        public static string NumbersValue(IEnumerable<int> numbers) =>
            string.Join(",", numbers.Distinct().OrderBy(n => n).Select(n => n.ToString(CultureInfo.InvariantCulture)));

        /// <summary>Writes month-days as a Dates value, ascending, each once.</summary>
        public static string DatesValue(IEnumerable<(int Month, int Day)> dates) =>
            string.Join(",", dates.Distinct().OrderBy(d => d.Month).ThenBy(d => d.Day).Select(d => d.Month.ToString("00", CultureInfo.InvariantCulture) + "-" + d.Day.ToString("00", CultureInfo.InvariantCulture)));

        /// <summary>
        /// What an operator typed or pasted, as the column's value. Words the tables show are taken back
        /// ("Yes", "Mon–Fri", "Dec 25", an area's name, a choice's label). Text that cannot be read is
        /// returned trimmed as it is, so the column's Problem says what is wrong with it.
        /// </summary>
        public static string Parse(ProgrammingColumn column, string? typed, ProgrammingNames names)
        {
            string text = (typed ?? string.Empty).Trim();
            switch (column.Kind)
            {
                case ColumnKind.Text:
                case ColumnKind.Secret:
                    return typed ?? string.Empty;
                case ColumnKind.Boolean:
                    switch (text.ToLowerInvariant())
                    {
                        case "yes": case "y": case "on": case "true": case "1": return "true";
                        case "no": case "n": case "off": case "false": case "0": return "false";
                        default: return text;
                    }

                case ColumnKind.Choice:
                    return column.Choices?.FirstOrDefault(c => string.Equals(c.Value, text, StringComparison.OrdinalIgnoreCase) || string.Equals(c.Label, text, StringComparison.OrdinalIgnoreCase))?.Value ?? text;
                case ColumnKind.Flags:
                    if (text.Length == 0 || text.Equals("Nothing", StringComparison.OrdinalIgnoreCase)) return string.Empty;
                    var picked = text.Split(',').Select(s => s.Trim())
                        .Select(s => column.Choices?.FirstOrDefault(c => string.Equals(c.Value, s, StringComparison.OrdinalIgnoreCase) || string.Equals(c.Label, s, StringComparison.OrdinalIgnoreCase))?.Value ?? s)
                        .ToList();
                    return column.Choices == null ? string.Join(",", picked) : string.Join(",", column.Choices.Where(c => picked.Contains(c.Value)).Select(c => c.Value).Concat(picked.Where(p => column.Choices.All(c => c.Value != p))));
                case ColumnKind.Number:
                    if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return n.ToString(CultureInfo.InvariantCulture);
                    var named = Options(column, names, ProgrammingSchema.Limits.B9512G)?.FirstOrDefault(c => string.Equals(c.Label, text, StringComparison.OrdinalIgnoreCase));
                    if (named != null) return named.Value;
                    int dot = text.IndexOf('·');
                    return dot > 0 && int.TryParse(text.Substring(0, dot).Trim(), out int lead) ? lead.ToString(CultureInfo.InvariantCulture) : text;
                case ColumnKind.Time:
                    return Time(text);
                case ColumnKind.MonthDay:
                    if (text.Length == 0 || text == "—") return string.Empty;
                    return MonthDayValue(text) ?? text;
                case ColumnKind.Dates:
                    if (text.Length == 0 || text.Equals("No Dates", StringComparison.OrdinalIgnoreCase)) return string.Empty;
                    int colon = text.IndexOf(':');
                    if (colon >= 0 && text.Substring(0, colon).IndexOf("date", StringComparison.OrdinalIgnoreCase) >= 0) text = text.Substring(colon + 1);
                    var parts = text.Split(',').Select(s => MonthDayValue(s.Trim())).ToList();
                    return parts.All(p => p != null)
                        ? DatesValue(parts.Select(p => (int.Parse(p!.Substring(0, 2), CultureInfo.InvariantCulture), int.Parse(p.Substring(3, 2), CultureInfo.InvariantCulture))))
                        : text;
                case ColumnKind.Days:
                    return DaysParse(text);
                case ColumnKind.Areas:
                    if (text.Length == 0 || text.Equals("None", StringComparison.OrdinalIgnoreCase)) return string.Empty;
                    var numbers = new List<int>();
                    foreach (string part in text.Split(',').Select(s => s.Trim()))
                    {
                        string bare = part.StartsWith("List ", StringComparison.OrdinalIgnoreCase) ? part.Substring(5) : part.StartsWith("Area ", StringComparison.OrdinalIgnoreCase) ? part.Substring(5) : part;
                        if (int.TryParse(bare, out int x)) numbers.Add(x);
                        else if (names.Areas.FirstOrDefault(a => string.Equals(a.Value, part, StringComparison.OrdinalIgnoreCase)) is var hit && hit.Value != null) numbers.Add(hit.Key);
                        else return text;
                    }

                    return NumbersValue(numbers);
                case ColumnKind.AreaLevels:
                    return AreaLevelsParse(text, names);
                default:
                    return text;
            }
        }

        private static string Time(string text)
        {
            string t = text.Replace('.', ':');
            if (t.Length > 0 && t.All(char.IsDigit) && (t.Length == 3 || t.Length == 4)) t = t.Substring(0, t.Length - 2) + ":" + t.Substring(t.Length - 2);
            string[] parts = t.Split(':');
            if (parts.Length == 2 && int.TryParse(parts[0], out int h) && int.TryParse(parts[1], out int m) && h >= 0 && h <= 23 && m >= 0 && m <= 59)
            {
                return h.ToString("00", CultureInfo.InvariantCulture) + ":" + m.ToString("00", CultureInfo.InvariantCulture);
            }

            return text;
        }

        private static string? MonthDayValue(string text)
        {
            if (ProgrammingSchema.TryMonthDay(text, out int month, out int day))
            {
                return month.ToString("00", CultureInfo.InvariantCulture) + "-" + day.ToString("00", CultureInfo.InvariantCulture);
            }

            string[] parts = text.Split(new[] { ' ', '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2)
            {
                int m = Array.FindIndex(Months, x => x.Length > 0 && x.Equals(parts[0], StringComparison.OrdinalIgnoreCase)) + 1;
                if (m == 0) int.TryParse(parts[0], out m);
                if (int.TryParse(parts[1], out int d)) return MonthDayValue(m.ToString("00", CultureInfo.InvariantCulture) + "-" + d.ToString("00", CultureInfo.InvariantCulture)) is string ok && m > 0 ? ok : null;
            }

            return null;
        }

        private static string DaysParse(string text)
        {
            if (text.Length == 0 || text.Equals("No Days", StringComparison.OrdinalIgnoreCase)) return string.Empty;
            if (text.Equals("Every Day", StringComparison.OrdinalIgnoreCase)) return string.Join(",", ProgrammingSchema.DayNames);
            var names = ProgrammingSchema.DayNames.ToList();
            var picked = new List<string>();
            foreach (string part in text.Split(',').Select(s => s.Trim()))
            {
                string[] range = part.Split(new[] { '–', '-' }, StringSplitOptions.RemoveEmptyEntries);
                if (range.Length == 2)
                {
                    int a = names.FindIndex(d => d.Equals(range[0].Trim(), StringComparison.OrdinalIgnoreCase));
                    int b = names.FindIndex(d => d.Equals(range[1].Trim(), StringComparison.OrdinalIgnoreCase));
                    if (a < 0 || b < a) return text;
                    picked.AddRange(names.Skip(a).Take(b - a + 1));
                }
                else
                {
                    string? day = names.FirstOrDefault(d => d.Equals(part, StringComparison.OrdinalIgnoreCase) || (part.Length > 3 && part.StartsWith(d, StringComparison.OrdinalIgnoreCase)));
                    if (day == null) return text;
                    picked.Add(day);
                }
            }

            return DaysValue(picked);
        }

        private static string AreaLevelsParse(string text, ProgrammingNames names)
        {
            if (text.Length == 0 || text.Equals("No Access", StringComparison.OrdinalIgnoreCase)) return string.Empty;
            if (text.IndexOf('=') > 0)
            {
                var direct = Pairs(text);
                return direct.Count == text.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Length ? AreaLevelsValue(direct) : text;
            }

            if (text.StartsWith("All Areas:", StringComparison.OrdinalIgnoreCase))
            {
                int? level = Level(text.Substring(10).Trim(), names);
                return level == null || names.Areas.Count == 0 ? text : AreaLevelsValue(names.Areas.Keys.Select(a => (a, level.Value)));
            }

            var pairs = new List<(int, int)>();
            foreach (string part in text.Split(','))
            {
                int colon = part.LastIndexOf(':');
                if (colon <= 0) return text;
                string areaText = part.Substring(0, colon).Trim();
                int? level = Level(part.Substring(colon + 1).Trim(), names);
                int area = int.TryParse(areaText, out int a) ? a : names.Areas.FirstOrDefault(x => string.Equals(x.Value, areaText, StringComparison.OrdinalIgnoreCase)).Key;
                if (level == null || area <= 0) return text;
                pairs.Add((area, level.Value));
            }

            return AreaLevelsValue(pairs);
        }

        private static int? Level(string text, ProgrammingNames names)
        {
            string t = text.StartsWith("L", StringComparison.OrdinalIgnoreCase) && text.Length > 1 && char.IsDigit(text[1]) ? text.Substring(1) : text;
            if (int.TryParse(t, out int n) && n >= 1 && n <= 15) return n;
            var hit = names.Levels.FirstOrDefault(l => string.Equals(l.Value, text, StringComparison.OrdinalIgnoreCase));
            return hit.Value != null ? hit.Key : (int?)null;
        }

        /// <summary>Splits text copied from a spreadsheet into rows of cells (tab between cells, a line per row).</summary>
        public static IReadOnlyList<string[]> SplitPaste(string? text)
        {
            var lines = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
            return lines.Select(l => l.Split('\t')).ToList();
        }
    }
}
