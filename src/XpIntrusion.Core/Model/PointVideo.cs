using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Model
{
    /// <summary>What a point does that can bring its video into an Intrusion Point Video cell.</summary>
    [Flags]
    public enum PointVideoKinds
    {
        None = 0,
        Alarm = 1,

        /// <summary>The point faulted: a door or window opened, motion was seen.</summary>
        Open = 2,

        /// <summary>The point restored: back to normal.</summary>
        Closed = 4,
        Bypassed = 8,
    }

    /// <summary>A point of one panel, by number.</summary>
    public readonly struct PointKey : IEquatable<PointKey>
    {
        public PointKey(Guid panelId, int number)
        {
            PanelId = panelId;
            Number = number;
        }

        public Guid PanelId { get; }

        public int Number { get; }

        public bool Equals(PointKey other) => PanelId == other.PanelId && Number == other.Number;

        public override bool Equals(object? obj) => obj is PointKey other && Equals(other);

        public override int GetHashCode() => PanelId.GetHashCode() * 31 + Number;

        public override string ToString() => PanelId.ToString("N") + ":" + Number.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// What one Intrusion Point Video cell shows video for, and for how long. Kept with the view, as one line
    /// of text (<see cref="ToText"/>), so every operator who has the view gets the same cell.
    /// </summary>
    public sealed class PointVideoSettings
    {
        /// <summary>How long a point stays on screen with nothing newer, as offered: null keeps showing it.</summary>
        public static readonly IReadOnlyList<TimeSpan?> Durations = new TimeSpan?[] { null, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5) };

        /// <param name="waitingCamera">The camera shown live while the cell waits, or <see cref="Guid.Empty"/> for the waiting screen.</param>
        public PointVideoSettings(PointVideoKinds kinds, bool everyPoint, IEnumerable<PointKey>? points, TimeSpan? showFor, Guid waitingCamera = default)
        {
            Kinds = kinds & (PointVideoKinds.Alarm | PointVideoKinds.Open | PointVideoKinds.Closed | PointVideoKinds.Bypassed);
            EveryPoint = everyPoint;
            Points = (points ?? Array.Empty<PointKey>()).Where(p => p.Number > 0).Distinct().OrderBy(p => p.PanelId).ThenBy(p => p.Number).ToList();
            ShowFor = showFor.HasValue && showFor.Value <= TimeSpan.Zero ? null : showFor;
            WaitingCamera = waitingCamera;
            _set = new HashSet<PointKey>(Points);
        }

        private readonly HashSet<PointKey> _set;

        /// <summary>A cell just put in a view: alarms, opening and bypassing, on no point yet, back to waiting after a minute.</summary>
        public static PointVideoSettings Default { get; } =
            new PointVideoSettings(PointVideoKinds.Alarm | PointVideoKinds.Open | PointVideoKinds.Bypassed, false, null, TimeSpan.FromMinutes(1));

        public PointVideoKinds Kinds { get; }

        /// <summary>Every point of every panel, including points added later.</summary>
        public bool EveryPoint { get; }

        /// <summary>The points chosen, when not <see cref="EveryPoint"/>. In order: by panel, then number.</summary>
        public IReadOnlyList<PointKey> Points { get; }

        /// <summary>How long a point stays on screen with nothing newer; null keeps showing it until something newer.</summary>
        public TimeSpan? ShowFor { get; }

        /// <summary>
        /// The camera shown live while the cell waits (and again once a point's time is up), or <see cref="Guid.Empty"/>
        /// for the waiting screen.
        /// </summary>
        public Guid WaitingCamera { get; }

        public bool Watches(PointKey point) => EveryPoint || _set.Contains(point);

        /// <param name="waitingCamera">A camera to show while waiting; <see cref="Guid.Empty"/> for the waiting screen; null keeps what it is.</param>
        public PointVideoSettings With(PointVideoKinds? kinds = null, bool? everyPoint = null, IEnumerable<PointKey>? points = null, TimeSpan? showFor = null, bool keepShowing = false,
            Guid? waitingCamera = null) =>
            new PointVideoSettings(kinds ?? Kinds, everyPoint ?? EveryPoint, points ?? Points, keepShowing ? null : showFor ?? ShowFor, waitingCamera ?? WaitingCamera);

        /// <summary>One line: "kinds=Alarm,Open; every=0; after=60; points=&lt;panel&gt;:14,15|&lt;panel&gt;:3", and "; waiting=&lt;camera&gt;" when a camera is shown while waiting.</summary>
        public string ToText()
        {
            string kinds = string.Join(",", new[] { PointVideoKinds.Alarm, PointVideoKinds.Open, PointVideoKinds.Closed, PointVideoKinds.Bypassed }
                .Where(k => (Kinds & k) != 0).Select(k => k.ToString()));
            string points = string.Join("|", Points.GroupBy(p => p.PanelId)
                .Select(g => g.Key.ToString("N") + ":" + string.Join(",", g.Select(p => p.Number.ToString(CultureInfo.InvariantCulture)))));
            string after = ShowFor.HasValue ? ((int)ShowFor.Value.TotalSeconds).ToString(CultureInfo.InvariantCulture) : "0";
            string waiting = WaitingCamera == Guid.Empty ? string.Empty : "; waiting=" + WaitingCamera.ToString("N");
            return "kinds=" + kinds + "; every=" + (EveryPoint ? "1" : "0") + "; after=" + after + "; points=" + points + waiting;
        }

        /// <summary>Reads what <see cref="ToText"/> wrote. Nothing, or text it cannot read, gives <see cref="Default"/>; parts it cannot read are passed over.</summary>
        public static PointVideoSettings Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Default;
            PointVideoKinds kinds = Default.Kinds;
            bool every = Default.EveryPoint;
            TimeSpan? after = Default.ShowFor;
            Guid waiting = Guid.Empty;
            var points = new List<PointKey>();
            bool any = false;
            foreach (string part in text!.Split(';'))
            {
                int equals = part.IndexOf('=');
                if (equals < 0) continue;
                string key = part.Substring(0, equals).Trim();
                string value = part.Substring(equals + 1).Trim();
                switch (key)
                {
                    case "kinds":
                        any = true;
                        kinds = PointVideoKinds.None;
                        foreach (string name in value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (Enum.TryParse(name.Trim(), true, out PointVideoKinds kind)) kinds |= kind;
                        }

                        break;
                    case "every":
                        any = true;
                        every = value == "1";
                        break;
                    case "waiting":
                        any = true;
                        if (!Guid.TryParseExact(value, "N", out waiting)) waiting = Guid.Empty;
                        break;
                    case "after":
                        any = true;
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds)) after = seconds > 0 ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;
                        break;
                    case "points":
                        any = true;
                        foreach (string panel in value.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            int colon = panel.IndexOf(':');
                            if (colon < 0 || !Guid.TryParseExact(panel.Substring(0, colon).Trim(), "N", out Guid panelId)) continue;
                            foreach (string number in panel.Substring(colon + 1).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                            {
                                if (int.TryParse(number.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 0) points.Add(new PointKey(panelId, n));
                            }
                        }

                        break;
                }
            }

            return any ? new PointVideoSettings(kinds, every, points, after, waiting) : Default;
        }

        /// <summary>The kind of an event, as a cell counts it, or None for an event about anything but a point.</summary>
        public static PointVideoKinds KindOf(PanelEvent e)
        {
            if (e is null || e.PointNumber <= 0 || e.IsAboutDoor || e.IsAboutOutput || e.IsAboutDevice) return PointVideoKinds.None;
            switch (e.Kind)
            {
                case PanelEventKind.PointAlarm: return PointVideoKinds.Alarm;
                case PanelEventKind.PointFaulted: return PointVideoKinds.Open;
                case PanelEventKind.PointRestored: return PointVideoKinds.Closed;
                case PanelEventKind.PointBypassed: return PointVideoKinds.Bypassed;
                default: return PointVideoKinds.None;
            }
        }

        /// <summary>The event brings its point's video into the cell: a chosen kind, on a chosen point.</summary>
        public bool Matches(PanelEvent e)
        {
            PointVideoKinds kind = KindOf(e);
            return kind != PointVideoKinds.None && (Kinds & kind) != 0 && Watches(new PointKey(e.PanelId, e.PointNumber));
        }
    }

    /// <summary>
    /// Decides what an Intrusion Point Video cell shows. The newest matching event wins, except that an Open,
    /// Closed or Bypassed never takes an alarm off the screen: a newer alarm does. With nothing newer, the cell
    /// goes back to waiting once the settings' time has passed, or keeps showing the point.
    /// </summary>
    public sealed class PointVideoChooser
    {
        private PointVideoSettings _settings;

        public PointVideoChooser(PointVideoSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public PointVideoSettings Settings => _settings;

        /// <summary>The event whose point is on screen, or null while waiting.</summary>
        public PanelEvent? Current { get; private set; }

        /// <summary>When <see cref="Current"/> was put on screen, as the cell's clock says.</summary>
        public DateTimeOffset ShownAt { get; private set; }

        /// <summary>The last event shown, kept after the cell goes back to waiting, for "Last shown".</summary>
        public PanelEvent? LastShown { get; private set; }

        /// <summary>New settings. What is on screen stays only if they still bring it in.</summary>
        /// <returns>True when what the cell shows changed.</returns>
        public bool Use(PointVideoSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            if (Current == null || settings.Matches(Current)) return false;
            Current = null;
            return true;
        }

        /// <summary>Takes events that have just happened, oldest first.</summary>
        /// <returns>True when what the cell shows changed.</returns>
        public bool Take(IEnumerable<PanelEvent> events, DateTimeOffset now)
        {
            bool changed = false;
            foreach (PanelEvent e in events)
            {
                if (!_settings.Matches(e)) continue;

                // An alarm on screen gives way only to another alarm.
                bool alarm = PointVideoSettings.KindOf(e) == PointVideoKinds.Alarm;
                if (Current != null && PointVideoSettings.KindOf(Current) == PointVideoKinds.Alarm && !alarm && !TimedOut(now)) continue;

                Current = e;
                LastShown = e;
                ShownAt = now;
                changed = true;
            }

            return changed;
        }

        /// <summary>The clock moved on: back to waiting once the time to show has passed.</summary>
        /// <returns>True when what the cell shows changed.</returns>
        public bool Tick(DateTimeOffset now)
        {
            if (Current == null || !TimedOut(now)) return false;
            Current = null;
            return true;
        }

        private bool TimedOut(DateTimeOffset now) => _settings.ShowFor.HasValue && now - ShownAt >= _settings.ShowFor.Value;
    }

    /// <summary>The words an Intrusion Point Video cell shows.</summary>
    public static class PointVideoText
    {
        /// <summary>"Alarm", "Open", "Closed", "Bypassed".</summary>
        public static string Label(PointVideoKinds kind) => kind == PointVideoKinds.None ? string.Empty : kind.ToString();

        /// <summary>"Alarm, Open or Bypassed".</summary>
        public static string Kinds(PointVideoKinds kinds)
        {
            var names = new[] { PointVideoKinds.Alarm, PointVideoKinds.Open, PointVideoKinds.Closed, PointVideoKinds.Bypassed }
                .Where(k => (kinds & k) != 0).Select(Label).ToList();
            if (names.Count == 0) return string.Empty;
            if (names.Count == 1) return names[0];
            return string.Join(", ", names.Take(names.Count - 1)) + " or " + names[names.Count - 1];
        }

        /// <summary>The waiting line: "Waiting for Alarm, Open or Bypassed", or what is missing.</summary>
        public static string Waiting(PointVideoSettings settings)
        {
            if (settings.Kinds == PointVideoKinds.None) return "Nothing Is Chosen to Show";
            if (!settings.EveryPoint && settings.Points.Count == 0) return "No Points Are Chosen Yet";
            return "Waiting for " + Kinds(settings.Kinds);
        }

        /// <summary>Under the waiting line: which points, or where to choose them.</summary>
        public static string Watching(PointVideoSettings settings, IReadOnlyDictionary<Guid, string> panelNames)
        {
            if (settings.Kinds == PointVideoKinds.None || (!settings.EveryPoint && settings.Points.Count == 0))
            {
                return "Choose them in this cell's properties, in the Smart Client's setup mode.";
            }

            return "On " + Points(settings, panelNames);
        }

        /// <summary>"every point", "6 points · Headquarters", "1 point · Annex", "9 points on 2 panels".</summary>
        public static string Points(PointVideoSettings settings, IReadOnlyDictionary<Guid, string> panelNames)
        {
            if (settings.EveryPoint) return "every point";
            int count = settings.Points.Count;
            string points = count == 1 ? "1 point" : count.ToString(CultureInfo.InvariantCulture) + " points";
            var panels = settings.Points.Select(p => p.PanelId).Distinct().ToList();
            if (panels.Count == 1) return points + " · " + UnitNames.Panel(panelNames.TryGetValue(panels[0], out string? name) ? name : null);
            return points + " on " + panels.Count.ToString(CultureInfo.InvariantCulture) + " panels";
        }

        /// <summary>"P14 - Loading Dock Door · Alarm · 2:14 AM".</summary>
        public static string LastShown(PanelEvent e, DateTimeOffset now) =>
            "Last shown: " + UnitNames.Of(e) + " · " + Label(PointVideoSettings.KindOf(e)) + " · " + Clock(e.At, now, false);

        /// <summary>"A2 - Warehouse · Headquarters".</summary>
        public static string Where(PanelEvent e)
        {
            string area = UnitNames.AreaOf(e);
            string panel = UnitNames.Panel(e.PanelName);
            return area.Length > 0 ? area + " · " + panel : panel;
        }

        /// <summary>"2:14:07 AM · 00:12 Ago", with "· By Front Desk" when the panel said who.</summary>
        public static string When(PanelEvent e, DateTimeOffset now)
        {
            string text = Clock(e.At, now, true) + " · " + AgeText.Format(now - e.At);
            return string.IsNullOrWhiteSpace(e.By) ? text : text + " · By " + e.By.Trim();
        }

        private static string Clock(DateTimeOffset at, DateTimeOffset now, bool seconds)
        {
            DateTimeOffset local = at.ToOffset(now.Offset);
            string time = local.ToString(seconds ? "h:mm:ss tt" : "h:mm tt", CultureInfo.InvariantCulture);
            return local.Date == now.Date ? time : local.ToString("MMM d", CultureInfo.InvariantCulture) + " · " + time;
        }
    }
}
