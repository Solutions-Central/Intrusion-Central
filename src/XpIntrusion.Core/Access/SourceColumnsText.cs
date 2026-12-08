using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Access
{
    /// <summary>
    /// The Panel and Area columns Alarm Tools adds to the XProtect Alarm Manager's lists, for every Intrusion unit
    /// XProtect knows: its panel, and for an area or a point its area, named as everywhere else (<see cref="UnitNames"/>,
    /// the units' own names in <see cref="AccessModel.Units"/>). A door, output or device has its panel only. The text
    /// is Alarm Tools' "AlarmTools.SourceColumns" message, version 1: "v1", the publisher's id, "Panel|Area", then one
    /// line per unit, "unit|panel|area" by XProtect's id for the unit; in names "\" is "\\", "|" is "\|" and a line
    /// break "\n". Pure.
    /// </summary>
    public static class SourceColumnsText
    {
        public const string Version = "v1";

        public static string Write(Guid publisher, SiteSnapshot? snapshot, IEnumerable<AccessIntegration> integrations)
        {
            var xprotectIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (AccessIntegration integration in integrations ?? Enumerable.Empty<AccessIntegration>())
            {
                foreach (KeyValuePair<string, Guid> unit in integration.UnitIds) if (unit.Value != Guid.Empty) xprotectIds[unit.Key] = unit.Value;
            }

            var text = new StringBuilder();
            text.Append(Version).Append('\n').Append(publisher.ToString("D")).Append('\n').Append("Panel|Area").Append('\n');
            if (snapshot == null) return text.ToString();

            IReadOnlyList<AccessUnit> units = AccessModel.Units(snapshot);
            Dictionary<string, AccessUnit> byId = units.ToDictionary(u => u.Id, StringComparer.Ordinal);
            string areaType = AccessModel.TypeOf(MapItemKind.Area).Id;
            foreach (AccessUnit unit in units)
            {
                if (!xprotectIds.TryGetValue(unit.Id, out Guid xprotectId)) continue;
                string panel = string.Empty;
                string area = string.Empty;
                for (AccessUnit? at = unit; at != null; at = at.ParentId.Length > 0 && byId.TryGetValue(at.ParentId, out AccessUnit? parent) ? parent : null)
                {
                    if (at.TypeId == areaType && area.Length == 0) area = at.Name;
                    if (at.ParentId.Length == 0) panel = at.Name;
                }

                if (panel.Length == 0 && area.Length == 0) continue;
                text.Append(xprotectId.ToString("D")).Append('|').Append(Escape(panel)).Append('|').Append(Escape(area)).Append('\n');
            }

            return text.ToString();
        }

        private static string Escape(string value) =>
            value.Replace("\\", "\\\\").Replace("|", "\\|").Replace("\r", string.Empty).Replace("\n", "\\n");
    }
}
