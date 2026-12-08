using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Reports
{
    /// <summary>
    /// Three made-up months for the demo site, so the reports and the longer time ranges have
    /// something to show before any panel is connected. Worked out from the day's number alone, so
    /// every run and every screen shows the same months. None of it is shown as real: the screens say
    /// "Demo Data" wherever it appears.
    /// </summary>
    public static class DemoHistory
    {
        private static readonly string[] Operators = { "Operator 3", "Operator 7", "Operator 12" };

        /// <summary>Users of the made-up panel, as its own log would name them for what they do at a keypad or with a card.</summary>
        private static readonly string[] PanelUsers = { "Operator 2", "Operator 4", "Cleaner 1" };
        private static readonly int[] NightHours = { 1, 2, 3, 2, 1, 22, 23, 3, 21, 4 };

        /// <summary>What the demo site's panels did on each of the days before today, oldest first.</summary>
        public static IReadOnlyList<PanelEvent> Events(SiteSnapshot site, DateTimeOffset now, int days = 90)
        {
            if (site is null) throw new ArgumentNullException(nameof(site));

            var events = new List<PanelEvent>();
            var today = new DateTimeOffset(now.Date, now.Offset);

            // Every point with where it is, in a fixed order. The ones that are in a state today come first:
            // the door that is in alarm today is the door that has been a problem all along.
            var points = site.Panels
                .SelectMany(p => p.Areas.SelectMany(a => a.Points.Select(pt => (Panel: p, Area: a, Point: pt))))
                .OrderByDescending(x => x.Point.Status == PointStatus.Alarm)
                .ThenBy(x => x.Panel.Name, StringComparer.Ordinal).ThenBy(x => x.Area.Number).ThenBy(x => x.Point.Number)
                .ToList();
            var troubled = points.Where(x => x.Point.Status == PointStatus.Trouble).Concat(points.Skip(3)).Take(3).ToList();
            var bypassed = points.Where(x => x.Point.Status == PointStatus.Bypassed).Concat(points.Skip(5)).Take(4).ToList();

            for (int d = days; d >= 1; d--)
            {
                DateTimeOffset day = today.AddDays(-d);
                bool weekend = day.DayOfWeek == DayOfWeek.Saturday || day.DayOfWeek == DayOfWeek.Sunday;

                // Opening and closing: each area that is kept armed is disarmed in the morning and armed in the evening.
                int index = 0;
                foreach (PanelState panel in site.Panels)
                {
                    foreach (AreaState area in panel.Areas.Where(a => a.IsArmed))
                    {
                        index++;
                        if (weekend && Roll(d, 100 + index, 4) != 0) continue;
                        int r = Roll(d, 200 + index, 1000);
                        // Disarming is named: from XProtect by an operator, at a keypad by one of the panel's users.
                        // Arming mostly is not, because a panel only says who armed once the exit delay has run out.
                        string by = r % 4 == 0 ? Operators[r % Operators.Length] : r % 4 == 3 ? string.Empty : PanelUsers[(r / 3) % PanelUsers.Length];
                        events.Add(Area(PanelEventKind.AreaDisarmed, day.AddHours(6.5).AddMinutes(r % 90), panel, area, by));
                        events.Add(Area(area.ArmState == ArmState.PartOn ? PanelEventKind.AreaPartOn : PanelEventKind.AreaAllOn,
                            day.AddHours(17.5).AddMinutes(r % 150), panel, area,
                            r % 5 == 0 ? Operators[(r / 7) % Operators.Length] : r % 5 == 1 ? "Automation" : string.Empty));
                    }
                }

                // Alarms: about one day in four has one, a few have two. A handful of points raise most of them.
                if (points.Count > 0 && Roll(d, 1000, 100) < 24)
                {
                    int count = Roll(d, 1100, 10) < 2 ? 2 : 1;
                    for (int n = 0; n < count; n++)
                    {
                        int pick = Roll(d, 1200 + n, 10);
                        var where = points[pick < 4 ? 0 : pick < 6 ? Math.Min(1, points.Count - 1) : pick < 8 ? Math.Min(2, points.Count - 1) : Roll(d, 1300 + n, Math.Min(8, points.Count))];
                        DateTimeOffset at = day.AddHours(NightHours[Roll(d, 1400 + n, NightHours.Length)]).AddMinutes(Roll(d, 1500 + n, 60)).AddSeconds(Roll(d, 1600 + n, 60));
                        int r = Roll(d, 1700 + n, 1000);

                        events.Add(Point(PanelEventKind.PointAlarm, at, where.Panel, where.Area, where.Point));
                        events.Add(Area(PanelEventKind.AreaDisarmed, at.AddSeconds(50 + r % 200), where.Panel, where.Area, r % 3 == 0 ? string.Empty : Operators[r % Operators.Length]));
                        events.Add(Point(PanelEventKind.PointRestored, at.AddSeconds(280 + r % 300), where.Panel, where.Area, where.Point));
                    }
                }

                // Troubles: now and then, mostly from the same sensor, and put right within a few hours.
                if (troubled.Count > 0 && Roll(d, 2000, 100) < 15)
                {
                    var where = troubled[Roll(d, 2100, 10) < 6 ? 0 : Roll(d, 2200, troubled.Count)];
                    DateTimeOffset at = day.AddHours(8 + Roll(d, 2300, 9)).AddMinutes(Roll(d, 2400, 60));
                    events.Add(Point(PanelEventKind.PointTrouble, at, where.Panel, where.Area, where.Point));
                    events.Add(Point(PanelEventKind.PointRestored, at.AddMinutes(30 + Roll(d, 2500, 170)), where.Panel, where.Area, where.Point));
                }

                // Bypasses: a door that is propped open for deliveries, bypassed for the working day.
                if (bypassed.Count > 0 && !weekend && Roll(d, 3000, 100) < 18)
                {
                    var where = bypassed[Roll(d, 3100, 10) < 6 ? 0 : Roll(d, 3200, bypassed.Count)];
                    int r = Roll(d, 3300, 1000);
                    DateTimeOffset at = day.AddHours(7).AddMinutes(r % 120);
                    events.Add(Point(PanelEventKind.PointBypassed, at, where.Panel, where.Area, where.Point, r % 2 == 0 ? Operators[r % Operators.Length] : string.Empty));
                    events.Add(Point(PanelEventKind.PointUnbypassed, at.AddHours(8).AddMinutes(r % 45), where.Panel, where.Area, where.Point));
                }

                // Doors: people come and go through each door on working days, and hardly at all at the weekend.
                // The first door of a panel is held unlocked through the working day by whoever opens up.
                int doorIndex = 0;
                foreach (PanelState panel in site.Panels)
                {
                    IReadOnlyList<DoorState> doors = panel.Doors ?? Array.Empty<DoorState>();
                    for (int i = 0; i < doors.Count; i++)
                    {
                        doorIndex++;
                        int passes = weekend ? Roll(d, 4000 + doorIndex, 2) : 2 + Roll(d, 4000 + doorIndex, 5);
                        for (int n = 0; n < passes; n++)
                        {
                            int r = Roll(d, 4100 + doorIndex * 20 + n, 1000);
                            events.Add(Door(PanelEventKind.DoorCycled, day.AddHours(7).AddMinutes(r % 660).AddSeconds(r % 60), panel, doors[i], PanelUsers[r % PanelUsers.Length]));
                        }

                        if (i == 0 && !weekend)
                        {
                            int r = Roll(d, 4500 + doorIndex, 1000);
                            events.Add(Door(PanelEventKind.DoorUnlocked, day.AddHours(8).AddMinutes(r % 40), panel, doors[i], PanelUsers[r % PanelUsers.Length]));
                            events.Add(Door(PanelEventKind.DoorLocked, day.AddHours(17).AddMinutes(r % 50), panel, doors[i], r % 3 == 0 ? string.Empty : PanelUsers[(r / 5) % PanelUsers.Length]));
                        }

                        // Once in a while a door is secured for the evening from XProtect, and released later.
                        if (Roll(d, 4600 + doorIndex, 100) < 4)
                        {
                            int r = Roll(d, 4700 + doorIndex, 1000);
                            events.Add(Door(PanelEventKind.DoorSecured, day.AddHours(19).AddMinutes(r % 30), panel, doors[i], Operators[r % Operators.Length]));
                            events.Add(Door(PanelEventKind.DoorLocked, day.AddHours(20).AddMinutes(r % 30), panel, doors[i], Operators[r % Operators.Length]));
                        }
                    }
                }

                // Connection: two panels each lose it once, for different lengths of time.
                for (int p = 1; p < site.Panels.Count; p++)
                {
                    int minutes = p == 1 && d == 12 ? 172 : p == 2 && d == 33 ? 43 : p == 2 && d == 5 ? 6 : 0;
                    if (minutes == 0) continue;
                    PanelState panel = site.Panels[p];
                    DateTimeOffset at = day.AddHours(13).AddMinutes(20);
                    events.Add(new PanelEvent(0, at, PanelEventKind.PanelOffline, panel.Id, panel.Name, 0, string.Empty, 0, string.Empty));
                    events.Add(new PanelEvent(0, at.AddMinutes(minutes), PanelEventKind.PanelOnline, panel.Id, panel.Name, 0, string.Empty, 0, string.Empty));
                }
            }

            return events.OrderBy(e => e.At).ToList();
        }

        private static PanelEvent Area(PanelEventKind kind, DateTimeOffset at, PanelState panel, AreaState area, string by = "") =>
            new PanelEvent(0, at, kind, panel.Id, panel.Name, area.Number, area.Name, 0, string.Empty, by);

        private static PanelEvent Point(PanelEventKind kind, DateTimeOffset at, PanelState panel, AreaState area, PointState point, string by = "") =>
            new PanelEvent(0, at, kind, panel.Id, panel.Name, area.Number, area.Name, point.Number, point.Name, by);

        /// <summary>A door's event belongs to the panel, not to an area, and carries the door's number and name where a point's would be.</summary>
        private static PanelEvent Door(PanelEventKind kind, DateTimeOffset at, PanelState panel, DoorState door, string by = "") =>
            new PanelEvent(0, at, kind, panel.Id, panel.Name, 0, string.Empty, door.Number, door.Name, by);

        /// <summary>A number from 0 up to, not including, <paramref name="sides"/>: always the same for the same day and purpose.</summary>
        private static int Roll(int day, int purpose, int sides)
        {
            unchecked
            {
                uint h = (uint)(day * 73856093) ^ (uint)(purpose * 19349663);
                h ^= h >> 13;
                h *= 0x5bd1e995;
                h ^= h >> 15;
                return (int)(h % (uint)Math.Max(1, sides));
            }
        }
    }
}
