using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Feed
{
    /// <summary>Made-up settings and cameras for the demo data and the preview tool: a few things with cameras, one point with its device type chosen.</summary>
    public static class DemoSettings
    {
        /// <summary>Cameras a demo operator can choose from, by id and name.</summary>
        public static IReadOnlyList<KeyValuePair<Guid, string>> Cameras { get; } = new[]
        {
            new KeyValuePair<Guid, string>(new Guid("c0000000-0000-4000-8000-000000000001"), "Lobby Entrance"),
            new KeyValuePair<Guid, string>(new Guid("c0000000-0000-4000-8000-000000000002"), "Loading Dock East"),
            new KeyValuePair<Guid, string>(new Guid("c0000000-0000-4000-8000-000000000003"), "Loading Dock West"),
            new KeyValuePair<Guid, string>(new Guid("c0000000-0000-4000-8000-000000000004"), "Server Room"),
            new KeyValuePair<Guid, string>(new Guid("c0000000-0000-4000-8000-000000000005"), "Yard Overview"),
        };

        public static ThingSettings Build(SiteSnapshot site)
        {
            if (site is null) throw new ArgumentNullException(nameof(site));
            ThingSettings settings = ThingSettings.Empty;
            PanelState? panel = site.Panels.FirstOrDefault();
            if (panel == null) return settings;

            settings = settings.With(ThingSettings.PanelKey(panel.Id), new ThingSetting(new[] { Cameras[4].Key }));
            // The area in alarm and its point in alarm, so the demo's alarm has its cameras.
            AreaState? area = panel.Areas.FirstOrDefault(a => a.WorstStatus == PointStatus.Alarm) ?? panel.Areas.FirstOrDefault(a => a.Points.Count > 1) ?? panel.Areas.FirstOrDefault();
            if (area == null) return settings;

            settings = settings.With(ThingSettings.AreaKey(panel.Id, area.Number), new ThingSetting(new[] { Cameras[1].Key, Cameras[2].Key }));
            PointState? point = area.Points.FirstOrDefault(p => p.Status == PointStatus.Alarm) ?? area.Points.FirstOrDefault();
            if (point != null) settings = settings.With(ThingSettings.PointKey(panel.Id, point.Number), new ThingSetting(new[] { Cameras[1].Key }, PointKind.DoorContact));
            return settings;
        }
    }
}
