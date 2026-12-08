using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Events
{
    /// <summary>
    /// Whether a point's Faulted and Restored events are kept. A motion detector faults every time someone
    /// walks past while its area is disarmed, so by default its are not; every other kind of device keeps
    /// them. An administrator turns them on or off per point in the Management Client (Rules and Events,
    /// Intrusion Events). Only the events are affected: the point's status on screen and on maps still
    /// changes as it happens, and alarms, troubles and bypasses, and the restores that end them, are
    /// always kept.
    /// </summary>
    public static class FaultedEvents
    {
        /// <summary>Whether a kind of device keeps its Faulted and Restored events when nobody has chosen.</summary>
        public static bool DefaultFor(PointKind kind) => kind != PointKind.Motion;

        /// <summary>
        /// What a point is: the kind chosen for it, else the one it already says, else what its name says, else what its
        /// point profile says (see <see cref="PointRecognition"/>; <paramref name="motionProfiles"/> are its panel's).
        /// </summary>
        public static PointKind KindOf(ThingSetting setting, PointState point, IReadOnlyCollection<int>? motionProfiles = null)
        {
            if (setting is null) throw new ArgumentNullException(nameof(setting));
            if (point is null) throw new ArgumentNullException(nameof(point));
            if (setting.DeviceType != null) return setting.DeviceType.Value;
            return PointRecognition.KindOf(point, null, motionProfiles, out _);
        }

        /// <summary>Whether a point's Faulted and Restored events are kept: the choice made for it, else the default for its kind.</summary>
        public static bool Kept(ThingSetting setting, PointKind kind) => setting?.FaultEvents ?? DefaultFor(kind);

        /// <summary>Whether this point's Faulted and Restored events are kept, from the settings.</summary>
        /// <param name="motionProfiles">The point profiles of its panel that are motion detectors' (<see cref="PointRecognition.MotionProfiles"/>).</param>
        public static bool Kept(ThingSettings settings, Guid panel, PointState point, IReadOnlyCollection<int>? motionProfiles = null)
        {
            if (settings is null) throw new ArgumentNullException(nameof(settings));
            ThingSetting setting = settings.Get(ThingSettings.PointKey(panel, point.Number));
            return Kept(setting, KindOf(setting, point, motionProfiles));
        }

        /// <summary>
        /// The choice to keep for a point when the box is set to <paramref name="kept"/>: nothing (the
        /// default) when it says what its kind would anyway, so a later change of device type brings the new
        /// default with it.
        /// </summary>
        public static bool? Choice(bool kept, PointKind kind) => kept == DefaultFor(kind) ? (bool?)null : kept;

        /// <summary>
        /// The events worth keeping out of those worked out between two readings of the site: a point that
        /// only faulted from rest, or only came back to rest from being faulted, is left out when its events
        /// are not kept. A Faulted that ends an alarm, a trouble or a bypass, and a Restored that ends one,
        /// are always kept: they say the panel cleared something. Everything else passes as it is.
        /// </summary>
        public static IReadOnlyList<PanelEvent> Filter(IReadOnlyList<PanelEvent> events, SiteSnapshot before, SiteSnapshot after, ThingSettings settings)
        {
            if (events is null) throw new ArgumentNullException(nameof(events));
            if (events.Count == 0 || settings is null) return events;

            Dictionary<Guid, Dictionary<int, PointState>>? was = null;
            Dictionary<Guid, Dictionary<int, PointState>>? now = null;
            Dictionary<Guid, IReadOnlyCollection<int>>? profiles = null;
            List<PanelEvent>? kept = null;
            for (int i = 0; i < events.Count; i++)
            {
                PanelEvent e = events[i];
                bool drop = false;
                if ((e.Kind == PanelEventKind.PointFaulted || e.Kind == PanelEventKind.PointRestored) && e.PointNumber > 0)
                {
                    PointState? old = Find(ref was, before, e.PanelId, e.PointNumber);
                    PointStatus from = old?.Status ?? PointStatus.Normal;
                    bool atRest = e.Kind == PanelEventKind.PointFaulted ? from == PointStatus.Normal : from == PointStatus.Faulted;
                    if (atRest)
                    {
                        PointState? point = Find(ref now, after, e.PanelId, e.PointNumber) ?? old;
                        drop = point != null && !Kept(settings, e.PanelId, point, MotionProfilesOf(ref profiles, after ?? before, e.PanelId, settings));
                    }
                }

                if (drop && kept == null)
                {
                    kept = new List<PanelEvent>(events.Count);
                    for (int j = 0; j < i; j++) kept.Add(events[j]);
                }

                if (!drop) kept?.Add(e);
            }

            return kept ?? events;
        }

        private static IReadOnlyCollection<int>? MotionProfilesOf(ref Dictionary<Guid, IReadOnlyCollection<int>>? cache, SiteSnapshot? site, Guid panel, ThingSettings settings)
        {
            PanelState? state = site?.Panels.FirstOrDefault(p => p.Id == panel);
            if (state == null) return null;
            cache ??= new Dictionary<Guid, IReadOnlyCollection<int>>();
            if (!cache.TryGetValue(panel, out IReadOnlyCollection<int>? found))
            {
                found = PointRecognition.MotionProfiles(state, settings.KindsFor(panel));
                cache[panel] = found;
            }

            return found;
        }

        private static PointState? Find(ref Dictionary<Guid, Dictionary<int, PointState>>? index, SiteSnapshot? site, Guid panel, int number)
        {
            if (site == null) return null;
            index ??= new Dictionary<Guid, Dictionary<int, PointState>>();
            if (!index.TryGetValue(panel, out Dictionary<int, PointState>? points))
            {
                points = new Dictionary<int, PointState>();
                foreach (PanelState p in site.Panels)
                {
                    if (p.Id != panel) continue;
                    foreach (AreaState area in p.Areas)
                    {
                        foreach (PointState point in area.Points) points[point.Number] = point;
                    }
                }

                index[panel] = points;
            }

            return points.TryGetValue(number, out PointState? found) ? found : null;
        }
    }
}
