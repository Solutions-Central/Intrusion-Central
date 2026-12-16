using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace XpIntrusion.Core.Access
{
    /// <summary>
    /// The cameras that go with each Intrusion unit, for Alarm Tools (Solutions Central's Alarm Manager plugin,
    /// part of Intrusion Central for XProtect): the Smart Client cannot read an Access Control unit's associated cameras, so the
    /// Event Server tells it. The text is Alarm Tools' "AlarmTools.SourceCameras" message, version 1: "v1", the
    /// publisher's id (this plugin's), then one line per unit, "unit|camera,camera" (XProtect's ids for the unit and
    /// its associated cameras, GUIDs with dashes). Units without cameras are left out. Pure.
    /// </summary>
    public static class SourceCamerasText
    {
        public const string Version = "v1";

        public static string Write(Guid publisher, IEnumerable<AccessIntegration> integrations)
        {
            var units = new Dictionary<Guid, List<Guid>>();
            foreach (AccessIntegration integration in integrations ?? Enumerable.Empty<AccessIntegration>())
            {
                foreach (KeyValuePair<string, IReadOnlyList<Guid>> linked in integration.Cameras)
                {
                    if (!integration.UnitIds.TryGetValue(linked.Key, out Guid unit) || unit == Guid.Empty) continue;
                    if (!units.TryGetValue(unit, out List<Guid>? cameras)) units[unit] = cameras = new List<Guid>();
                    foreach (Guid camera in linked.Value) if (camera != Guid.Empty && !cameras.Contains(camera)) cameras.Add(camera);
                }
            }

            var text = new StringBuilder();
            text.Append(Version).Append('\n').Append(publisher.ToString("D")).Append('\n');
            foreach (var unit in units.Where(u => u.Value.Count > 0).OrderBy(u => u.Key))
            {
                text.Append(unit.Key.ToString("D")).Append('|').Append(string.Join(",", unit.Value.Select(c => c.ToString("D")))).Append('\n');
            }

            return text.ToString();
        }
    }
}
