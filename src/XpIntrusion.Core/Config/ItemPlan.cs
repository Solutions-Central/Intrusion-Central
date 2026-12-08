using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Config
{
    /// <summary>
    /// The ids of the XProtect items that stand for a panel's areas and points. Each is worked out from
    /// the panel's id and the area or point number, so the same point always gets the same id: rules,
    /// alarm definitions and camera choices that refer to it keep working if the item is made again.
    /// </summary>
    public static class ItemIds
    {
        public static Guid Area(Guid panelId, int number) => Make(panelId, "area", number);

        public static Guid Point(Guid panelId, int number) => Make(panelId, "point", number);

        /// <summary>The id of one of a panel's sections in the Management Client's tree: the folder its areas, doors or outputs hang under.</summary>
        public static Guid Section(Guid panelId, PanelSection section) => Make(panelId, "section", (int)section);

        public static Guid Door(Guid panelId, int number) => Make(panelId, "door", number);

        public static Guid Output(Guid panelId, int number) => Make(panelId, "output", number);

        /// <param name="number">The device's own number: its kind and its position together, as <see cref="PanelDevice.Number"/> gives it.</param>
        public static Guid Device(Guid panelId, int number) => Make(panelId, "device", number);

        /// <param name="number">The group's number on the panel, or 0 for the place users in no group are listed under.</param>
        public static Guid UserGroup(Guid panelId, int number) => Make(panelId, "usergroup", number);

        public static Guid User(Guid panelId, int number) => Make(panelId, "user", number);

        public static Guid AuthorityLevel(Guid panelId, int number) => Make(panelId, "authority", number);

        public static Guid Schedule(Guid panelId, int number) => Make(panelId, "schedule", number);

        private static Guid Make(Guid panelId, string what, int number)
        {
            string text = panelId.ToString("N") + ":" + what + ":" + number.ToString(CultureInfo.InvariantCulture);
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                var bytes = new byte[16];
                Array.Copy(hash, bytes, 16);
                return new Guid(bytes);
            }
        }
    }

    /// <summary>An area or point item as XProtect's configuration has it now.</summary>
    /// <param name="ParentId">The panel's id for an area; the area item's id for a point.</param>
    public sealed record ItemRecord(Guid Id, Guid ParentId, bool IsPoint, int Number, string Name);

    public enum ItemChangeKind
    {
        /// <summary>The panel has an area or point that has no item yet.</summary>
        Create,

        /// <summary>The panel's text for it changed.</summary>
        Rename,

        /// <summary>The point was assigned to another area on the panel. Its item keeps its id and settings.</summary>
        Move,
    }

    /// <summary>One thing to do to bring the items in step with the panel.</summary>
    public sealed record ItemChange(ItemChangeKind Kind, Guid Id, Guid ParentId, bool IsPoint, int Number, string Name);

    /// <summary>
    /// Works out what to change in XProtect's configuration so that every area and point a panel reports
    /// has an item. Nothing is ever removed: an item whose area or point has gone from the panel stays
    /// until an administrator deletes it, because it may hold camera choices and be used in rules.
    /// </summary>
    public static class ItemPlan
    {
        public static string AreaName(AreaState area) => Named("Area", area.Number, area.Name);

        public static string PointName(PointState point) => Named("Point", point.Number, point.Name);

        /// <summary>Areas first, then points, so a point's area item exists before the point is made under it.</summary>
        public static IReadOnlyList<ItemChange> For(PanelState panel, IReadOnlyList<ItemRecord> existing)
        {
            if (panel is null) throw new ArgumentNullException(nameof(panel));
            if (existing is null) throw new ArgumentNullException(nameof(existing));

            // Only a panel that is online says what it has. One that is not shows what was last known, or nothing.
            if (panel.Connection != ConnectionState.Online) return Array.Empty<ItemChange>();

            Dictionary<Guid, ItemRecord> byId = existing.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
            var areas = new List<ItemChange>();
            var points = new List<ItemChange>();

            foreach (AreaState area in panel.Areas.Where(a => a.Number > 0))
            {
                Guid areaId = ItemIds.Area(panel.Id, area.Number);
                string areaName = AreaName(area);
                if (!byId.TryGetValue(areaId, out ItemRecord? areaItem))
                {
                    areas.Add(new ItemChange(ItemChangeKind.Create, areaId, panel.Id, false, area.Number, areaName));
                }
                else if (areaItem.Name != areaName)
                {
                    areas.Add(new ItemChange(ItemChangeKind.Rename, areaId, panel.Id, false, area.Number, areaName));
                }

                foreach (PointState point in area.Points.Where(p => p.Number > 0))
                {
                    Guid pointId = ItemIds.Point(panel.Id, point.Number);
                    string pointName = PointName(point);
                    if (!byId.TryGetValue(pointId, out ItemRecord? pointItem))
                    {
                        points.Add(new ItemChange(ItemChangeKind.Create, pointId, areaId, true, point.Number, pointName));
                    }
                    else if (pointItem.ParentId != areaId)
                    {
                        points.Add(new ItemChange(ItemChangeKind.Move, pointId, areaId, true, point.Number, pointName));
                    }
                    else if (pointItem.Name != pointName)
                    {
                        points.Add(new ItemChange(ItemChangeKind.Rename, pointId, areaId, true, point.Number, pointName));
                    }
                }
            }

            areas.AddRange(points);
            return areas;
        }

        /// <summary>"Point 14 · Loading Dock Door", or just "Point 14" when the panel has no text for it.</summary>
        private static string Named(string what, int number, string text)
        {
            string trimmed = (text ?? string.Empty).Trim();
            string numbered = what + " " + number.ToString(CultureInfo.InvariantCulture);
            return trimmed.Length == 0 ? numbered : numbered + " · " + trimmed;
        }
    }
}
