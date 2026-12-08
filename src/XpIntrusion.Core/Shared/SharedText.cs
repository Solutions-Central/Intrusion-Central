using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XpIntrusion.Core.Shared
{
    /// <summary>
    /// The panel authority permissions the shared pages show as plain choices (the one place they are mapped).
    /// Numbers are the panel's own (ProgrammingSchema.AuthorityPermissions values).
    /// </summary>
    public static class SharedPermissions
    {
        public const int AccessWhileAllOn = 72;
        public const int AccessWhilePartOn = 73;
        public const int AccessWhileDisarmed = 74;
        public const int DisarmWithCard = 75;

        /// <summary>Arm with a passcode: arm all areas, All On and Part On (instant and delay).</summary>
        public static readonly IReadOnlyList<int> Arm = new[] { 1, 8, 9, 10, 11 };

        /// <summary>Disarm with a passcode: all areas, or one area.</summary>
        public static readonly IReadOnlyList<int> Disarm = new[] { 3, 6 };

        public static readonly IReadOnlyList<int> Bypass = new[] { 18, 19 };

        /// <summary>Silence bells and reset sensors.</summary>
        public static readonly IReadOnlyList<int> SilenceAndReset = new[] { 20, 21 };

        /// <summary>Cycle, unlock and secure doors at a keypad.</summary>
        public static readonly IReadOnlyList<int> DoorControl = new[] { 68, 69, 70 };

        /// <summary>Change passcodes, add and delete users, change schedules.</summary>
        public static readonly IReadOnlyList<int> ChangeUsersAndSchedules = new[] { 30, 31, 32, 33 };

        /// <summary>Silence Bells (20) and Bell Test (25): always on at a B/G panel, whatever is chosen.</summary>
        public static readonly IReadOnlyList<int> AlwaysOn = new[] { 20, 25 };

        public static bool Has(IReadOnlyList<int>? allows, IEnumerable<int> set) => allows != null && set.All(allows.Contains);

        public static bool Has(IReadOnlyList<int>? allows, int permission) => allows != null && allows.Contains(permission);

        /// <summary>The permissions with <paramref name="set"/> turned on or off; the always-on ones stay on.</summary>
        public static IReadOnlyList<int> With(IReadOnlyList<int>? allows, IEnumerable<int> set, bool on)
        {
            var result = new SortedSet<int>(allows ?? Array.Empty<int>());
            foreach (int p in set)
            {
                if (on) result.Add(p);
                else result.Remove(p);
            }

            foreach (int p in AlwaysOn) result.Add(p);
            return result.ToList();
        }

        public static IReadOnlyList<int> With(IReadOnlyList<int>? allows, int permission, bool on) => With(allows, new[] { permission }, on);

        public const string KeypadSide = "Intrusion · Keypad";
        public const string DoorSide = "Access Control · Door";

        /// <summary>What a permission level means, the keypad first and then the door, in two short sentences.</summary>
        public static string Meaning(AccessProfile? profile)
        {
            if (profile is null) return "No access.";
            IReadOnlyList<int> a = profile.Allows ?? Array.Empty<int>();
            bool arm = Has(a, Arm), disarm = Has(a, Disarm);
            string code = arm && disarm ? "Passcode arms and disarms at a keypad."
                : arm ? "Passcode arms at a keypad but cannot disarm."
                : disarm ? "Passcode disarms at a keypad but cannot arm."
                : "No arming or disarming at a keypad.";
            return code + " " + DoorSentence(a);
        }

        private static string DoorSentence(IReadOnlyList<int> a)
        {
            bool disarmed = Has(a, AccessWhileDisarmed), part = Has(a, AccessWhilePartOn), all = Has(a, AccessWhileAllOn), cardDisarms = Has(a, DisarmWithCard);
            if (!disarmed && !part && !all) return "No door access.";
            if (disarmed && part && all) return cardDisarms ? "Card opens doors at any time, and disarms." : "Card opens doors at any time.";
            if (disarmed && !part && !all) return cardDisarms ? "Card opens doors only while disarmed, and disarms." : "Card opens doors only while disarmed.";
            var when = new List<string>();
            if (disarmed) when.Add("disarmed");
            if (part) when.Add("Part On");
            if (all) when.Add("All On");
            return "Card opens doors while " + string.Join(" or ", when) + (cardDisarms ? ", and disarms." : ".");
        }

        /// <summary>One line for lists: "Keypad: arm, disarm · Doors: none".</summary>
        public static string Summary(AccessProfile? profile) => profile is null ? string.Empty : "Keypad: " + KeypadWords(profile.Allows) + " · Doors: " + DoorWords(profile.Allows);

        /// <summary>What a passcode does at a keypad, in a few words: "arm, disarm, bypass", "everything" or "none".</summary>
        public static string KeypadWords(IReadOnlyList<int>? allows)
        {
            var parts = new List<string>();
            if (Has(allows, Arm)) parts.Add("arm");
            if (Has(allows, Disarm)) parts.Add("disarm");
            if (Has(allows, Bypass)) parts.Add("bypass");
            if (Has(allows, new[] { 21 })) parts.Add("silence");
            if (Has(allows, DoorControl)) parts.Add("doors");
            if (Has(allows, ChangeUsersAndSchedules)) parts.Add("users and schedules");
            return parts.Count == 6 ? "everything" : parts.Count == 0 ? "none" : string.Join(", ", parts);
        }

        /// <summary>What a card does at a door, in a few words: "any time", "while disarmed", "none".</summary>
        public static string DoorWords(IReadOnlyList<int>? allows)
        {
            bool disarmed = Has(allows, AccessWhileDisarmed), part = Has(allows, AccessWhilePartOn), all = Has(allows, AccessWhileAllOn);
            string when = disarmed && part && all ? "any time"
                : !disarmed && !part && !all ? "none"
                : "while " + string.Join(" or ", new[] { disarmed ? "disarmed" : null, part ? "Part On" : null, all ? "All On" : null }.Where(w => w != null));
            return when + (when != "none" && Has(allows, DisarmWithCard) ? ", disarms" : string.Empty);
        }

        /// <summary>The Side by Side rows, the keypad's first: which side, the question, and whether a level allows it.</summary>
        public static IReadOnlyList<(string Side, string Label, Func<AccessProfile, bool> Allows)> Comparison { get; } = new (string, string, Func<AccessProfile, bool>)[]
        {
            (KeypadSide, "Arms and disarms", p => Has(p.Allows, Arm) && Has(p.Allows, Disarm)),
            (KeypadSide, "Bypasses points", p => Has(p.Allows, Bypass)),
            (KeypadSide, "Silences and resets", p => Has(p.Allows, SilenceAndReset)),
            (DoorSide, "Opens doors while disarmed", p => Has(p.Allows, AccessWhileDisarmed)),
            (DoorSide, "Opens doors while armed", p => Has(p.Allows, AccessWhilePartOn) || Has(p.Allows, AccessWhileAllOn)),
            (DoorSide, "Disarms when a door is opened", p => Has(p.Allows, DisarmWithCard)),
        };

        private static readonly int[] AnyTime = { AccessWhileDisarmed, AccessWhilePartOn, AccessWhileAllOn, DisarmWithCard };

        /// <summary>
        /// Ready-made permission levels, the keypad (intrusion) ones first. Picking one for a person uses a level
        /// that already allows exactly the same, or makes it.
        /// </summary>
        public static IReadOnlyList<LevelTemplate> Templates { get; } = new[]
        {
            new LevelTemplate("Arm and Disarm", "Keypad: arms and disarms", "Doors: none", Set(Arm, Disarm)),
            new LevelTemplate("Arm, Disarm and Bypass", "Keypad: arms, disarms, bypasses points", "Doors: none", Set(Arm, Disarm, Bypass)),
            new LevelTemplate("Arm, Disarm and Doors", "Keypad: arms and disarms", "Doors: card opens them, and disarms", Set(Arm, Disarm, AnyTime)),
            new LevelTemplate("Doors Only", "Keypad: none", "Doors: card opens them while disarmed", Set(new[] { AccessWhileDisarmed })),
            new LevelTemplate("Full Control", "Keypad: everything, users and schedules too", "Doors: card opens them at any time",
                Set(Arm, Disarm, Bypass, SilenceAndReset, DoorControl, ChangeUsersAndSchedules, AnyTime)),
        };

        private static IReadOnlyList<int> Set(params IReadOnlyList<int>[] sets)
        {
            IReadOnlyList<int> a = Array.Empty<int>();
            foreach (IReadOnlyList<int> s in sets) a = With(a, s, true);
            return a;
        }

        /// <summary>True when two levels allow exactly the same (the always-on permissions aside).</summary>
        public static bool SameAllows(IReadOnlyList<int>? a, IReadOnlyList<int>? b) =>
            new HashSet<int>(With(a, Array.Empty<int>(), true)).SetEquals(With(b, Array.Empty<int>(), true));

        /// <summary>The ready-made level a level matches, if any.</summary>
        public static LevelTemplate? TemplateOf(AccessProfile? profile) => profile is null ? null : Templates.FirstOrDefault(t => SameAllows(t.Allows, profile.Allows));

        /// <summary>
        /// A panel level for a new permission level: the highest one not taken, since the panel's own users most
        /// often have the low ones. 0 when all 14 are taken.
        /// </summary>
        public static int FreeLevel(IEnumerable<AccessProfile> profiles)
        {
            var used = new HashSet<int>(profiles.Select(p => p.PanelLevel));
            return Enumerable.Range(1, 14).Reverse().FirstOrDefault(n => !used.Contains(n));
        }
    }

    /// <summary>A ready-made permission level: its name, what it does at a keypad and at a door, and its permissions.</summary>
    public sealed record LevelTemplate(string Name, string Keypad, string Doors, IReadOnlyList<int> Allows);

    /// <summary>Words for the shared pages, worked out from the shared programming.</summary>
    public static class SharedText
    {
        private static readonly DayOfWeek[] Week = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };

        public static string Action(SharedAction action) => action switch
        {
            SharedAction.UnlockDoors => "Unlock Doors",
            SharedAction.LockDoors => "Lock Doors",
            SharedAction.AllOn => "All On",
            SharedAction.PartOn => "Part On",
            SharedAction.Disarm => "Disarm",
            _ => action.ToString(),
        };

        public static string Day(DayOfWeek day) => CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedDayName(day);

        /// <summary>"Mon–Fri", "Every Day", "Sat, Sun", "No Days".</summary>
        public static string Days(IReadOnlyList<DayOfWeek>? days)
        {
            if (days is null || days.Count == 0) return "No Days";
            var on = Week.Where(days.Contains).ToList();
            if (on.Count == 7) return "Every Day";

            // Runs of three or more days in a row (Monday first) are written as a range.
            var parts = new List<string>();
            int i = 0;
            while (i < Week.Length)
            {
                if (!on.Contains(Week[i])) { i++; continue; }
                int j = i;
                while (j + 1 < Week.Length && on.Contains(Week[j + 1])) j++;
                if (j - i >= 2) parts.Add(Day(Week[i]) + "–" + Day(Week[j]));
                else for (int k = i; k <= j; k++) parts.Add(Day(Week[k]));
                i = j + 1;
            }

            return string.Join(", ", parts);
        }

        public static string Time(TimeSpan at) => ((int)at.TotalHours % 24).ToString("00", CultureInfo.InvariantCulture) + ":" + at.Minutes.ToString("00", CultureInfo.InvariantCulture);

        public static bool TryTime(string? text, out TimeSpan at)
        {
            at = TimeSpan.Zero;
            string[] parts = (text ?? string.Empty).Trim().Split(':');
            if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int h) || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int m)) return false;
            if (h < 0 || h > 23 || m < 0 || m > 59) return false;
            at = new TimeSpan(h, m, 0);
            return true;
        }

        /// <summary>A schedule in one line: "Unlock Doors 08:00 · Mon–Fri".</summary>
        public static string Summary(SharedSchedule schedule) =>
            Action(schedule.Action) + " " + Time(schedule.At) + " · " + Days(schedule.Days) + (schedule.Enabled ? string.Empty : " · Off");

        /// <summary>A holiday date: "Dec 25", or "Dec 25, 2026" for one that is not every year.</summary>
        public static string Date(DateTime date, bool everyYear) =>
            date.ToString(everyYear ? "MMM d" : "MMM d, yyyy", CultureInfo.InvariantCulture);

        /// <summary>Reads "2026-12-25", "12-25" (every year) or "Dec 25". Year 2000 stands for "every year".</summary>
        public static bool TryDate(string? text, out DateTime date)
        {
            date = default;
            string t = (text ?? string.Empty).Trim();
            if (t.Length == 0) return false;
            string[] formats = { "yyyy-MM-dd", "yyyy-M-d", "MMM d, yyyy", "MMM d yyyy" };
            if (DateTime.TryParseExact(t, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return true;
            string[] yearless = { "MM-dd", "M-d", "MMM d", "MMMM d" };
            if (DateTime.TryParseExact("2000-" + t, yearless.Select(f => "yyyy-" + f).ToArray(), CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return true;
            return false;
        }

        /// <summary>The sync chip: "214 panels in step · 2 waiting · 1 difference".</summary>
        public static string SyncSummary(IReadOnlyList<PanelSync>? panels)
        {
            if (panels is null || panels.Count == 0) return "No Panels Yet";
            int Count(PanelSyncState s) => panels.Count(p => p.State == s);
            int inStep = Count(PanelSyncState.InStep);
            var parts = new List<string> { inStep + (inStep == 1 ? " panel" : " panels") + " in step" };
            void Add(int n, string one, string many)
            {
                if (n > 0) parts.Add(n + " " + (n == 1 ? one : many));
            }

            Add(Count(PanelSyncState.Applying), "sending", "sending");
            Add(Count(PanelSyncState.Waiting), "waiting", "waiting");
            Add(Count(PanelSyncState.Refused), "refused", "refused");
            Add(Count(PanelSyncState.NotReady), "not ready", "not ready");
            Add(panels.Sum(p => p.Differences?.Count ?? 0), "difference", "differences");
            return string.Join(" · ", parts);
        }

        /// <summary>
        /// The line under Review and Apply when a save sent nothing to any panel: why, when it is someone who is on
        /// no panel yet. A person reaches a panel only through a place and a permission level, even one who only
        /// arms and disarms with a passcode.
        /// </summary>
        public static string NothingSent(SharedProgramming saved)
        {
            if (saved is null) throw new ArgumentNullException(nameof(saved));
            var nowhere = saved.People.Where(p => (p.Access ?? Array.Empty<AccessAssignment>()).Count == 0).ToList();
            if (nowhere.Count == 0) return "Saved. Nothing needed sending to a panel.";
            string who = nowhere.Count == 1 ? nowhere[0].Name + " isn't" : nowhere.Count + " people aren't";
            return "Saved. Nothing was sent: " + who + " on a panel yet. Everyone, even someone with only a keypad passcode, needs what they can do and where, on the People page.";
        }

        /// <summary>The sync chip asks for attention (something refused, different or not ready).</summary>
        public static bool SyncNeedsAttention(IReadOnlyList<PanelSync>? panels) =>
            panels != null && panels.Any(p => p.State == PanelSyncState.Refused || p.State == PanelSyncState.NotReady || (p.Differences?.Count ?? 0) > 0);

        /// <summary>The preview's per-panel lines grouped across panels: "line" with how many panels, most panels first.</summary>
        public static IReadOnlyList<(string Text, int Panels)> Group(IEnumerable<IEnumerable<string>> perPanel)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (IEnumerable<string> lines in perPanel)
            {
                foreach (string line in (lines ?? Enumerable.Empty<string>()).Distinct(StringComparer.Ordinal))
                {
                    if (!counts.ContainsKey(line))
                    {
                        counts[line] = 0;
                        order.Add(line);
                    }

                    counts[line]++;
                }
            }

            return order.Select(l => (l, counts[l])).OrderByDescending(x => x.Item2).ThenBy(x => x.l, StringComparer.Ordinal).ToList();
        }

        public static IReadOnlyList<(string Text, int Panels)> GroupChanges(IReadOnlyList<PanelPlanSummary> plan) => Group(plan.Select(p => p.Changes));

        public static IReadOnlyList<(string Text, int Panels)> GroupWarnings(IReadOnlyList<PanelPlanSummary> plan) => Group(plan.Select(p => p.Warnings));

        /// <summary>Initials for a person's badge: "JL".</summary>
        public static string Initials(string? name)
        {
            var words = (name ?? string.Empty).Split(new[] { ' ', '-', '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return "?";
            return (words.Length == 1 ? words[0].Substring(0, Math.Min(2, words[0].Length)) : words[0].Substring(0, 1) + words[words.Length - 1].Substring(0, 1)).ToUpperInvariant();
        }
    }

    /// <summary>Panel groups worked out: which panels a group, an assignment, a person or a schedule reaches.</summary>
    public static class SharedGroups
    {
        /// <summary>The panels in a group and every group inside it (each panel once; a group cycle is not followed twice).</summary>
        public static IReadOnlyList<Guid> PanelsOf(Guid groupId, IReadOnlyList<PanelGroup> groups)
        {
            var byId = groups.GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First());
            var seen = new HashSet<Guid>();
            var panels = new List<Guid>();
            var found = new HashSet<Guid>();
            void Walk(Guid id)
            {
                if (!seen.Add(id) || !byId.TryGetValue(id, out PanelGroup? g)) return;
                foreach (Guid p in g.Panels ?? Array.Empty<Guid>()) if (found.Add(p)) panels.Add(p);
                foreach (Guid child in g.Groups ?? Array.Empty<Guid>()) Walk(child);
            }

            Walk(groupId);
            return panels;
        }

        public static IReadOnlyList<Guid> PanelsOf(AccessAssignment assignment, IReadOnlyList<PanelGroup> groups)
        {
            var result = new List<Guid>();
            if (assignment.PanelGroup is Guid g) result.AddRange(PanelsOf(g, groups));
            if (assignment.Panel is Guid p && !result.Contains(p)) result.Add(p);
            return result;
        }

        public static IReadOnlyList<Guid> PanelsOf(Person person, IReadOnlyList<PanelGroup> groups) =>
            (person.Access ?? Array.Empty<AccessAssignment>()).SelectMany(a => PanelsOf(a, groups)).Distinct().ToList();

        public static IReadOnlyList<Guid> PanelsOf(SharedSchedule schedule, IReadOnlyList<PanelGroup> groups)
        {
            var result = new List<Guid>();
            if (schedule.PanelGroup is Guid g) result.AddRange(PanelsOf(g, groups));
            foreach (Guid p in schedule.Panels ?? Array.Empty<Guid>()) if (!result.Contains(p)) result.Add(p);
            return result;
        }

        /// <summary>The groups as a tree, top groups first (by name), each followed by the groups inside it, with their depth.</summary>
        public static IReadOnlyList<(PanelGroup Group, int Depth)> Tree(IReadOnlyList<PanelGroup> groups)
        {
            var byId = groups.GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First());
            var inside = new HashSet<Guid>(groups.SelectMany(g => g.Groups ?? Array.Empty<Guid>()));
            var result = new List<(PanelGroup, int)>();
            var placed = new HashSet<Guid>();
            void Walk(PanelGroup g, int depth, HashSet<Guid> path)
            {
                if (!path.Add(g.Id)) return;
                result.Add((g, depth));
                placed.Add(g.Id);
                foreach (PanelGroup child in (g.Groups ?? Array.Empty<Guid>()).Where(byId.ContainsKey).Select(id => byId[id]).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    Walk(child, depth + 1, new HashSet<Guid>(path));
                }
            }

            foreach (PanelGroup top in groups.Where(g => !inside.Contains(g.Id)).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)) Walk(top, 0, new HashSet<Guid>());

            // Groups only reachable through a cycle are still listed, at the top.
            foreach (PanelGroup rest in groups.Where(g => !placed.Contains(g.Id)).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)) Walk(rest, 0, new HashSet<Guid>());
            return result;
        }

        /// <summary>Putting <paramref name="child"/> inside <paramref name="parent"/> would make a group contain itself.</summary>
        public static bool WouldCycle(Guid parent, Guid child, IReadOnlyList<PanelGroup> groups)
        {
            if (parent == child) return true;
            var byId = groups.GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First());
            var seen = new HashSet<Guid>();
            var stack = new Stack<Guid>();
            stack.Push(child);
            while (stack.Count > 0)
            {
                Guid id = stack.Pop();
                if (id == parent) return true;
                if (!seen.Add(id) || !byId.TryGetValue(id, out PanelGroup? g)) continue;
                foreach (Guid c in g.Groups ?? Array.Empty<Guid>()) stack.Push(c);
            }

            return false;
        }

        /// <summary>A person's home building, in words (the first home assignment), or "—".</summary>
        public static string Home(Person person, Func<Guid, string> panelName, Func<Guid, string> groupName)
        {
            AccessAssignment? home = (person.Access ?? Array.Empty<AccessAssignment>()).FirstOrDefault(a => a.IsHome);
            if (home == null) return "—";
            return home.Panel is Guid p ? panelName(p) : home.PanelGroup is Guid g ? groupName(g) : "—";
        }
    }

    /// <summary>What changed between two versions of the shared programming, in plain words, and what is wrong with one.</summary>
    public static class SharedDiff
    {
        public static IReadOnlyList<string> Changes(SharedProgramming before, SharedProgramming after)
        {
            var lines = new List<string>();
            Compare(lines, "Person", before.People, after.People, p => p.Id, p => p.Name, Key);
            Compare(lines, "Permission Level", before.Profiles, after.Profiles, p => p.Id, p => p.Name, Key);
            Compare(lines, "Panel Group", before.Groups, after.Groups, g => g.Id, g => g.Name, Key);
            Compare(lines, "Schedule", before.Schedules, after.Schedules, s => s.Id, s => s.Name, Key);
            Compare(lines, "Holiday Calendar", before.Calendars, after.Calendars, c => c.Id, c => c.Name, Key);

            // A panel marked as having a schedule set up is a change of its own, though the schedule is the same.
            var was = new HashSet<PreparedSlot>(before.PreparedSlots);
            var now = new HashSet<PreparedSlot>(after.PreparedSlots);
            if (!was.SetEquals(now))
            {
                int said = lines.Count;
                foreach (SharedSchedule s in after.Schedules)
                {
                    int added = now.Count(p => p.Slot == s.Slot && p.Action == s.Action && !was.Contains(p));
                    int removed = was.Count(p => p.Slot == s.Slot && p.Action == s.Action && !now.Contains(p));
                    if (added > 0) lines.Add("Schedule " + s.Name + " · Marked as set up at " + added + (added == 1 ? " panel" : " panels"));
                    if (removed > 0) lines.Add("Schedule " + s.Name + " · Set-up mark taken off " + removed + (removed == 1 ? " panel" : " panels"));
                }

                if (lines.Count == said) lines.Add("Schedule set-up marks · Changed");
            }

            return lines;
        }

        private static void Compare<T>(List<string> lines, string kind, IReadOnlyList<T> before, IReadOnlyList<T> after, Func<T, Guid> id, Func<T, string> name, Func<T, string> key)
        {
            var old = before.GroupBy(id).ToDictionary(g => g.Key, g => g.First());
            var now = after.GroupBy(id).ToDictionary(g => g.Key, g => g.First());
            foreach (T item in after)
            {
                if (!old.TryGetValue(id(item), out T? was)) lines.Add(kind + " " + name(item) + " · Added");
                else if (key(was) != key(item)) lines.Add(kind + " " + name(item) + " · Changed");
            }

            foreach (T item in before.Where(b => !now.ContainsKey(id(b)))) lines.Add(kind + " " + name(item) + " · Removed");
        }

        private static string Join<T>(IEnumerable<T>? items) => string.Join(",", items ?? Enumerable.Empty<T>());

        private static string D(DateTime? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-";

        public static string Key(Person p) => string.Join("|", p.Name, p.UserNumber, p.HasPasscode, p.Credential?.SiteCode, p.Credential?.CardNumber, p.Credential?.Fob, p.UserGroup,
            string.Join(";", (p.Access ?? Array.Empty<AccessAssignment>()).Select(a => a.PanelGroup + "/" + a.Panel + "/" + a.Profile + "/" + Join(a.Areas) + "/" + a.IsHome)), D(p.ValidFrom), D(p.ValidUntil));

        public static string Key(AccessProfile p) => string.Join("|", p.Name, p.PanelLevel, Join((p.Allows ?? Array.Empty<int>()).OrderBy(x => x)));

        public static string Key(PanelGroup g) => string.Join("|", g.Name, Join((g.Panels ?? Array.Empty<Guid>()).OrderBy(x => x)), Join((g.Groups ?? Array.Empty<Guid>()).OrderBy(x => x)));

        public static string Key(SharedSchedule s) => string.Join("|", s.Name, s.Action, s.Slot, s.At, Join(s.Days), Join(s.Calendars), s.PanelGroup, Join(s.Panels), s.Enabled);

        public static string Key(HolidayCalendar c) => string.Join("|", c.Name, c.HolidayList, c.EveryYear, Join((c.Dates ?? Array.Empty<DateTime>()).Select(d => D(d))));

        /// <summary>What must be fixed before the shared programming can be applied, in plain words.</summary>
        public static IReadOnlyList<string> Problems(SharedProgramming model)
        {
            var problems = new List<string>();
            foreach (var dup in model.People.GroupBy(p => p.UserNumber).Where(g => g.Count() > 1))
            {
                problems.Add("User " + dup.Key + " is given to " + string.Join(" and ", dup.Select(p => p.Name)) + ". Each person needs a number of their own.");
            }

            foreach (Person p in model.People)
            {
                if (string.IsNullOrWhiteSpace(p.Name)) problems.Add("A person (user " + p.UserNumber + ") has no name.");
                if (p.UserNumber < 1 || p.UserNumber > 2000) problems.Add(p.Name + ": the user number must be from 1 to 2000.");
                if (p.ValidFrom is DateTime f && p.ValidUntil is DateTime u && u < f) problems.Add(p.Name + ": Valid Until is before Valid From.");
                if (p.Credential?.SiteCode is int sc && (sc < 0 || sc > 255)) problems.Add(p.Name + ": the site code must be from 0 to 255.");
                if (p.Credential?.CardNumber is int cn && (cn < 0 || cn > 65535)) problems.Add(p.Name + ": the card number must be from 0 to 65535.");
                foreach (AccessAssignment a in p.Access ?? Array.Empty<AccessAssignment>())
                {
                    if (a.Panel == null && a.PanelGroup == null) problems.Add(p.Name + ": an access line has no panels chosen.");
                    if (!model.Profiles.Any(x => x.Id == a.Profile)) problems.Add(p.Name + ": a place has no permission level chosen.");
                }
            }

            foreach (var dup in model.Profiles.GroupBy(p => p.PanelLevel).Where(g => g.Count() > 1))
            {
                problems.Add("Panel level " + dup.Key + " is used by " + string.Join(" and ", dup.Select(p => p.Name)) + ". Each profile needs a level of its own.");
            }

            foreach (AccessProfile p in model.Profiles)
            {
                if (p.PanelLevel < 1 || p.PanelLevel > 14) problems.Add(p.Name + ": the panel level must be from 1 to 14 (15 is the installer's).");
                if (string.IsNullOrWhiteSpace(p.Name)) problems.Add("A permission level (panel level " + p.PanelLevel + ") has no name.");
            }

            foreach (SharedSchedule s in model.Schedules)
            {
                if (s.Slot < 1 || s.Slot > 64) problems.Add(s.Name + ": the schedule slot must be from 1 to 64.");
                if (s.PanelGroup == null && (s.Panels?.Count ?? 0) == 0) problems.Add(s.Name + ": no panels chosen.");
            }

            foreach (var dup in model.Calendars.GroupBy(c => c.HolidayList).Where(g => g.Count() > 1))
            {
                problems.Add("Holiday list " + dup.Key + " is used by " + string.Join(" and ", dup.Select(c => c.Name)) + ". Each calendar needs a list of its own.");
            }

            foreach (HolidayCalendar c in model.Calendars)
            {
                if (c.HolidayList < 1 || c.HolidayList > 8) problems.Add(c.Name + ": the holiday list must be from 1 to 8.");
            }

            return problems;
        }

        /// <summary>A person's credential found by its words: "Site 42 · 10233", "Fob 3A91F2".</summary>
        public static string Credential(Credential? c)
        {
            if (c is null) return "—";
            var parts = new List<string>();
            if (c.CardNumber is int n) parts.Add((c.SiteCode is int s ? "Site " + s + " · " : string.Empty) + n);
            if (!string.IsNullOrWhiteSpace(c.Fob)) parts.Add("Fob " + c.Fob);
            return parts.Count == 0 ? "—" : string.Join(" · ", parts);
        }

        /// <summary>The person matches what was typed in Find: name, user number, card number or home building.</summary>
        public static bool Matches(Person person, string? find, string home)
        {
            string f = (find ?? string.Empty).Trim();
            if (f.Length == 0) return true;
            return person.Name.IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0
                || person.UserNumber.ToString(CultureInfo.InvariantCulture) == f
                || (person.Credential?.CardNumber?.ToString(CultureInfo.InvariantCulture) == f)
                || home.IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }
    }
}
