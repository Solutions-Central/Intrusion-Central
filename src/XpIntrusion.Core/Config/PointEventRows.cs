using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Config
{
    /// <summary>
    /// One point on the Management Client's Point Events page (Rules and Events, Intrusion Events): whether its
    /// Faulted and Restored events are kept, and what kind of device it is, as chosen and as changed on the page.
    /// </summary>
    public sealed class PointEventRow
    {
        private readonly PointKind? _chosenKindAtStart;
        private readonly bool? _choiceAtStart;
        private readonly PointKind _guess;

        public PointEventRow(Guid panelId, PointState point, int areaNumber, string areaName, ThingSetting setting)
        {
            if (point is null) throw new ArgumentNullException(nameof(point));
            if (setting is null) throw new ArgumentNullException(nameof(setting));
            PanelId = panelId;
            Number = point.Number;
            // The page shows the number in a column of its own.
            Name = UnitNames.WithoutCode(point.Name);
            AreaNumber = areaNumber;
            AreaName = areaName ?? string.Empty;
            _guess = point.Kind != PointKind.Other ? point.Kind : PointKinds.Guess(point.Name);
            _chosenKindAtStart = setting.DeviceType;
            _choiceAtStart = setting.FaultEvents;
            ChosenKind = setting.DeviceType;
            Choice = setting.FaultEvents;
        }

        public Guid PanelId { get; }

        public int Number { get; }

        public string Name { get; }

        public int AreaNumber { get; }

        public string AreaName { get; }

        /// <summary>"P12", as the point is numbered everywhere else.</summary>
        public string PointText => UnitNames.PointNumber(Number);

        /// <summary>"A2 - Warehouse".</summary>
        public string AreaText => AreaNumber > 0 ? UnitNames.Area(AreaNumber, AreaName) : string.Empty;

        /// <summary>The kind an administrator chose, or null to leave it to the guess from the name.</summary>
        public PointKind? ChosenKind { get; private set; }

        /// <summary>What the point is taken to be: the kind chosen, else the guess from its name.</summary>
        public PointKind Kind => ChosenKind ?? _guess;

        /// <summary>The Faulted and Restored events choice: true or false when chosen, null for the default for its kind.</summary>
        public bool? Choice { get; private set; }

        /// <summary>The Events box: whether its Faulted and Restored events are kept.</summary>
        public bool Kept => FaultedEvents.Kept(new ThingSetting(Array.Empty<Guid>(), ChosenKind, Choice), Kind);

        public bool IsMotion => Kind == PointKind.Motion;

        /// <summary>Changed on the page and not yet saved.</summary>
        public bool IsChanged => ChosenKind != _chosenKindAtStart || Choice != _choiceAtStart;

        /// <summary>Ticks or unticks the Events box. Kept as a choice only where it differs from what the kind would anyway.</summary>
        public void SetKept(bool kept) => Choice = FaultedEvents.Choice(kept, Kind);

        /// <summary>
        /// Chooses what kind of device the point is. A box left to the default follows the new kind; a box that
        /// was ticked or unticked by hand stays as it is, and becomes the default again if it now matches it.
        /// </summary>
        public void SetKind(PointKind kind)
        {
            bool kept = Kept;
            bool wasDefault = Choice == null;
            ChosenKind = kind;
            Choice = wasDefault ? null : FaultedEvents.Choice(kept, Kind);
        }

        /// <summary>The setting to keep for the point: what it has, with the device type and events choice from the page.</summary>
        public ThingSetting Setting(ThingSetting current) => (current ?? ThingSetting.None) with { DeviceType = ChosenKind, FaultEvents = Choice };

        public string Key => ThingSettings.PointKey(PanelId, Number);
    }

    /// <summary>The rows of the Point Events page for one panel, what is shown of them, and what saving them sends.</summary>
    public static class PointEventRows
    {
        /// <summary>Every point of the panel once, by number, each with the first area it is listed in.</summary>
        public static List<PointEventRow> For(PanelState panel, ThingSettings settings)
        {
            if (panel is null) throw new ArgumentNullException(nameof(panel));
            settings ??= ThingSettings.Empty;
            var rows = new Dictionary<int, PointEventRow>();
            foreach (AreaState area in panel.Areas.OrderBy(a => a.Number))
            {
                foreach (PointState point in area.Points)
                {
                    if (rows.ContainsKey(point.Number)) continue;
                    rows[point.Number] = new PointEventRow(panel.Id, point, area.Number, area.Name, settings.Get(ThingSettings.PointKey(panel.Id, point.Number)));
                }
            }

            return rows.Values.OrderBy(r => r.Number).ToList();
        }

        /// <summary>The rows shown: motion detectors only or every point, narrowed by what is typed (number, name, area or device type).</summary>
        public static List<PointEventRow> Shown(IEnumerable<PointEventRow> rows, bool motionOnly, string? find)
        {
            string text = (find ?? string.Empty).Trim();
            return rows.Where(r => !motionOnly || r.IsMotion)
                .Where(r => text.Length == 0 || Matches(r, text))
                .ToList();
        }

        /// <summary>"6 motion detectors · 1 with events on", or "22 points · 16 with events on".</summary>
        public static string Count(IReadOnlyCollection<PointEventRow> shown, bool motionOnly)
        {
            int n = shown.Count;
            int on = shown.Count(r => r.Kept);
            string what = motionOnly ? (n == 1 ? "motion detector" : "motion detectors") : (n == 1 ? "point" : "points");
            return n.ToString(CultureInfo.InvariantCulture) + " " + what + " · " + on.ToString(CultureInfo.InvariantCulture) + " with events on";
        }

        /// <summary>What saving the page sends: the rows changed on it, each as its whole setting.</summary>
        public static List<KeyValuePair<string, ThingSetting>> Changes(IEnumerable<PointEventRow> rows, ThingSettings current)
        {
            current ??= ThingSettings.Empty;
            return rows.Where(r => r.IsChanged)
                .Select(r => new KeyValuePair<string, ThingSetting>(r.Key, r.Setting(current.Get(r.Key))))
                .ToList();
        }

        private static bool Matches(PointEventRow row, string text) =>
            Contains(row.PointText, text) || Contains(row.Number.ToString(CultureInfo.InvariantCulture), text) || Contains(row.Name, text)
            || Contains(row.AreaText, text) || Contains(PointKinds.Name(row.Kind), text);

        private static bool Contains(string value, string text) => value.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
