using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Reports
{
    /// <summary>
    /// The reports about people, doors and how a panel is set up. The first two are worked out from
    /// the history like every other report. The last three (users, devices, schedules) say how the
    /// panel stands now, from what the Event Server last read from it: that is only known on the
    /// Event Server, and to the made-up site of the demo.
    /// </summary>
    public static partial class ReportBuilder
    {
        /// <summary>Names an event can carry that stand for a system, not a person.</summary>
        private static readonly string[] Systems = { "Automation", "Keyswitch", "Remote Programming" };

        private static readonly string[] DayNames = { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };

        // ---- People ----

        /// <summary>
        /// Who worked the panels: everyone an event names, whether they asked from XProtect or did it
        /// at a keypad or with a card. Each is counted under the name the event carries.
        /// </summary>
        private static Report ActivityByPerson(Context c)
        {
            List<PanelEvent> actions = c.Events.Where(e => ActionColumn(e.Kind) >= 0).ToList();
            List<PanelEvent> named = actions.Where(e => e.By.Length > 0).ToList();
            int all = W(actions);
            int unnamed = all - W(named);

            // One line for each name: how often they armed, disarmed, bypassed, worked a door, switched an output.
            int[] Counts(IEnumerable<PanelEvent> events)
            {
                var counts = new int[5];
                foreach (PanelEvent e in events) counts[ActionColumn(e.Kind)] += e.Weight;
                return counts;
            }

            var people = named.GroupBy(e => e.By, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Name: g.OrderBy(e => e.Number).First().By, Counts: Counts(g), Total: g.Sum(e => e.Weight)))
                .OrderByDescending(p => p.Total).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            List<ReportBar> bars = TopBars(people.Select(p => (p.Name, p.Total)), "Action", "Actions", "All Other People");
            if (unnamed > 0)
            {
                bars.Add(new ReportBar("Not Named", unnamed, Number(unnamed), Count(unnamed, "Action", "Actions") + " · " + Percent(unnamed, all) + " of " + Number(all)));
            }

            var rows = new List<IReadOnlyList<string>>();
            IReadOnlyList<string> Row(string name, int[] counts, int total) =>
                new[] { name }.Concat(counts.Select(Number)).Concat(new[] { Number(total) }).ToList();
            foreach (var person in people) rows.Add(Row(person.Name, person.Counts, person.Total));
            if (unnamed > 0) rows.Add(Row("Not Named", Counts(actions.Where(e => e.By.Length == 0)), unnamed));

            int persons = people.Count(p => !IsSystem(p.Name));
            var said = new List<string>();
            if (all == 0)
            {
                said.Add("Nothing was armed, disarmed, bypassed or switched, and no door was worked.");
            }
            else
            {
                if (people.Count > 0) said.Add(people[0].Name + " did the most: " + Count(people[0].Total, "action", "actions") + ".");
                foreach (var system in people.Skip(1).Where(p => IsSystem(p.Name))) said.Add(system.Name + " made " + Number(system.Total) + ".");
                if (unnamed > 0)
                {
                    said.Add(Number(unnamed) + " more " + (unnamed == 1 ? "was" : "were") + " not named: the panel did not say who, or did "
                        + (unnamed == 1 ? "it" : "them") + " by itself.");
                }
            }

            return c.Report(ReportForm.Bars, Number(persons), (persons == 1 ? "Person" : "People") + " Who Worked a Panel in the " + c.RangeText, said, "Person", "Actions", bars,
                detail: new ReportTable(new[] { "Person", "Armed", "Disarmed", "Bypassed", "Doors", "Outputs", "All Actions" }, rows));
        }

        /// <summary>
        /// The panel's users under the user group each is in, with each user's authority. How the
        /// panel is set up, not something that happened, so the time range does not come into it.
        /// </summary>
        private static Report UsersByGroup(Context c)
        {
            List<PanelState> read = c.Panels.Where(p => p.Programming?.Users != null && p.Programming.UserGroups != null).ToList();
            bool many = c.Panels.Count > 1;

            var counted = new List<(string Label, int Count)>();
            var rows = new List<IReadOnlyList<string>>();
            int users = 0, inNone = 0, powerless = 0;
            foreach (PanelState panel in read)
            {
                PanelProgramming programming = panel.Programming!;
                Dictionary<int, string> levels = (programming.AuthorityLevels ?? Array.Empty<PanelAuthorityLevel>())
                    .GroupBy(l => l.Number).ToDictionary(g => g.Key, g => g.First().Name);

                foreach (PanelUserGroup group in programming.ListedGroups())
                {
                    List<PanelUser> members = programming.Users!.Where(u => u.Group == group.Number).OrderBy(u => u.Number).ToList();
                    string name = PanelProgramming.GroupName(group);
                    counted.Add((many ? name + " · " + panel.Name : name, members.Count));

                    foreach (PanelUser user in members)
                    {
                        users++;
                        if (group.Number == 0) inNone++;
                        if (user.Authority.Count == 0) powerless++;

                        var row = new List<string> { Numbered("User", user.Number, user.Name) };
                        if (many) row.Add(panel.Name);
                        row.Add(group.Number == 0 ? "None" : name);
                        row.Add(PanelItems.AuthorityText(user, levels));
                        rows.Add(row);
                    }
                }
            }

            var said = new List<string>();
            if (c.Panels.Count == 0) said.Add("No panel is set up.");
            else if (read.Count == 0) said.Add("The users have not been read from " + (many ? "any panel" : "the panel") + " yet.");
            else if (users == 0) said.Add("No user is set up.");
            else
            {
                said.Add(inNone == 0 ? (users == 1 ? "The user is in a user group." : "All " + Number(users) + " are in a user group.")
                    : inNone == users ? (users == 1 ? "The user is in no user group." : "None of them is in a user group.")
                    : Are(users - inNone) + " in a user group and " + Are(inNone) + " in none.");
                if (powerless > 0) said.Add(Are(powerless) + " without authority in any area.");
            }

            var headings = new List<string> { "User" };
            if (many) headings.Add("Panel");
            headings.Add("User Group");
            headings.Add("Authority");
            return c.Report(ReportForm.Bars, Number(users), (users == 1 ? "User" : "Users") + " on " + c.Where, said, "User Group", "Users",
                TopBars(counted, "User", "Users", "All Other Groups"), SetUpNote(c, read, "users"), new ReportTable(headings, rows), fromHistory: false);
        }

        // ---- Doors ----

        /// <summary>How often each door was cycled, unlocked and secured, day by day. A door locking again is not counted: it is the end of one of those.</summary>
        private static Report DoorActivity(Context c)
        {
            List<PanelEvent> actions = c.Events.Where(e => DoorColumn(e.Kind) >= 0 && DoorColumn(e.Kind) < 3).ToList();
            List<PanelEvent> troubles = c.Of(PanelEventKind.DoorTrouble);

            // One line for each door the panels have, and for any door the history names that they no longer have.
            var doors = new Dictionary<(Guid Panel, int Number), (string Label, int[] Counts)>();
            string Label(int number, string name, string panel) => UnitNames.Door(number, name) + (c.ManyPanels ? " · " + panel : string.Empty);
            foreach (PanelState panel in c.Panels)
            {
                foreach (DoorState door in panel.Doors ?? Array.Empty<DoorState>()) doors[(panel.Id, door.Number)] = (Label(door.Number, door.Name, panel.Name), new int[4]);
            }

            foreach (PanelEvent e in actions.Concat(troubles).OrderBy(e => e.At).ThenBy(e => e.Number))
            {
                var key = (e.PanelId, e.PointNumber);
                int[] counts = doors.TryGetValue(key, out var known) ? known.Counts : new int[4];
                counts[DoorColumn(e.Kind)] += e.Weight;

                // A door keeps the name it had the last time it was counted.
                doors[key] = (Label(e.PointNumber, e.PointName, e.PanelName), counts);
            }

            var ordered = doors.Values
                .Select(d => (d.Label, d.Counts, Total: d.Counts[0] + d.Counts[1] + d.Counts[2]))
                .OrderByDescending(d => d.Total).ThenBy(d => d.Label, StringComparer.OrdinalIgnoreCase)
                .ToList();
            List<IReadOnlyList<string>> rows = ordered
                .Select(d => (IReadOnlyList<string>)new[] { d.Label, Number(d.Counts[0]), Number(d.Counts[1]), Number(d.Counts[2]), Number(d.Counts[3]), Number(d.Total) })
                .ToList();

            var said = new List<string>();
            int doorActions = W(actions);
            if (doorActions == 0)
            {
                bool unread = c.Panels.Count > 0 && c.Panels.All(p => p.Doors == null);
                bool none = c.Panels.Count > 0 && !unread && doors.Count == 0;
                said.Add(unread ? "The doors have not been read from " + (c.Panels.Count > 1 ? "any panel" : "the panel") + " yet."
                    : none ? (c.Panels.Count > 1 ? "No panel has a door." : "The panel has no doors.")
                    : "No door was cycled, unlocked or secured.");
            }
            else
            {
                int cycles = W(actions.Where(e => e.Kind == PanelEventKind.DoorCycled));
                int unlocks = W(actions.Where(e => e.Kind == PanelEventKind.DoorUnlocked));
                int secures = doorActions - cycles - unlocks;
                said.Add(Count(cycles, "cycle", "cycles") + ", " + Count(unlocks, "unlock", "unlocks") + " and " + Count(secures, "secure", "secures") + ".");
                if (ordered.Count(d => d.Total > 0) > 1) said.Add(ordered[0].Label + " was worked most: " + Times(ordered[0].Total) + ".");
            }

            int doorTroubles = W(troubles);
            if (doorTroubles > 0) said.Add(Count(doorTroubles, "door trouble", "door troubles") + " " + (doorTroubles == 1 ? "was" : "were") + " reported.");

            return c.Report(ReportForm.Columns, Number(doorActions), (doorActions == 1 ? "Door Action" : "Door Actions") + " in the " + c.RangeText, said,
                "Day", "Door Actions", c.PerDay(actions, "Door Action", "Door Actions"),
                detail: new ReportTable(new[] { "Door", "Cycled", "Unlocked", "Secured", "Trouble", "All Actions" }, rows));
        }

        // ---- How a panel is set up ----

        /// <summary>The keypads and modules that answer on the panel's bus, and how each stands.</summary>
        private static Report Devices(Context c)
        {
            List<PanelState> read = c.Panels.Where(p => p.Programming?.Devices != null).ToList();
            bool many = c.Panels.Count > 1;
            var devices = read.SelectMany(p => p.Programming!.Devices!.OrderBy(d => KindOrder(d.Kind)).ThenBy(d => d.Address).Select(d => (Panel: p, Device: d))).ToList();

            List<ReportBar> bars = TopBars(devices.GroupBy(d => d.Device.Kind).OrderBy(g => KindOrder(g.Key)).Select(g => (KindNames(g.Key), g.Count())),
                "Device", "Devices", "All Other Devices");

            var rows = new List<IReadOnlyList<string>>();
            foreach (var d in devices)
            {
                var row = new List<string> { d.Device.Name };
                if (many) row.Add(d.Panel.Name);
                row.Add(d.Device.StatusText);
                row.Add(d.Device.Firmware.Length > 0 ? d.Device.Firmware : "Not Told");
                row.Add(d.Device.Millivolts == null ? string.Empty : (d.Device.Millivolts.Value / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " V");
                rows.Add(row);
            }

            int count = devices.Count;
            var said = new List<string>();
            if (c.Panels.Count == 0) said.Add("No panel is set up.");
            else if (read.Count == 0) said.Add("The devices have not been read from " + (many ? "any panel" : "the panel") + " yet.");
            else if (count == 0) said.Add("No keypad or module answered on the bus.");
            else
            {
                int silent = devices.Count(d => !d.Device.Answering);
                int tampered = devices.Count(d => d.Device.Answering && d.Device.Tampered);
                int trouble = devices.Count(d => d.Device.Answering && !d.Device.Tampered && d.Device.Trouble);
                if (silent + tampered + trouble == 0) said.Add(count == 1 ? "It is answering, with no tamper and no trouble." : "All are answering, with no tamper and no trouble.");
                if (silent > 0) said.Add(Are(silent) + " not answering.");
                if (tampered > 0) said.Add(Are(tampered) + " tampered.");
                if (trouble > 0) said.Add(Are(trouble) + " in trouble.");
            }

            // Said where every device listed is answering: a read from a real panel only ever lists those.
            string note = SetUpNote(c, read, "devices");
            if (read.Count > 0 && devices.All(d => d.Device.Answering))
            {
                note += " Only devices that answer are read from a panel. One that has stopped answering is marked Not Answering under its panel in the Management Client.";
            }

            var headings = new List<string> { "Device" };
            if (many) headings.Add("Panel");
            headings.AddRange(new[] { "Status", "Firmware", "Voltage" });
            return c.Report(ReportForm.Bars, Number(count), (count == 1 ? "Device" : "Devices") + " on " + c.Where, said, "Kind of Device", "Devices",
                bars, note.Trim(), new ReportTable(headings, rows), fromHistory: false);
        }

        /// <summary>The schedules that are set up, when each runs, and how many are on for each day of the week.</summary>
        private static Report Schedules(Context c)
        {
            List<PanelState> read = c.Panels.Where(p => p.Programming?.Schedules != null).ToList();
            bool many = c.Panels.Count > 1;
            var schedules = read.SelectMany(p => p.Programming!.Schedules!.OrderBy(s => s.Number).Select(s => (Panel: p, Schedule: s))).ToList();

            // One column for each day of the week: the schedules that are on and run that day.
            var bars = new List<ReportBar>();
            for (int day = 0; day < 7; day++)
            {
                int on = schedules.Count(s => s.Schedule.Enabled && day < s.Schedule.Days.Count && s.Schedule.Days[day]);
                bars.Add(new ReportBar(DayNames[day].Substring(0, 3), on, Number(on), DayNames[day] + " · " + Count(on, "Schedule On", "Schedules On")));
            }

            var rows = new List<IReadOnlyList<string>>();
            foreach (var s in schedules)
            {
                var row = new List<string> { "Schedule " + s.Schedule.Number.ToString(CultureInfo.InvariantCulture) };
                if (many) row.Add(s.Panel.Name);
                row.Add(s.Schedule.DaysText + " at " + s.Schedule.TimeText);
                row.Add(s.Schedule.Enabled ? "Yes" : "No");
                row.Add(s.Schedule.SkipsHolidays ? "Does Not Run" : "Runs as on Any Day");
                row.Add(s.Schedule.EditableAtKeypad ? "Yes" : "No");
                rows.Add(row);
            }

            int count = schedules.Count, enabled = schedules.Count(s => s.Schedule.Enabled);
            var said = new List<string>();
            if (c.Panels.Count == 0) said.Add("No panel is set up.");
            else if (read.Count == 0) said.Add("The schedules have not been read from " + (many ? "any panel" : "the panel") + " yet.");
            else if (count == 0) said.Add("No schedule is set up.");
            else
            {
                said.Add(enabled == count ? (count == 1 ? "It is on." : "All are on.")
                    : enabled == 0 ? (count == 1 ? "It is off." : "All are off.")
                    : Are(enabled) + " on and " + Are(count - enabled) + " off.");
                said.Add("What a schedule does when it runs is set in the panel's programming and is not told.");
            }

            var headings = new List<string> { "Schedule" };
            if (many) headings.Add("Panel");
            headings.AddRange(new[] { "Runs", "On", "On Holidays", "Time Can Be Changed at a Keypad" });
            return c.Report(ReportForm.Columns, Number(count), (count == 1 ? "Schedule" : "Schedules") + " Set Up on " + c.Where, said, "Day of the Week", "Schedules On",
                bars, SetUpNote(c, read, "schedules"), new ReportTable(headings, rows), fromHistory: false);
        }

        // ---- The words ----

        /// <summary>Which column of the people's table an event counts in: armed, disarmed, bypassed, doors, outputs. -1 for what nobody does.</summary>
        private static int ActionColumn(PanelEventKind kind)
        {
            switch (kind)
            {
                case PanelEventKind.AreaAllOn:
                case PanelEventKind.AreaPartOn: return 0;
                case PanelEventKind.AreaDisarmed: return 1;
                case PanelEventKind.PointBypassed:
                case PanelEventKind.PointUnbypassed: return 2;
                case PanelEventKind.DoorCycled:
                case PanelEventKind.DoorUnlocked:
                case PanelEventKind.DoorLocked:
                case PanelEventKind.DoorSecured: return 3;
                case PanelEventKind.OutputOn:
                case PanelEventKind.OutputOff: return 4;
                default: return -1;
            }
        }

        /// <summary>Which column of the doors' table an event counts in: cycled, unlocked, secured, trouble. -1 for anything else.</summary>
        private static int DoorColumn(PanelEventKind kind)
        {
            switch (kind)
            {
                case PanelEventKind.DoorCycled: return 0;
                case PanelEventKind.DoorUnlocked: return 1;
                case PanelEventKind.DoorSecured: return 2;
                case PanelEventKind.DoorTrouble: return 3;
                default: return -1;
            }
        }

        private static bool IsSystem(string name) => Systems.Contains(name, StringComparer.OrdinalIgnoreCase);

        /// <summary>"1 is", "4 are": the start of a sentence about some of what was counted.</summary>
        private static string Are(int n) => n == 1 ? "1 is" : Number(n) + " are";

        /// <summary>"Door 2 · Server Room", or "Door 2" when it has no name of its own.</summary>
        private static string Numbered(string what, int number, string name)
        {
            string numbered = what + " " + number.ToString(CultureInfo.InvariantCulture);
            string trimmed = (name ?? string.Empty).Trim();
            return trimmed.Length == 0 || string.Equals(trimmed, numbered, StringComparison.OrdinalIgnoreCase) ? numbered : numbered + " · " + trimmed;
        }

        /// <summary>"Annex", "Annex and Depot", "Annex, Depot and Yard".</summary>
        private static string Listed(IReadOnlyList<string> names) =>
            names.Count == 0 ? string.Empty
            : names.Count == 1 ? names[0]
            : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];

        /// <summary>
        /// What a report on how a panel is set up says under itself: that it is how things stand now,
        /// and which panels it could not speak for.
        /// </summary>
        private static string SetUpNote(Context c, List<PanelState> read, string what)
        {
            if (c.Panels.Count == 0) return string.Empty;
            if (read.Count == 0) return "A panel's " + what + " are read when it connects and about once an hour after that.";

            var notes = new List<string>
            {
                "This is how " + (read.Count == 1 ? "the panel is" : "the panels are") + " set up now, as last read. The time range does not apply.",
            };
            List<string> unread = c.Panels.Where(p => !read.Contains(p)).Select(p => p.Name).ToList();
            if (unread.Count > 0) notes.Add("The " + what + " of " + Listed(unread) + " have not been read yet.");
            return string.Join(" ", notes);
        }

        /// <summary>Keypads first, then what people touch less.</summary>
        private static int KindOrder(PanelDeviceKind kind)
        {
            switch (kind)
            {
                case PanelDeviceKind.Keypad: return 0;
                case PanelDeviceKind.DoorController: return 1;
                case PanelDeviceKind.InputModule: return 2;
                case PanelDeviceKind.OutputModule: return 3;
                case PanelDeviceKind.PowerSupply: return 4;
                case PanelDeviceKind.NetworkModule: return 5;
                default: return 6;
            }
        }

        /// <summary>A kind of device as the heading of the devices of that kind.</summary>
        private static string KindNames(PanelDeviceKind kind)
        {
            switch (kind)
            {
                case PanelDeviceKind.Keypad: return "Keypads";
                case PanelDeviceKind.DoorController: return "Door Controllers";
                case PanelDeviceKind.InputModule: return "Input Modules";
                case PanelDeviceKind.OutputModule: return "Output Modules";
                case PanelDeviceKind.PowerSupply: return "Power Supplies";
                case PanelDeviceKind.NetworkModule: return "Network Modules";
                default: return "Wireless Receivers";
            }
        }
    }
}
