using System;
using System.Collections.Generic;
using XpIntrusion.Core.Events;

namespace XpIntrusion.Core.Tests;

/// <summary>
/// Made-up history for many panels, shaped like a real one: most of a day's events are doors and windows
/// opening and closing (faulted, restored), then card holders cycling doors, arming and disarming,
/// and a few alarms, troubles and bypasses. About 700 events per panel per day, as the real B9512G
/// that this was built against produces (400 to 900). Always the same for the same seed.
/// </summary>
public static class SyntheticHistory
{
    public sealed record Panel(Guid Id, string Name);

    public static IReadOnlyList<Panel> Panels(int count)
    {
        var panels = new List<Panel>(count);
        for (int p = 0; p < count; p++)
        {
            var bytes = new byte[16];
            BitConverter.GetBytes(p + 1).CopyTo(bytes, 0);
            bytes[15] = 0x5A;
            panels.Add(new Panel(new Guid(bytes), "Site " + (p + 1).ToString("000") + " Panel"));
        }

        return panels;
    }

    private static readonly string[] Rooms = { "Front Door", "Back Door", "Kitchen Window", "Lobby Motion", "Office Window", "Garage Door", "Hall Motion", "Stock Room Door", "Loading Dock", "Side Gate" };

    /// <summary>One UTC day of events for every panel, in time order, not yet numbered.</summary>
    public static List<PanelEvent> Day(IReadOnlyList<Panel> panels, DateTime utcDay, int seed = 1)
    {
        var events = new List<PanelEvent>(panels.Count * 720);
        var random = new Random(seed * 7919 + utcDay.DayOfYear * 31 + utcDay.Year);
        DateTimeOffset start = new DateTimeOffset(DateTime.SpecifyKind(utcDay.Date, DateTimeKind.Unspecified), TimeSpan.Zero);
        DateTimeOffset At(int fromHour, int toHour) => start.AddSeconds(random.Next(fromHour * 3600, toHour * 3600));

        foreach (Panel panel in panels)
        {
            PanelEvent E(PanelEventKind kind, DateTimeOffset at, int area, int point, string pointName, string by = "") =>
                new PanelEvent(0, at, kind, panel.Id, panel.Name, area, area > 0 ? "Area " + area : string.Empty, point, pointName, by);

            // Openings and closings, all day, busiest in working hours.
            for (int i = 0; i < 300; i++)
            {
                int point = 1 + random.Next(104), area = 1 + (point - 1) / 13;
                DateTimeOffset at = random.Next(4) == 0 ? At(0, 24) : At(7, 19);
                string name = Rooms[point % Rooms.Length];
                events.Add(E(PanelEventKind.PointFaulted, at, area, point, name));
                events.Add(E(PanelEventKind.PointRestored, at.AddSeconds(5 + random.Next(600)), area, point, name));
            }

            // Card holders through the doors.
            for (int i = 0; i < 80; i++)
            {
                int door = 1 + random.Next(4);
                events.Add(E(PanelEventKind.DoorCycled, At(7, 19), 0, door, "Door " + door, "User " + (1 + random.Next(40))));
            }

            // Opening and closing up: each area disarmed in the morning and armed at night.
            for (int area = 1; area <= 8; area++)
            {
                string who = "User " + (1 + random.Next(40));
                events.Add(E(PanelEventKind.AreaDisarmed, At(6, 9), area, 0, string.Empty, who));
                events.Add(E(random.Next(3) == 0 ? PanelEventKind.AreaPartOn : PanelEventKind.AreaAllOn, At(17, 23), area, 0, string.Empty, random.Next(4) == 0 ? "Automation" : who));
            }

            if (random.Next(3) == 0)
            {
                int point = 1 + random.Next(104), area = 1 + (point - 1) / 13;
                DateTimeOffset at = At(0, 24);
                events.Add(E(PanelEventKind.PointAlarm, at, area, point, Rooms[point % Rooms.Length]));
                events.Add(E(PanelEventKind.PointRestored, at.AddMinutes(3), area, point, Rooms[point % Rooms.Length]));
            }

            if (random.Next(2) == 0)
            {
                int point = 1 + random.Next(104), area = 1 + (point - 1) / 13;
                DateTimeOffset at = At(0, 24);
                events.Add(E(PanelEventKind.PointTrouble, at, area, point, Rooms[point % Rooms.Length]));
                events.Add(E(PanelEventKind.PointRestored, at.AddMinutes(40), area, point, Rooms[point % Rooms.Length]));
            }

            if (random.Next(2) == 0)
            {
                int point = 1 + random.Next(104), area = 1 + (point - 1) / 13;
                DateTimeOffset at = At(7, 10);
                events.Add(E(PanelEventKind.PointBypassed, at, area, point, Rooms[point % Rooms.Length], "User " + (1 + random.Next(40))));
                events.Add(E(PanelEventKind.PointUnbypassed, at.AddHours(8), area, point, Rooms[point % Rooms.Length]));
            }

            events.Add(E(PanelEventKind.OutputOn, At(18, 20), 0, 1, "Yard Lights"));
            events.Add(E(PanelEventKind.OutputOff, At(5, 7), 0, 1, "Yard Lights"));
            if (random.Next(20) == 0)
            {
                DateTimeOffset at = At(0, 24);
                events.Add(new PanelEvent(0, at, PanelEventKind.PanelOffline, panel.Id, panel.Name, 0, string.Empty, 0, string.Empty));
                events.Add(new PanelEvent(0, at.AddMinutes(4), PanelEventKind.PanelOnline, panel.Id, panel.Name, 0, string.Empty, 0, string.Empty));
            }
        }

        // Restores can spill past midnight; the day keeps only its own.
        events.RemoveAll(e => e.At.UtcDateTime.Date != utcDay.Date);
        events.Sort((a, b) => a.At.CompareTo(b.At));
        return events;
    }

    /// <summary>Numbers events in order, continuing from <paramref name="last"/>.</summary>
    public static List<PanelEvent> Numbered(List<PanelEvent> events, ref long last)
    {
        var numbered = new List<PanelEvent>(events.Count);
        foreach (PanelEvent e in events) numbered.Add(e with { Number = ++last });
        return numbered;
    }
}
