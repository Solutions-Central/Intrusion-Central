using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Feed;

namespace XpIntrusion.Core.Model
{
    /// <summary>A point that is not at rest, in an area that was asked to arm.</summary>
    public sealed record OpenPoint(int AreaNumber, string AreaName, int Number, string Name, PointStatus Status)
    {
        /// <summary>"Point 14 · Loading Dock Door".</summary>
        public string Label => UnitNames.Point(Number, Name);

        /// <summary>The word for its state: "Faulted", "Trouble", "Alarm", "Bypassed".</summary>
        public string StatusText => Status.ToString();
    }

    /// <summary>
    /// What stands in the way when a panel will not arm. A panel refuses with one word, "cannot
    /// arm", and does not say which point is the reason. What can be said for certain is which
    /// points in the areas it was asked to arm are not at rest right now: the reason is among them.
    /// </summary>
    public static class ArmReadiness
    {
        /// <summary>
        /// The points that are not at rest in the areas a request asked to arm, the open ones first and
        /// the already bypassed ones after them. Empty for a request that is not about arming, and
        /// for areas that have armed since.
        /// </summary>
        public static IReadOnlyList<OpenPoint> NotAtRest(SiteSnapshot site, PanelRequest request)
        {
            if (site is null) throw new ArgumentNullException(nameof(site));
            if (request is null) throw new ArgumentNullException(nameof(request));
            if (!request.IsArming) return Array.Empty<OpenPoint>();

            PanelState? panel = site.Panels.FirstOrDefault(p => p.Id == request.PanelId);
            if (panel == null) return Array.Empty<OpenPoint>();

            return panel.Areas
                .Where(a => request.Areas.Contains(a.Number) && !a.IsArmed)
                .SelectMany(a => a.Points.Where(p => p.Status != PointStatus.Normal).Select(p => new OpenPoint(a.Number, a.Name, p.Number, p.Name, p.Status)))
                .OrderBy(p => p.Status == PointStatus.Bypassed)
                .ThenBy(p => p.AreaNumber).ThenBy(p => p.Number)
                .ToList();
        }

        /// <summary>
        /// True when the panel itself has said that an area this request would arm All On is not ready.
        /// The operator can then be told before anything is sent. Nothing is said for Part On, which
        /// leaves interior points out and so can be ready when All On is not, or when the panel has
        /// not said either way.
        /// </summary>
        public static bool SaidNotReady(SiteSnapshot site, PanelRequest request)
        {
            if (site is null) throw new ArgumentNullException(nameof(site));
            if (request is null) throw new ArgumentNullException(nameof(request));
            if (request.Action != PanelAction.AllOnDelay && request.Action != PanelAction.AllOnInstant) return false;

            PanelState? panel = site.Panels.FirstOrDefault(p => p.Id == request.PanelId);
            return panel != null && panel.Areas.Any(a => request.Areas.Contains(a.Number) && !a.IsArmed && a.ReadyToArm == false);
        }

        /// <summary>
        /// What is said under the panel's refusal: what to do about the points listed, or, when none
        /// shows as open, that there is nothing to point at.
        /// </summary>
        public static string Advice(IReadOnlyList<OpenPoint> points, bool canBypass)
        {
            if (points is null) throw new ArgumentNullException(nameof(points));
            if (points.Count == 0) return "No point in the area shows as open right now. One may have opened and closed again: try again.";

            // Only bypassed points are left: a panel does not arm the ordinary way with a point bypassed.
            if (points.All(p => p.Status == PointStatus.Bypassed))
            {
                return "A panel does not arm the ordinary way while a point is bypassed."
                    + (canBypass ? " It can arm with what is bypassed left out." : " Unbypass it and try again.");
            }

            string which = points.Count == 1 ? "This point is in the way." : "The reason is among these points.";
            return which + (canBypass
                ? " Close what is open and try again, or have the panel bypass what is in the way and arm."
                : " Close what is open and try again.");
        }
    }
}
