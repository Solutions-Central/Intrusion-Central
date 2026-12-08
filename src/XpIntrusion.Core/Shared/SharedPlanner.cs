using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Programming;

namespace XpIntrusion.Core.Shared
{
    /// <summary>One thing on one panel that the shared programming manages: a user, its card, a level, a holiday list or a schedule slot.</summary>
    public static class ManagedKeys
    {
        public static string User(int n) => "user:" + n.ToString(CultureInfo.InvariantCulture);

        public static string Card(int n) => "card:" + n.ToString(CultureInfo.InvariantCulture);

        public static string Level(int n) => "level:" + n.ToString(CultureInfo.InvariantCulture);

        public static string Holiday(int n) => "holiday:" + n.ToString(CultureInfo.InvariantCulture);

        public static string Slot(int n) => "slot:" + n.ToString(CultureInfo.InvariantCulture);

        public static (ProgrammingTable Table, int Row)? Parse(string key)
        {
            int colon = (key ?? string.Empty).IndexOf(':');
            if (colon < 0 || !int.TryParse(key!.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return null;
            switch (key.Substring(0, colon))
            {
                case "user": return (ProgrammingTable.Users, n);
                case "card": return (ProgrammingTable.Cards, n);
                case "level": return (ProgrammingTable.AuthorityLevels, n);
                case "holiday": return (ProgrammingTable.Holidays, n);
                case "slot": return (ProgrammingTable.Schedules, n);
                default: return null;
            }
        }

        /// <summary>The panel columns the shared programming manages in each table; nothing else is ever written.</summary>
        public static IReadOnlyList<string> Columns(ProgrammingTable table)
        {
            switch (table)
            {
                case ProgrammingTable.Users: return new[] { "name", "group", "levels" };
                case ProgrammingTable.Cards: return new[] { "siteCode", "cardNumber", "fob" };
                case ProgrammingTable.AuthorityLevels: return new[] { "name", "allows" };
                case ProgrammingTable.Holidays: return new[] { "dates" };
                case ProgrammingTable.Schedules: return new[] { "enabled", "days", "date", "time", "holidays", "skipHolidays" };
                default: return Array.Empty<string>();
            }
        }
    }

    /// <summary>
    /// What the Event Server remembers about one panel: for each item it manages there, the values it last wrote
    /// (so a later difference can be told apart: changed here, or changed at the panel), the passcode stamp last
    /// written for each user, and how differences were answered.
    /// </summary>
    public sealed class PanelMemory
    {
        public Dictionary<string, Dictionary<string, string>> Items { get; } = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        /// <summary>User row → the passcode stamp written there.</summary>
        public Dictionary<int, string> Passcodes { get; } = new Dictionary<int, string>();

        /// <summary>Item key → the shared values at the time the panel's own values were kept (Keep the Panel's).</summary>
        public Dictionary<string, string> Accepted { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Items to write back over a change made at the panel (Put Back), once.</summary>
        public HashSet<string> PutBack { get; } = new HashSet<string>(StringComparer.Ordinal);

        public bool Manages(string key) => Items.ContainsKey(key);

        public PanelMemory Copy()
        {
            var copy = new PanelMemory();
            foreach (var item in Items) copy.Items[item.Key] = new Dictionary<string, string>(item.Value, StringComparer.Ordinal);
            foreach (var p in Passcodes) copy.Passcodes[p.Key] = p.Value;
            foreach (var a in Accepted) copy.Accepted[a.Key] = a.Value;
            foreach (string k in PutBack) copy.PutBack.Add(k);
            return copy;
        }
    }

    /// <summary>One item as the shared programming wants it on a panel (managed columns only, written the one normal way).</summary>
    public sealed record DesiredItem(string Key, ProgrammingTable Table, int Row, IReadOnlyDictionary<string, string> Cells, string What)
    {
        public string Stamp => string.Join("|", Cells.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Key + "=" + c.Value));
    }

    /// <summary>What it takes to bring one panel in step with the shared programming.</summary>
    public sealed class PanelPlan
    {
        public PanelPlan(Guid panelId)
        {
            PanelId = panelId;
        }

        public Guid PanelId { get; }

        /// <summary>The edits to send, Before as the panel holds it now. Passcodes are not here: see <see cref="Passcodes"/>.</summary>
        public List<ProgrammingEdit> Edits { get; } = new List<ProgrammingEdit>();

        /// <summary>User row → the person whose passcode is to be written there (the applier opens it just before sending).</summary>
        public Dictionary<int, Guid> Passcodes { get; } = new Dictionary<int, Guid>();

        /// <summary>Each change in plain words, for Review and Apply.</summary>
        public List<string> Changes { get; } = new List<string>();

        /// <summary>What will not be written and why, in plain words.</summary>
        public List<string> Warnings { get; } = new List<string>();

        public List<PanelDifference> Differences { get; } = new List<PanelDifference>();

        /// <summary>Items the shared programming wants here and that are being written or are already as wanted.</summary>
        public Dictionary<string, DesiredItem> Desired { get; } = new Dictionary<string, DesiredItem>(StringComparer.Ordinal);

        /// <summary>Items no longer managed here (the user removed; levels, lists and slots let go).</summary>
        public List<string> Released { get; } = new List<string>();

        /// <summary>A shared schedule could not be written because its slot is not confirmed as set up at the panel.</summary>
        public bool NotReady { get; set; }

        public bool HasWork => Edits.Count > 0 || Passcodes.Count > 0;

        public PanelPlanSummary Summary() => new PanelPlanSummary(PanelId, Changes.ToList(), Warnings.ToList());
    }

    /// <summary>
    /// Works out, for one panel, what the shared programming wants there and the edits that make the panel match.
    /// Pure: it reads the shared programming, the panel's programming as last read, and what XProtect last wrote
    /// there; it changes nothing. Items XProtect does not manage are never touched; when one is in the way
    /// (a user number in use by someone else, a level defined differently and in use) it is a warning, not a write.
    /// </summary>
    public static class SharedPlanner
    {
        private const int NameLength = 16;
        private const int LevelNameLength = 32;

        /// <param name="today">The date validity and one-off holidays are worked out for.</param>
        /// <param name="passcodeStamp">The stamp of the passcode kept for a person, or null when none is kept.</param>
        public static PanelPlan Plan(SharedProgramming shared, ProgrammingSheet sheet, ProgrammingSchema.Limits limits, PanelMemory memory, DateTime today,
            Func<Guid, string?> passcodeStamp)
        {
            if (shared is null) throw new ArgumentNullException(nameof(shared));
            if (sheet is null) throw new ArgumentNullException(nameof(sheet));
            if (limits is null) throw new ArgumentNullException(nameof(limits));
            if (memory is null) throw new ArgumentNullException(nameof(memory));
            passcodeStamp ??= _ => null;

            Guid panel = sheet.PanelId;
            var plan = new PanelPlan(panel);
            IReadOnlyCollection<Guid> groupsHere = GroupsOf(shared, panel);
            IReadOnlyList<int> areas = sheet.Rows(ProgrammingTable.Areas).Select(r => r.Number).Where(a => a >= 1 && a <= limits.Areas).OrderBy(a => a).ToList();
            if (areas.Count == 0) areas = Enumerable.Range(1, limits.Areas).ToList();
            var profiles = shared.Profiles.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());

            // Users that the panel has and XProtect does not manage: their levels say which level numbers are in use by others.
            var unmanagedUsers = sheet.Rows(ProgrammingTable.Users).Where(r => r.Number != 0 && !memory.Manages(ManagedKeys.User(r.Number))).ToList();

            // ---- Levels: every profile used by someone on this panel, as the same level number everywhere.
            var levelProblems = new Dictionary<int, string>();
            var wantedLevels = new Dictionary<int, AccessProfile>();
            var people = new List<(Person Person, Dictionary<int, int> Levels)>();
            foreach (Person person in shared.People)
            {
                if (!IsValid(person, today)) continue;
                Dictionary<int, int> levels = LevelsOn(person, panel, groupsHere, areas, profiles, plan);
                if (levels.Count == 0) continue;
                people.Add((person, levels));
                foreach (int level in levels.Values.Distinct())
                {
                    AccessProfile profile = profiles.Values.First(p => p.PanelLevel == level);
                    wantedLevels[level] = profile;
                }
            }

            foreach (KeyValuePair<int, AccessProfile> wanted in wantedLevels.OrderBy(w => w.Key))
            {
                int level = wanted.Key;
                AccessProfile profile = wanted.Value;
                string key = ManagedKeys.Level(level);
                if (level < 1 || level >= 15 || level > limits.AuthorityLevels)
                {
                    levelProblems[level] = "Permission level " + profile.Name + " uses panel level " + level + ", which this panel cannot be given (1 to 14).";
                    continue;
                }

                var cells = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["name"] = Truncate(profile.Name, LevelNameLength),
                    ["allows"] = ProgrammingCells.Normalize(ColumnKind.Flags, string.Join(",", profile.Allows.Concat(new[] { 20, 25 }).Distinct().Select(ProgrammingCells.Number))),
                };
                var item = new DesiredItem(key, ProgrammingTable.AuthorityLevels, level, cells, "Authority level " + level + " (" + profile.Name + ")");
                ProgrammingRow? row = RowOf(sheet, ProgrammingTable.AuthorityLevels, level);

                if (!memory.Manages(key) && row != null && Normal(row, item) != item.Stamp && !SameAllows(row, cells))
                {
                    var usedBy = unmanagedUsers.Where(u => ProgrammingCells.ToAreaLevels(u.Cell("levels"), 255).Values.Contains(level)).ToList();
                    if (usedBy.Count > 0)
                    {
                        levelProblems[level] = "Authority level " + level + " is already set up differently here and " + usedBy.Count + " of this panel's own user(s) have it, so " + profile.Name
                            + " was not written and the people with it were not given access here.";
                        continue;
                    }
                }

                Reconcile(plan, memory, sheet, item, row, "Authority level " + level + " · " + profile.Name + ": set its name and what it allows");
            }

            // ---- Users and their cards.
            var wantedUsers = new HashSet<int>();
            foreach ((Person person, Dictionary<int, int> levels) in people)
            {
                int n = person.UserNumber;
                string key = ManagedKeys.User(n);
                string? blocked = levels.Values.Distinct().Where(levelProblems.ContainsKey).Select(l => levelProblems[l]).FirstOrDefault();
                if (blocked != null)
                {
                    plan.Warnings.Add(person.Name + " was not given access here: " + blocked);
                    continue;
                }

                if (n < 1 || n > limits.MaxUser)
                {
                    plan.Warnings.Add(person.Name + " has user number " + n + ", which this panel does not have (1 to " + limits.MaxUser + ").");
                    continue;
                }

                ProgrammingRow? row = RowOf(sheet, ProgrammingTable.Users, n);
                if (row != null && !memory.Manages(key))
                {
                    plan.Warnings.Add("User number " + n + " on this panel is already someone else's (" + row.Cell("name") + "), so " + person.Name + " was not added here.");
                    continue;
                }

                wantedUsers.Add(n);
                var cells = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["name"] = Truncate(person.Name, NameLength),
                    ["group"] = ProgrammingCells.Number(Math.Max(0, Math.Min(limits.UserGroups, person.UserGroup))),
                    ["levels"] = ProgrammingCells.AreaLevels(levels),
                };
                var item = new DesiredItem(key, ProgrammingTable.Users, n, cells, person.Name + " (user " + n + ")");
                bool adding = row == null;
                string describe = adding
                    ? "Add " + person.Name + " as user " + n + " (" + LevelWords(levels, profiles.Values) + ")"
                    : "Change " + person.Name + " (user " + n + ")";
                bool written = Reconcile(plan, memory, sheet, item, row, describe);

                // The passcode: on a new user, and whenever the one kept for the person changed since it was written here.
                string? stamp = passcodeStamp(person.Id);
                if (stamp != null && person.HasPasscode && (written || plan.Desired.ContainsKey(key))
                    && (adding || !memory.Passcodes.TryGetValue(n, out string? had) || had != stamp))
                {
                    plan.Passcodes[n] = person.Id;
                    plan.Changes.Add("New passcode for " + person.Name);
                }

                // The card, when this panel's cards are 26-bit (the only format written).
                string key2 = ManagedKeys.Card(n);
                ProgrammingRow? card = RowOf(sheet, ProgrammingTable.Cards, n);
                string format = card?.Cell("cardType") ?? sheet.Rows(ProgrammingTable.Cards).Select(r => r.Cell("cardType")).FirstOrDefault(t => t.Length > 0) ?? "26";
                Credential? credential = person.Credential;
                bool hasCard = credential?.SiteCode != null && credential.CardNumber != null;
                if (format.Length > 0 && format != "26" && hasCard)
                {
                    plan.Warnings.Add(person.Name + "'s card was not written: cards on this panel are not 26-bit.");
                }
                else if (credential != null || memory.Manages(key2))
                {
                    var cardCells = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["siteCode"] = hasCard ? ProgrammingCells.Number(credential!.SiteCode!.Value) : string.Empty,
                        ["cardNumber"] = hasCard ? ProgrammingCells.Number(credential!.CardNumber!.Value) : string.Empty,
                        ["fob"] = (credential?.Fob ?? string.Empty).Trim().ToUpperInvariant(),
                    };
                    var cardItem = new DesiredItem(key2, ProgrammingTable.Cards, n, cardCells, person.Name + "'s card and fob");
                    if (cardCells.Values.Any(v => v.Length > 0) || memory.Manages(key2) || card != null)
                    {
                        Reconcile(plan, memory, sheet, cardItem, adding ? null : card, "Set " + person.Name + "'s card and fob");
                    }
                }
            }

            // Users XProtect put here that are no longer wanted: removed, whatever was changed at the panel (access taken away wins).
            foreach (string key in memory.Items.Keys.Where(k => k.StartsWith("user:", StringComparison.Ordinal)).ToList())
            {
                int n = ManagedKeys.Parse(key)!.Value.Row;
                if (wantedUsers.Contains(n)) continue;
                plan.Released.Add(key);
                plan.Released.Add(ManagedKeys.Card(n));
                if (RowOf(sheet, ProgrammingTable.Users, n) != null)
                {
                    plan.Edits.Add(new ProgrammingEdit(ProgrammingTable.Users, n, null, null, "remove"));
                    string name = memory.Items[key].TryGetValue("name", out string? had) ? had : "user " + n;
                    plan.Changes.Add("Remove " + name + " (user " + n + ")");
                }
            }

            // ---- Holiday lists: every calendar, on every panel.
            var listOf = new Dictionary<Guid, int>();
            foreach (HolidayCalendar calendar in shared.Calendars)
            {
                if (calendar.HolidayList < 1 || calendar.HolidayList > limits.HolidayLists)
                {
                    plan.Warnings.Add("Holiday calendar " + calendar.Name + " uses holiday list " + calendar.HolidayList + ", which this panel does not have (1 to " + limits.HolidayLists + ").");
                    continue;
                }

                string key = ManagedKeys.Holiday(calendar.HolidayList);
                var dates = calendar.Dates.Where(d => calendar.EveryYear || (d.Date >= today.Date && d.Date < today.Date.AddYears(1))).Select(d => (d.Month, d.Day));
                var cells = new Dictionary<string, string>(StringComparer.Ordinal) { ["dates"] = ProgrammingCells.Dates(dates) };
                var item = new DesiredItem(key, ProgrammingTable.Holidays, calendar.HolidayList, cells, "Holiday list " + calendar.HolidayList + " (" + calendar.Name + ")");
                ProgrammingRow? row = RowOf(sheet, ProgrammingTable.Holidays, calendar.HolidayList);
                if (!memory.Manages(key) && row != null && row.Cell("dates").Length > 0 && Normal(row, item) != item.Stamp)
                {
                    plan.Warnings.Add("Holiday list " + calendar.HolidayList + " already has other dates here, so " + calendar.Name + " was not written. Clear the list at the panel, or use another list.");
                    continue;
                }

                listOf[calendar.Id] = calendar.HolidayList;
                Reconcile(plan, memory, sheet, item, row, "Holiday list " + calendar.HolidayList + " · " + calendar.Name + ": " + DateCount(cells["dates"]));
            }

            // ---- Shared schedules: written to the slots confirmed as set up for their action.
            var slotsWanted = new HashSet<int>();
            foreach (SharedSchedule schedule in shared.Schedules.Where(s => s.Panels.Contains(panel) || (s.PanelGroup is Guid g && groupsHere.Contains(g))))
            {
                if (!slotsWanted.Add(schedule.Slot))
                {
                    plan.Warnings.Add("Schedule slot " + schedule.Slot + " is used by more than one shared schedule here; " + schedule.Name + " was not written.");
                    continue;
                }

                bool prepared = shared.PreparedSlots.Any(p => p.PanelId == panel && p.Slot == schedule.Slot && p.Action == schedule.Action);
                if (!prepared)
                {
                    plan.NotReady = true;
                    plan.Warnings.Add(schedule.Name + ": schedule " + schedule.Slot + " here is not confirmed as set to " + ActionWords(schedule.Action)
                        + ". Set it at the panel or in RPS, then confirm it.");
                    continue;
                }

                string key = ManagedKeys.Slot(schedule.Slot);
                var lists = schedule.Calendars.Where(listOf.ContainsKey).Select(c => listOf[c]).ToList();
                var cells = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["enabled"] = ProgrammingCells.Bool(schedule.Enabled),
                    ["days"] = ProgrammingCells.Days(schedule.Days),
                    ["date"] = string.Empty,
                    ["time"] = ProgrammingCells.Time(schedule.At.Hours, schedule.At.Minutes),
                    ["holidays"] = ProgrammingCells.Numbers(lists),
                    ["skipHolidays"] = ProgrammingCells.Bool(lists.Count > 0),
                };
                var item = new DesiredItem(key, ProgrammingTable.Schedules, schedule.Slot, cells, "Schedule " + schedule.Slot + " (" + schedule.Name + ")");
                Reconcile(plan, memory, sheet, item, RowOf(sheet, ProgrammingTable.Schedules, schedule.Slot),
                    "Schedule " + schedule.Slot + " · " + schedule.Name + ": " + ActionWords(schedule.Action) + " at " + cells["time"] + " " + DayWords(schedule.Days)
                    + (lists.Count > 0 ? ", not on holidays" : string.Empty) + (schedule.Enabled ? string.Empty : " (off)"));
            }

            // Slots of shared schedules that are gone: turned off, then let go. Levels and holiday lists are simply let go.
            foreach (string key in memory.Items.Keys.ToList())
            {
                if (plan.Desired.ContainsKey(key) || plan.Released.Contains(key)) continue;
                (ProgrammingTable table, int row) = ManagedKeys.Parse(key) ?? (ProgrammingTable.Areas, 0);
                if (table == ProgrammingTable.Schedules && !slotsWanted.Contains(row))
                {
                    ProgrammingRow? slot = RowOf(sheet, ProgrammingTable.Schedules, row);
                    if (slot != null && ProgrammingCells.IsTrue(slot.Cell("enabled")))
                    {
                        plan.Edits.Add(new ProgrammingEdit(ProgrammingTable.Schedules, row, "enabled", slot.Cell("enabled"), "false"));
                        plan.Changes.Add("Schedule " + row + ": turn off (its shared schedule was removed)");
                    }

                    plan.Released.Add(key);
                }
                else if ((table == ProgrammingTable.AuthorityLevels && !wantedLevels.ContainsKey(row)) || (table == ProgrammingTable.Holidays && !listOf.ContainsValue(row)))
                {
                    plan.Released.Add(key);
                }
                else if (table == ProgrammingTable.Cards && !plan.Desired.ContainsKey(key) && !wantedUsers.Contains(row))
                {
                    plan.Released.Add(key);
                }
            }

            return plan;
        }

        /// <summary>
        /// Compares one wanted item with the panel and what was last written there, adding edits or a difference.
        /// Returns true when the item is written by this plan.
        /// </summary>
        private static bool Reconcile(PanelPlan plan, PanelMemory memory, ProgrammingSheet sheet, DesiredItem item, ProgrammingRow? row, string describe)
        {
            plan.Desired[item.Key] = item;
            string want = item.Stamp;
            bool managed = memory.Items.TryGetValue(item.Key, out Dictionary<string, string>? last);
            bool isRowless = item.Table == ProgrammingTable.Users && row == null;

            if (row != null && Normal(row, item) == want) return false;

            bool putBack = memory.PutBack.Contains(item.Key);

            // The panel's own value was kept for this item (Keep the Panel's) and the shared value has not changed since.
            if (!putBack && memory.Accepted.TryGetValue(item.Key, out string? accepted) && accepted == want) return false;

            if (managed && !putBack)
            {
                string lastStamp = string.Join("|", last!.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Key + "=" + c.Value));
                string panelStamp = row == null ? "(none)" : Normal(row, item);
                bool panelMoved = row == null ? item.Table == ProgrammingTable.Users : panelStamp != lastStamp;
                if (panelMoved)
                {
                    plan.Desired.Remove(item.Key);
                    plan.Differences.Add(new PanelDifference(
                        sheet.PanelId.ToString("N") + "|" + item.Key,
                        sheet.PanelId,
                        item.What,
                        row == null ? "Removed at the panel" : Words(item, row),
                        Words(item, null),
                        true));
                    return false;
                }
            }

            if (isRowless)
            {
                plan.Edits.Add(new ProgrammingEdit(item.Table, item.Row, null, null, "add"));
                foreach (KeyValuePair<string, string> cell in item.Cells) plan.Edits.Add(new ProgrammingEdit(item.Table, item.Row, cell.Key, null, cell.Value));
            }
            else if (item.Table == ProgrammingTable.Cards && row == null)
            {
                // The card of a user being added now: only what is set.
                foreach (KeyValuePair<string, string> cell in item.Cells.Where(c => c.Value.Length > 0)) plan.Edits.Add(new ProgrammingEdit(item.Table, item.Row, cell.Key, null, cell.Value));
                if (!item.Cells.Values.Any(v => v.Length > 0)) return false;
            }
            else
            {
                foreach (KeyValuePair<string, string> cell in item.Cells)
                {
                    ColumnKind kind = KindOf(item.Table, cell.Key);
                    string now = row == null ? string.Empty : ProgrammingCells.Normalize(kind, row.Cell(cell.Key));
                    if (now != cell.Value) plan.Edits.Add(new ProgrammingEdit(item.Table, item.Row, cell.Key, row?.Cell(cell.Key), cell.Value));
                }
            }

            plan.Changes.Add(describe);
            return true;
        }

        /// <summary>The person's level in each of the panel's areas: home assignments first, then in the order listed; areas left out have none.</summary>
        internal static Dictionary<int, int> LevelsOn(Person person, Guid panel, IReadOnlyCollection<Guid> groupsHere, IReadOnlyList<int> areas,
            IReadOnlyDictionary<Guid, AccessProfile> profiles, PanelPlan? plan = null)
        {
            var reaching = person.Access
                .Select((a, i) => (Assignment: a, Index: i))
                .Where(x => x.Assignment.Panel == panel || (x.Assignment.PanelGroup is Guid g && groupsHere.Contains(g)))
                .OrderBy(x => x.Assignment.IsHome ? 0 : 1).ThenBy(x => x.Index)
                .Select(x => x.Assignment)
                .ToList();

            var levels = new Dictionary<int, int>();
            foreach (int area in areas)
            {
                foreach (AccessAssignment a in reaching)
                {
                    if (a.Areas != null && !a.Areas.Contains(area)) continue;
                    if (!profiles.TryGetValue(a.Profile, out AccessProfile? profile))
                    {
                        plan?.Warnings.Add(person.Name + " has a permission level that no longer exists; that place was left out.");
                        continue;
                    }

                    levels[area] = profile.PanelLevel;
                    break;
                }
            }

            return levels;
        }

        /// <summary>The groups a panel is in, directly or through groups inside groups.</summary>
        public static IReadOnlyCollection<Guid> GroupsOf(SharedProgramming shared, Guid panel)
        {
            var result = new HashSet<Guid>();
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (PanelGroup group in shared.Groups)
                {
                    if (result.Contains(group.Id)) continue;
                    if (group.Panels.Contains(panel) || group.Groups.Any(result.Contains))
                    {
                        result.Add(group.Id);
                        grew = true;
                    }
                }
            }

            return result;
        }

        /// <summary>The panels in a group, through groups inside groups.</summary>
        public static IReadOnlyCollection<Guid> PanelsOf(SharedProgramming shared, Guid group)
        {
            var panels = new HashSet<Guid>();
            var seen = new HashSet<Guid>();
            var todo = new Stack<Guid>();
            todo.Push(group);
            while (todo.Count > 0)
            {
                Guid g = todo.Pop();
                if (!seen.Add(g)) continue;
                PanelGroup? found = shared.Groups.FirstOrDefault(x => x.Id == g);
                if (found == null) continue;
                foreach (Guid p in found.Panels) panels.Add(p);
                foreach (Guid inner in found.Groups) todo.Push(inner);
            }

            return panels;
        }

        public static bool IsValid(Person person, DateTime today) =>
            (person.ValidFrom == null || today.Date >= person.ValidFrom.Value.Date) && (person.ValidUntil == null || today.Date <= person.ValidUntil.Value.Date);

        /// <summary>The managed columns of a panel row, written the one normal way, as a stamp to compare with.</summary>
        internal static string Normal(ProgrammingRow row, DesiredItem item) =>
            string.Join("|", item.Cells.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k => k + "=" + ProgrammingCells.Normalize(KindOf(item.Table, k), row.Cell(k))));

        internal static IReadOnlyDictionary<string, string> NormalCells(ProgrammingRow row, ProgrammingTable table) =>
            ManagedKeys.Columns(table).ToDictionary(k => k, k => ProgrammingCells.Normalize(KindOf(table, k), row.Cell(k)), StringComparer.Ordinal);

        internal static ColumnKind KindOf(ProgrammingTable table, string column) =>
            ProgrammingSchema.Table(table, ProgrammingSchema.Limits.B9512G).Column(column)?.Kind ?? ColumnKind.Text;

        private static bool SameAllows(ProgrammingRow row, IReadOnlyDictionary<string, string> cells) =>
            ProgrammingCells.Normalize(ColumnKind.Flags, row.Cell("allows")) == cells["allows"];

        private static ProgrammingRow? RowOf(ProgrammingSheet sheet, ProgrammingTable table, int n) => sheet.Rows(table).FirstOrDefault(r => r.Number == n);

        private static string Truncate(string text, int length) => (text ?? string.Empty).Length <= length ? text ?? string.Empty : text!.Substring(0, length);

        private static string Words(DesiredItem item, ProgrammingRow? row)
        {
            IEnumerable<string> parts = item.Cells.Select(c =>
            {
                string v = row == null ? c.Value : ProgrammingCells.Normalize(KindOf(item.Table, c.Key), row.Cell(c.Key));
                return Label(item.Table, c.Key) + " " + (v.Length == 0 ? "none" : v);
            });
            return string.Join(" · ", parts);
        }

        private static string Label(ProgrammingTable table, string column) =>
            ProgrammingSchema.Table(table, ProgrammingSchema.Limits.B9512G).Column(column)?.Label ?? column;

        private static string LevelWords(IReadOnlyDictionary<int, int> levels, IEnumerable<AccessProfile> profiles)
        {
            var byLevel = levels.GroupBy(l => l.Value).Select(g =>
            {
                string name = profiles.FirstOrDefault(p => p.PanelLevel == g.Key)?.Name ?? "Level " + g.Key;
                return name + " in area" + (g.Count() == 1 ? " " : "s ") + string.Join(", ", g.Select(x => x.Key).OrderBy(a => a));
            });
            return string.Join("; ", byLevel);
        }

        private static string DateCount(string dates)
        {
            int n = dates.Length == 0 ? 0 : dates.Split(',').Length;
            return n == 1 ? "1 date" : n + " dates";
        }

        public static string ActionWords(SharedAction action)
        {
            switch (action)
            {
                case SharedAction.UnlockDoors: return "Unlock Door";
                case SharedAction.LockDoors: return "Lock Door";
                case SharedAction.AllOn: return "All On";
                case SharedAction.PartOn: return "Part On";
                default: return "Disarm";
            }
        }

        private static string DayWords(IReadOnlyList<DayOfWeek> days)
        {
            string text = ProgrammingCells.Days(days);
            if (text == "Mon,Tue,Wed,Thu,Fri") return "Mon–Fri";
            if (text == "Mon,Tue,Wed,Thu,Fri,Sat,Sun") return "every day";
            return text.Length == 0 ? "no days" : text.Replace(",", ", ");
        }
    }
}
