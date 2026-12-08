using System;
using System.Collections.Generic;
using System.Linq;

namespace XpIntrusion.Core.Model
{
    /// <summary>One point that is not normal, with enough context to show it on its own.</summary>
    /// <param name="Since">When it went into this state, or null when that is not known.</param>
    /// <param name="Kind">What kind of device the point is, for the small picture beside its name.</param>
    public sealed record AttentionItem(Guid PanelId, string PanelName, int AreaNumber, string AreaName, int PointNumber, string PointName, PointStatus Status, DateTimeOffset? Since,
        PointKind Kind = PointKind.Other);

    public sealed record PanelSummary(Guid PanelId, string Name, PanelModel Model, ConnectionState Connection, int AreasArmed, int AreaCount, PointStatus WorstStatus);

    /// <summary>The few facts the Home page shows, worked out from a snapshot.</summary>
    public sealed record SiteSummary(IReadOnlyList<PanelSummary> Panels, IReadOnlyList<AttentionItem> Alarms, IReadOnlyList<AttentionItem> OtherAttention)
    {
        public int PanelsOnline => Panels.Count(p => p.Connection == ConnectionState.Online);

        public int AreasArmed => Panels.Sum(p => p.AreasArmed);

        public int AreaCount => Panels.Sum(p => p.AreaCount);

        public static SiteSummary From(SiteSnapshot snapshot)
        {
            if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));

            var panels = snapshot.Panels
                .Select(p => new PanelSummary(p.Id, p.Name, p.Model, p.Connection, p.AreasArmed, p.Areas.Count, p.WorstStatus))
                .ToList();

            var attention = (
                from panel in snapshot.Panels
                from area in panel.Areas
                from point in area.Points
                where NeedsAttention(point, area)
                select new AttentionItem(panel.Id, panel.Name, area.Number, area.Name, point.Number, point.Name, point.Status, point.LastChange, point.Kind)).ToList();

            var alarms = attention
                .Where(a => a.Status == PointStatus.Alarm)
                .OrderByDescending(a => a.Since ?? DateTimeOffset.MinValue)
                .ToList();

            var other = attention
                .Where(a => a.Status != PointStatus.Alarm)
                .OrderByDescending(a => a.Status)
                .ThenByDescending(a => a.Since ?? DateTimeOffset.MinValue)
                .ToList();

            return new SiteSummary(panels, alarms, other);
        }

        /// <summary>
        /// A door standing open in a disarmed area is ordinary, not something to respond to.
        /// An open point only needs attention while its area is armed.
        /// </summary>
        public static bool NeedsAttention(PointState point, AreaState area)
        {
            if (point.Status == PointStatus.Normal) return false;
            return point.Status != PointStatus.Faulted || area.IsArmed;
        }
    }
}
