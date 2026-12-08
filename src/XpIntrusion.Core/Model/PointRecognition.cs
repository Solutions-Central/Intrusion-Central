using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Events;

namespace XpIntrusion.Core.Model
{
    /// <summary>How a point's kind of device was worked out.</summary>
    public enum KindSource
    {
        /// <summary>Not known: the point is Other.</summary>
        None = 0,

        /// <summary>An administrator chose it.</summary>
        Chosen,

        /// <summary>Its name says it ("Hall Motion", "Kitchen PIR").</summary>
        Name,

        /// <summary>
        /// The panel's own programming says it: the point shares its point profile with points whose names say they are
        /// motion detectors. Points that do the same job share a profile (interior follower, perimeter delay, …).
        /// </summary>
        Profile,
    }

    /// <summary>
    /// What kind of device each point is, worked out the same way wherever it is needed: on the Event Server (which
    /// events are kept, what clients are sent) and in the Management Client. The kind chosen for a point comes first;
    /// then what its name says; then, for a point whose name says nothing, its point profile: a profile whose points
    /// are, by their names, motion detectors more than anything else makes the rest of its points motion detectors too.
    /// A camera's own detection wired in as a point ("Person Driveway (IP Camera)") is never made one that way.
    /// </summary>
    public static class PointRecognition
    {
        /// <summary>The point profiles of a panel that are its motion detectors', judged from the points whose kind is chosen or named.</summary>
        public static IReadOnlyCollection<int> MotionProfiles(PanelState panel, IReadOnlyDictionary<int, PointKind>? chosen)
        {
            if (panel is null) throw new ArgumentNullException(nameof(panel));
            var motion = new Dictionary<int, int>();
            var other = new Dictionary<int, int>();
            var seen = new HashSet<int>();
            foreach (AreaState area in panel.Areas)
            {
                foreach (PointState point in area.Points)
                {
                    if (point.Profile <= 0 || !seen.Add(point.Number)) continue;
                    PointKind kind = chosen != null && chosen.TryGetValue(point.Number, out PointKind picked) ? picked : PointKinds.Guess(point.Name);
                    if (kind == PointKind.Other) continue;
                    Dictionary<int, int> tally = kind == PointKind.Motion ? motion : other;
                    tally[point.Profile] = (tally.TryGetValue(point.Profile, out int n) ? n : 0) + 1;
                }
            }

            return motion.Where(m => m.Value > (other.TryGetValue(m.Key, out int o) ? o : 0)).Select(m => m.Key).ToList();
        }

        /// <summary>The kind a point is taken to be, and how that was worked out.</summary>
        /// <param name="motionProfiles">From <see cref="MotionProfiles"/> for the point's panel.</param>
        public static PointKind KindOf(PointState point, IReadOnlyDictionary<int, PointKind>? chosen, IReadOnlyCollection<int>? motionProfiles, out KindSource source)
        {
            if (point is null) throw new ArgumentNullException(nameof(point));
            if (chosen != null && chosen.TryGetValue(point.Number, out PointKind picked))
            {
                source = KindSource.Chosen;
                return picked;
            }

            // A kind already worked in upstream (a snapshot from the Event Server) stands.
            if (point.Kind != PointKind.Other)
            {
                source = KindSource.Name;
                return point.Kind;
            }

            PointKind named = PointKinds.Guess(point.Name);
            if (named != PointKind.Other)
            {
                source = KindSource.Name;
                return named;
            }

            if (point.Profile > 0 && motionProfiles != null && motionProfiles.Contains(point.Profile) && !PointKinds.LooksLikeCamera(point.Name))
            {
                source = KindSource.Profile;
                return PointKind.Motion;
            }

            source = KindSource.None;
            return PointKind.Other;
        }

        /// <summary>
        /// The Event Server's line about motion detectors, for its log: "Point events: 8 motion detectors (1 chosen, 5 by
        /// name, 2 by panel profile), 2 with Faulted events on". Counted from the panels as the panel reports them.
        /// </summary>
        public static string Summary(SiteSnapshot site, ThingSettings settings)
        {
            if (site is null) throw new ArgumentNullException(nameof(site));
            settings ??= ThingSettings.Empty;
            int motion = 0, chosen = 0, named = 0, profile = 0, kept = 0;
            foreach (PanelState panel in site.Panels)
            {
                IReadOnlyDictionary<int, PointKind>? kinds = settings.KindsFor(panel.Id);
                IReadOnlyCollection<int> profiles = MotionProfiles(panel, kinds);
                var seen = new HashSet<int>();
                foreach (AreaState area in panel.Areas)
                {
                    foreach (PointState point in area.Points)
                    {
                        if (!seen.Add(point.Number)) continue;
                        PointKind kind = KindOf(point, kinds, profiles, out KindSource source);
                        if (kind != PointKind.Motion) continue;
                        motion++;
                        if (source == KindSource.Chosen) chosen++;
                        else if (source == KindSource.Profile) profile++;
                        else named++;
                        if (FaultedEvents.Kept(settings.Get(ThingSettings.PointKey(panel.Id, point.Number)), kind)) kept++;
                    }
                }
            }

            string N(int n) => n.ToString(CultureInfo.InvariantCulture);
            return "Point events: " + N(motion) + (motion == 1 ? " motion detector (" : " motion detectors (") + N(chosen) + " chosen, " + N(named) + " by name, "
                + N(profile) + " by panel profile), " + N(kept) + " with Faulted events on";
        }
    }
}
