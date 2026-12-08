using System;
using System.Collections.Generic;
using System.Linq;

namespace XpIntrusion.Core.Programming
{
    /// <summary>
    /// The programming tables of a panel, as the Workspace shows them (one tab each) and as changes to a
    /// panel name them. The order is the tab order.
    /// </summary>
    public enum ProgrammingTable
    {
        Areas,
        Points,
        Doors,
        Outputs,
        OutputProfiles,
        Users,
        Cards,
        UserGroups,
        AuthorityLevels,
        Schedules,
        UserGroupWindows,
        OpenCloseWindows,
        Holidays,
        CustomFunctions,
    }

    /// <summary>Where a column's value comes from and who can change it.</summary>
    public enum ColumnSource
    {
        /// <summary>Kept in the panel and changed from XProtect over the automation connection.</summary>
        Panel,

        /// <summary>Kept in the panel, read by XProtect, changed only at the panel or in RPS.</summary>
        PanelReadOnly,

        /// <summary>Kept by XProtect (device type, cameras): not in the panel at all.</summary>
        XProtect,
    }

    /// <summary>How a column's value is written as text, in edits and in a sheet's cells.</summary>
    public enum ColumnKind
    {
        /// <summary>Plain text up to <see cref="ProgrammingColumn.MaxLength"/> characters.</summary>
        Text,

        /// <summary>A passcode: only ever written, never read back, shown or logged. Digits.</summary>
        Secret,

        /// <summary>A whole number from <see cref="ProgrammingColumn.Min"/> to <see cref="ProgrammingColumn.Max"/>, invariant culture.</summary>
        Number,

        /// <summary>"true" or "false".</summary>
        Boolean,

        /// <summary>One of <see cref="ProgrammingColumn.Choices"/>, by its value (not its label).</summary>
        Choice,

        /// <summary>Several of <see cref="ProgrammingColumn.Choices"/>, values joined with ",", in the choices' order; "" for none.</summary>
        Flags,

        /// <summary>Days of the week, "Mon,Tue,Wed,Thu,Fri,Sat,Sun" order, joined with ","; "" for none.</summary>
        Days,

        /// <summary>A time of day "HH:mm", 24-hour.</summary>
        Time,

        /// <summary>A month and day "MM-dd" (no year: the panel repeats it every year); "" for none.</summary>
        MonthDay,

        /// <summary>Areas, by number, joined with ","; "" for none.</summary>
        Areas,

        /// <summary>
        /// An authority level per area: "area=level" pairs joined with ",", areas ascending, level 0 meaning no
        /// access (left out). For example "1=3,2=3,4=1".
        /// </summary>
        AreaLevels,

        /// <summary>Dates of a holiday list: "MM-dd" joined with ",", ascending; "" for none.</summary>
        Dates,
    }

    /// <summary>One choice of a Choice or Flags column.</summary>
    public sealed record ProgrammingChoice(string Value, string Label);

    /// <summary>One column of a programming table.</summary>
    /// <param name="Key">The name edits use for it. Stable: never change one once released.</param>
    /// <param name="Label">The heading, in Title Case.</param>
    /// <param name="AllowEmpty">"" is a valid value (nothing set), for a Number column that may be blank such as a card number.</param>
    public sealed record ProgrammingColumn(
        string Key,
        string Label,
        ColumnKind Kind,
        ColumnSource Source,
        int MaxLength = 0,
        int Min = 0,
        int Max = 0,
        IReadOnlyList<ProgrammingChoice>? Choices = null,
        bool AllowEmpty = false)
    {
        public bool IsEditable => Source != ColumnSource.PanelReadOnly;

        /// <summary>Why a value cannot be used for this column, or null when it can.</summary>
        public string? Problem(string? value)
        {
            if (value is null) return Label + " is missing.";
            if (AllowEmpty && value.Length == 0) return null;
            switch (Kind)
            {
                case ColumnKind.Text:
                    return MaxLength > 0 && value.Length > MaxLength ? Label + " can be at most " + MaxLength + " characters." : null;
                case ColumnKind.Secret:
                    return value.Length < Math.Max(1, Min) || value.Length > Math.Max(Min, Max) || !value.All(char.IsDigit)
                        ? Label + " must be " + Min + " to " + Max + " digits." : null;
                case ColumnKind.Number:
                    return int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n) && n >= Min && n <= Max
                        ? null : Label + " must be a number from " + Min + " to " + Max + ".";
                case ColumnKind.Boolean:
                    return value == "true" || value == "false" ? null : Label + " must be true or false.";
                case ColumnKind.Choice:
                    return Choices != null && Choices.Any(c => c.Value == value) ? null : Label + " is not one of its choices.";
                case ColumnKind.Flags:
                    return value.Length == 0 || (Choices != null && value.Split(',').Select(s => s.Trim()).All(v => Choices.Any(c => c.Value == v))) ? null : Label + " has a value that is not one of its choices.";
                case ColumnKind.Days:
                    return value.Length == 0 || value.Split(',').Select(s => s.Trim()).All(d => ProgrammingSchema.DayNames.Contains(d)) ? null : Label + " has a day that is not Mon to Sun.";
                case ColumnKind.Time:
                    return ProgrammingSchema.TryTime(value, out _, out _) ? null : Label + " must be a time like 07:30.";
                case ColumnKind.MonthDay:
                    return value.Length == 0 || ProgrammingSchema.TryMonthDay(value, out _, out _) ? null : Label + " must be a date like 12-25.";
                case ColumnKind.Dates:
                    return value.Length == 0 || value.Split(',').Select(s => s.Trim()).All(d => ProgrammingSchema.TryMonthDay(d, out _, out _)) ? null : Label + " has a date that is not like 12-25.";
                case ColumnKind.Areas:
                    return value.Length == 0 || value.Split(',').Select(s => s.Trim()).All(a => int.TryParse(a, out int x) && x >= 1 && x <= Math.Max(1, Max)) ? null : Label + " has an area that is out of range.";
                case ColumnKind.AreaLevels:
                    return value.Length == 0 || value.Split(',').Select(s => s.Trim()).All(p => ProgrammingSchema.TryAreaLevel(p, Max, out _, out _)) ? null : Label + " must be pairs like 1=3,2=3.";
                default:
                    return null;
            }
        }
    }

    /// <summary>One programming table: its columns and what its rows are numbered by.</summary>
    /// <param name="RowLabel">What a row is ("Point", "User", "Schedule"): the first column's heading.</param>
    /// <param name="CanAdd">Rows can be added and removed (users, cards); otherwise every row always exists.</param>
    public sealed record ProgrammingTableInfo(ProgrammingTable Table, string Label, string RowLabel, bool CanAdd, IReadOnlyList<ProgrammingColumn> Columns)
    {
        public ProgrammingColumn? Column(string key) => Columns.FirstOrDefault(c => c.Key == key);
    }

    /// <summary>
    /// One change to one cell of a panel's programming, or the adding or removing of a row. Before is what the
    /// operator saw, so the Event Server can refuse a change made against programming that has since changed at
    /// the panel. A Secret column's values are never carried in Before and never logged.
    /// </summary>
    /// <param name="Column">The column's key; null for adding (After "add") or removing (After "remove") a row.</param>
    public sealed record ProgrammingEdit(ProgrammingTable Table, int Row, string? Column, string? Before, string? After)
    {
        public bool IsAddRow => Column is null && After == "add";

        public bool IsRemoveRow => Column is null && After == "remove";

        /// <summary>The edit as it may be written to a log: a secret's value is left out.</summary>
        public string ForLog(ProgrammingColumn? column) =>
            Table + " " + Row + (Column is null ? " " + After : " " + Column + ": " + (column?.Kind == ColumnKind.Secret || Column == "passcode" ? "(new passcode)" : (Before ?? "") + " -> " + (After ?? "")));

        /// <summary>Records print every member; a passcode's value is never one of them.</summary>
        private bool PrintMembers(System.Text.StringBuilder builder)
        {
            bool secret = Column == "passcode";
            builder.Append("Table = ").Append(Table).Append(", Row = ").Append(Row).Append(", Column = ").Append(Column)
                .Append(", Before = ").Append(secret ? "(hidden)" : Before).Append(", After = ").Append(secret ? "(hidden)" : After);
            return true;
        }
    }

    /// <summary>A set of edits to one panel, sent together after Review and Send.</summary>
    public sealed record ProgrammingChangeRequest(string RequestId, Guid PanelId, IReadOnlyList<ProgrammingEdit> Edits);

    /// <summary>What became of one edit: done and confirmed by reading the panel back, or refused with a reason in plain words.</summary>
    public sealed record ProgrammingEditResult(ProgrammingEdit Edit, bool Done, string? Refusal);

    /// <summary>The answer to a <see cref="ProgrammingChangeRequest"/>, in the same order as its edits.</summary>
    public sealed record ProgrammingChangeReply(string RequestId, IReadOnlyList<ProgrammingEditResult> Results);

    /// <summary>One row of a programming table: its number and each column's value as text (see <see cref="ColumnKind"/>).</summary>
    public sealed record ProgrammingRow(int Number, IReadOnlyDictionary<string, string> Cells)
    {
        public string Cell(string key) => Cells.TryGetValue(key, out string? v) ? v : string.Empty;
    }

    /// <summary>A panel's programming as tables of rows, as read from the panel (and XProtect's own columns).</summary>
    /// <param name="ReadAt">When the panel was read; null when it has not been read yet.</param>
    public sealed record ProgrammingSheet(Guid PanelId, DateTimeOffset? ReadAt, IReadOnlyDictionary<ProgrammingTable, IReadOnlyList<ProgrammingRow>> Tables)
    {
        public IReadOnlyList<ProgrammingRow> Rows(ProgrammingTable table) => Tables.TryGetValue(table, out var rows) ? rows : Array.Empty<ProgrammingRow>();
    }

    /// <summary>The tables and their columns. Column keys are what edits name, so they never change.</summary>
    public static class ProgrammingSchema
    {
        public static readonly IReadOnlyList<string> DayNames = new[] { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

        /// <summary>The schedule functions the automation connection can set.</summary>
        public static readonly IReadOnlyList<ProgrammingChoice> ScheduleFunctions = new[]
        {
            new ProgrammingChoice("1", "All On (Delay)"),
            new ProgrammingChoice("2", "All On (Instant)"),
            new ProgrammingChoice("3", "Part On (Delay)"),
            new ProgrammingChoice("4", "Part On (Instant)"),
            new ProgrammingChoice("5", "Disarm"),
        };

        /// <summary>
        /// Card formats as the panel reports them. The panel's global access setting decides the format;
        /// it cannot be changed per card (Set User Information only uses it to lay out the card data).
        /// </summary>
        public static readonly IReadOnlyList<ProgrammingChoice> CardTypes = new[]
        {
            new ProgrammingChoice("26", "26-Bit"),
            new ProgrammingChoice("37", "37-Bit"),
            new ProgrammingChoice("37s", "37-Bit With Site Code"),
            new ProgrammingChoice("35", "35-Bit Corporate 1000"),
            new ProgrammingChoice("32", "32-Bit MIFARE Classic"),
        };

        /// <summary>
        /// What an authority level can allow, by the panel's own permission number (values "1" to "105").
        /// Permissions the panel marks unused, and those only other panel families have, are left out.
        /// Silence Bells (20) and Bell Test (25) are always on at a B/G panel.
        /// </summary>
        public static readonly IReadOnlyList<ProgrammingChoice> AuthorityPermissions = Permissions(
            (1, "Arm All Areas With Passcode"), (2, "Force Arm"), (3, "Disarm All Areas With Passcode"), (5, "Go to Area"), (6, "Disarm Area"),
            (7, "Keyfob Disarm or Perimeter Partial"), (8, "All On Instant"), (9, "All On Delay"), (10, "Part On Instant"), (11, "Part On Delay"),
            (12, "Watch Mode"), (13, "Firmware Update"), (14, "View Point Status"), (15, "View Event Memory"), (16, "View Area Status"),
            (17, "Keyfob Arm"), (18, "Bypass a Point"), (19, "Unbypass a Point"), (20, "Silence Bells"), (21, "Reset Sensors"),
            (22, "Change Outputs"), (23, "Silence Functions"), (24, "Intrusion Walk Test"), (25, "Bell Test"), (26, "Send Test or Status Report"),
            (28, "Change Keypad Display"), (29, "Change Date and Time"), (30, "Change Passcodes"), (31, "Add Users"), (32, "Delete Users"),
            (33, "Change Schedules"), (35, "Extend Close"), (36, "Manual Fire Alarm"), (37, "Manual Panic Alarm"), (38, "Remote Programming"),
            (40, "Show Firmware Versions"), (41, "Keypad Programming"), (42, "View Event Log"), (44, "Fire Walk Test"), (45, "Invisible Walk Test"),
            (46, "Service Walk Test"), (47, "Send Area Openings and Closings"), (48, "Send Perimeter Openings and Closings"), (49, "Send Restricted Openings"),
            (50, "Send Restricted Closings"), (51, "Send Duress"),
            (52, "Custom Function 1"), (53, "Custom Function 2"), (54, "Custom Function 3"), (55, "Custom Function 4"), (56, "Custom Function 5"),
            (57, "Custom Function 6"), (58, "Custom Function 7"), (59, "Custom Function 8"), (60, "Custom Function 9"), (61, "Custom Function 10"),
            (62, "Custom Function 11"), (63, "Custom Function 12"), (64, "Custom Function 13"), (65, "Custom Function 14"), (66, "Custom Function 15"),
            (67, "Custom Function 16"), (68, "Cycle Door"), (69, "Unlock Door"), (70, "Secure Door"), (72, "Grant Access While All On"),
            (73, "Grant Access While Part On"), (74, "Grant Access While Disarmed"), (75, "Disarm Area With Card"), (76, "Disarm Interior Only"),
            (77, "Run Custom Function While Armed"), (78, "Run Custom Function While Disarmed"), (80, "Service Menu"), (81, "Stay 1 Arm"),
            (82, "Stay 2 Arm"), (83, "Away Arm"), (87, "Authenticated User"),
            (88, "Custom Function 17"), (89, "Custom Function 18"), (90, "Custom Function 19"), (91, "Custom Function 20"), (92, "Custom Function 21"),
            (93, "Custom Function 22"), (94, "Custom Function 23"), (95, "Custom Function 24"), (96, "Custom Function 25"), (97, "Custom Function 26"),
            (98, "Custom Function 27"), (99, "Custom Function 28"), (100, "Custom Function 29"), (101, "Custom Function 30"), (102, "Custom Function 31"),
            (103, "Custom Function 32"), (104, "Authorize the Installer"), (105, "One-Time Disarm"));

        private static IReadOnlyList<ProgrammingChoice> Permissions(params (int Number, string Label)[] list) =>
            list.Select(p => new ProgrammingChoice(p.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), p.Label)).ToList();

        /// <summary>Rows of the Custom Functions table are 1 to 32; the panel numbers them from this one.</summary>
        public const int FirstCustomFunction = 128;

        /// <summary>The panel's model limits (from Request Panel Capacities) that bound numbers in the columns.</summary>
        public sealed record Limits(int Areas, int UserGroups, int AuthorityLevels, int OutputProfiles, int HolidayLists)
        {
            public static Limits B9512G { get; } = new Limits(32, 32, 15, 63, 8);

            /// <summary>The highest user number the panel has (user 0 is the installer's).</summary>
            public int MaxUser { get; init; } = 2000;
        }

        public static IReadOnlyList<ProgrammingTableInfo> Tables(Limits limits)
        {
            if (limits is null) throw new ArgumentNullException(nameof(limits));
            var ro = ColumnSource.PanelReadOnly;
            var p = ColumnSource.Panel;
            var x = ColumnSource.XProtect;
            return new[]
            {
                new ProgrammingTableInfo(ProgrammingTable.Areas, "Areas", "Area", false, new[]
                {
                    new ProgrammingColumn("name", "Name", ColumnKind.Text, p, MaxLength: 32),
                }),
                new ProgrammingTableInfo(ProgrammingTable.Points, "Points", "Point", false, new[]
                {
                    new ProgrammingColumn("name", "Name", ColumnKind.Text, p, MaxLength: 32),
                    new ProgrammingColumn("area", "Area", ColumnKind.Number, ro, Min: 1, Max: limits.Areas),
                    new ProgrammingColumn("profile", "Point Profile", ColumnKind.Number, ro, Min: 0, Max: 255),
                    new ProgrammingColumn("bypassable", "Bypassable", ColumnKind.Boolean, ro),
                    new ProgrammingColumn("deviceType", "Device Type", ColumnKind.Text, x),
                    new ProgrammingColumn("cameras", "Cameras", ColumnKind.Text, x),
                }),
                new ProgrammingTableInfo(ProgrammingTable.Doors, "Doors", "Door", false, new[]
                {
                    new ProgrammingColumn("name", "Name", ColumnKind.Text, p, MaxLength: 32),
                }),
                new ProgrammingTableInfo(ProgrammingTable.Outputs, "Outputs", "Output", false, new[]
                {
                    new ProgrammingColumn("name", "Name", ColumnKind.Text, p, MaxLength: 32),
                    new ProgrammingColumn("profile", "Output Profile", ColumnKind.Number, p, Min: 0, Max: limits.OutputProfiles),
                }),
                new ProgrammingTableInfo(ProgrammingTable.OutputProfiles, "Output Profiles", "Profile", false, new[]
                {
                    new ProgrammingColumn("name", "Name", ColumnKind.Text, p, MaxLength: 32),
                }),
                new ProgrammingTableInfo(ProgrammingTable.Users, "Users", "User", true, new[]
                {
                    new ProgrammingColumn("name", "Name", ColumnKind.Text, p, MaxLength: 16),
                    new ProgrammingColumn("passcode", "Passcode", ColumnKind.Secret, p, Min: 3, Max: 6),
                    new ProgrammingColumn("group", "User Group", ColumnKind.Number, p, Min: 0, Max: limits.UserGroups),
                    new ProgrammingColumn("levels", "Authority by Area", ColumnKind.AreaLevels, p, Max: limits.Areas),
                }),
                // One row per user (its number): cards and fobs belong to a user, so rows come and go with Users.
                // siteCode and cardNumber are "" for no card; fob is 8 hexadecimal digits, "" for none.
                new ProgrammingTableInfo(ProgrammingTable.Cards, "Cards and Fobs", "User", false, new[]
                {
                    new ProgrammingColumn("cardType", "Card Type", ColumnKind.Choice, ro, Choices: CardTypes),
                    new ProgrammingColumn("siteCode", "Site Code", ColumnKind.Number, p, Min: 0, Max: 255, AllowEmpty: true),
                    new ProgrammingColumn("cardNumber", "Card Number", ColumnKind.Number, p, Min: 0, Max: 65535, AllowEmpty: true),
                    new ProgrammingColumn("fob", "Wireless Fob ID", ColumnKind.Text, p, MaxLength: 8),
                }),
                new ProgrammingTableInfo(ProgrammingTable.UserGroups, "User Groups", "Group", false, new[]
                {
                    new ProgrammingColumn("name", "Name", ColumnKind.Text, p, MaxLength: 32),
                }),
                // Level 15 is the installer's: read, never changed. Allows holds AuthorityPermissions values.
                new ProgrammingTableInfo(ProgrammingTable.AuthorityLevels, "Authority Levels", "Level", false, new[]
                {
                    new ProgrammingColumn("name", "Name", ColumnKind.Text, p, MaxLength: 32),
                    new ProgrammingColumn("allows", "Allows", ColumnKind.Flags, p, Choices: AuthorityPermissions),
                }),

                // What a schedule does and for which areas the automation connection cannot read or set
                // (only in the panel's configuration elements, whose commands are not documented): those
                // two columns are always "" and set in RPS. When it runs is read and set here.
                new ProgrammingTableInfo(ProgrammingTable.Schedules, "Schedules", "Schedule", false, new[]
                {
                    new ProgrammingColumn("enabled", "On", ColumnKind.Boolean, p),
                    new ProgrammingColumn("function", "What It Does", ColumnKind.Choice, ro, Choices: ScheduleFunctions),
                    new ProgrammingColumn("areas", "Areas", ColumnKind.Areas, ro, Max: limits.Areas),
                    new ProgrammingColumn("days", "Days", ColumnKind.Days, p),
                    new ProgrammingColumn("date", "Date", ColumnKind.MonthDay, p),
                    new ProgrammingColumn("time", "Time", ColumnKind.Time, p),
                    new ProgrammingColumn("holidays", "Holiday Lists", ColumnKind.Areas, p, Max: limits.HolidayLists),
                    new ProgrammingColumn("skipHolidays", "Not on Holidays", ColumnKind.Boolean, p),
                    new ProgrammingColumn("keypadEditable", "Changeable at Keypad", ColumnKind.Boolean, p),
                }),

                // A window is on when its times are set: "On" false clears them (00:00 to 00:00).
                new ProgrammingTableInfo(ProgrammingTable.UserGroupWindows, "User Group Windows", "Window", false, new[]
                {
                    new ProgrammingColumn("enabled", "On", ColumnKind.Boolean, p),
                    new ProgrammingColumn("group", "User Group", ColumnKind.Number, p, Min: 1, Max: limits.UserGroups),
                    new ProgrammingColumn("days", "Days", ColumnKind.Days, p),
                    new ProgrammingColumn("start", "From", ColumnKind.Time, p),
                    new ProgrammingColumn("end", "Until", ColumnKind.Time, p),
                    new ProgrammingColumn("holidays", "Holiday Lists", ColumnKind.Areas, p, Max: limits.HolidayLists),
                    new ProgrammingColumn("skipHolidays", "Not on Holidays", ColumnKind.Boolean, p),
                }),
                new ProgrammingTableInfo(ProgrammingTable.OpenCloseWindows, "Open/Close Windows", "Window", false, new[]
                {
                    new ProgrammingColumn("enabled", "On", ColumnKind.Boolean, p),
                    new ProgrammingColumn("areas", "Areas", ColumnKind.Areas, p, Max: limits.Areas),
                    new ProgrammingColumn("days", "Days", ColumnKind.Days, p),
                    new ProgrammingColumn("holidays", "Holiday Lists", ColumnKind.Areas, p, Max: limits.HolidayLists),
                    new ProgrammingColumn("skipHolidays", "Not on Holidays", ColumnKind.Boolean, p),
                    new ProgrammingColumn("openEarly", "Open Early", ColumnKind.Time, p),
                    new ProgrammingColumn("openStart", "Open From", ColumnKind.Time, p),
                    new ProgrammingColumn("openStop", "Open Until", ColumnKind.Time, p),
                    new ProgrammingColumn("closeEarly", "Close Early", ColumnKind.Time, p),
                    new ProgrammingColumn("closeStart", "Close From", ColumnKind.Time, p),
                    new ProgrammingColumn("closeStop", "Close Until", ColumnKind.Time, p),
                }),
                new ProgrammingTableInfo(ProgrammingTable.Holidays, "Holidays", "List", false, new[]
                {
                    new ProgrammingColumn("dates", "Dates", ColumnKind.Dates, p),
                }),
                // Rows 1 to 32: the panel's custom functions 128 to 159 (FirstCustomFunction + row - 1).
                new ProgrammingTableInfo(ProgrammingTable.CustomFunctions, "Custom Functions", "Function", false, new[]
                {
                    new ProgrammingColumn("name", "Name", ColumnKind.Text, p, MaxLength: 18),
                }),
            };
        }

        public static ProgrammingTableInfo Table(ProgrammingTable table, Limits limits) => Tables(limits).First(t => t.Table == table);

        public static bool TryTime(string value, out int hour, out int minute)
        {
            hour = minute = 0;
            string[] parts = (value ?? string.Empty).Split(':');
            return parts.Length == 2 && parts[0].Length == 2 && parts[1].Length == 2
                && int.TryParse(parts[0], out hour) && int.TryParse(parts[1], out minute)
                && hour >= 0 && hour <= 23 && minute >= 0 && minute <= 59;
        }

        public static bool TryMonthDay(string value, out int month, out int day)
        {
            month = day = 0;
            string[] parts = (value ?? string.Empty).Split('-');
            return parts.Length == 2 && int.TryParse(parts[0], out month) && int.TryParse(parts[1], out day)
                && month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(2024, month);
        }

        public static bool TryAreaLevel(string pair, int areas, out int area, out int level)
        {
            area = level = 0;
            string[] parts = (pair ?? string.Empty).Split('=');
            return parts.Length == 2 && int.TryParse(parts[0], out area) && int.TryParse(parts[1], out level)
                && area >= 1 && area <= Math.Max(1, areas) && level >= 1 && level <= 15;
        }
    }
}
