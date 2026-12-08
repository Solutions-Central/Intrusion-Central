using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Recording
{
    /// <summary>How much of a part is ticked in the Applies To picker.</summary>
    public enum TickState
    {
        None = 0,
        Some,
        All,
    }

    /// <summary>One part in the Applies To picker: a panel, an area, a point or a door, with what is under it.</summary>
    public sealed class AppliesToNode
    {
        public AppliesToNode(string key, string text, IReadOnlyList<AppliesToNode>? children = null)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            Text = text ?? string.Empty;
            Children = children ?? Array.Empty<AppliesToNode>();
        }

        /// <summary>The part's key as a rule's Applies To keeps it: "p:&lt;panel&gt;", "a:&lt;panel&gt;:2", "a:&lt;panel&gt;:2:14", "d:&lt;panel&gt;:1".</summary>
        public string Key { get; }

        /// <summary>What the picker shows: "Home", "A2 - Warehouse", "P14 - Loading Dock Door", "D1 - Front Door".</summary>
        public string Text { get; }

        public IReadOnlyList<AppliesToNode> Children { get; }

        public bool IsLeaf => Children.Count == 0;

        /// <summary>This part's leaves: itself when nothing is under it.</summary>
        public IEnumerable<string> Leaves() => IsLeaf ? new[] { Key } : Children.SelectMany(c => c.Leaves());
    }

    /// <summary>
    /// The Applies To picker of a recording rule, ticked the way a tree of boxes is: ticking a panel ticks every area,
    /// point and door under it; unticking one of them leaves the panel partly ticked. What a rule keeps is as short as
    /// it can be: a panel or an area whose every part is ticked is kept as that panel or area (so a part added to it
    /// later is covered too), anything less as the parts themselves.
    /// </summary>
    public static class AppliesTo
    {
        /// <summary>The key of the picker's top line, which stands for every Intrusion panel, including ones added later.</summary>
        public const string AllKey = "all";

        /// <summary>What the top line says.</summary>
        public const string AllText = "All Panels, Including Ones Added Later";

        /// <summary>
        /// A rule's Applies To keeps parts XProtect does not list now (a deleted point, or a rule changed under Rules) as
        /// "g:" and the rule group's id, so they are shown and kept rather than read as every panel.
        /// </summary>
        public const string UnlistedPrefix = "g:";

        /// <summary>
        /// The picker's whole tree: one top line, "All Panels, Including Ones Added Later", with every panel under it.
        /// Ticked, it is kept as no limit at all (every Intrusion panel, now and later). The user asked on 2026-12-08 for
        /// every panel to be one tick away, after a rule meant for every panel was saved for one point.
        /// </summary>
        public static AppliesToNode Everything(SiteSnapshot site, bool points) => new AppliesToNode(AllKey, AllText, Tree(site, points));

        /// <summary>The leaves ticked for a rule's Applies To: everything for no limit, else the parts it keeps.</summary>
        public static HashSet<string> TickedFor(AppliesToNode everything, IReadOnlyList<string>? appliesTo)
        {
            if (everything is null) throw new ArgumentNullException(nameof(everything));
            if (appliesTo == null || appliesTo.Count == 0) return new HashSet<string>(everything.Leaves(), StringComparer.Ordinal);
            return Ticked(everything.Children, appliesTo);
        }

        /// <summary>
        /// What a rule keeps for the leaves ticked: no limit (empty) when the top line is fully ticked, the parts
        /// otherwise, or null when nothing at all is ticked (a rule must apply to something).
        /// </summary>
        public static IReadOnlyList<string>? ChosenFor(AppliesToNode everything, ISet<string> ticked)
        {
            if (everything is null) throw new ArgumentNullException(nameof(everything));
            TickState state = StateOf(everything, ticked);
            if (state == TickState.None) return null;
            if (state == TickState.All) return Array.Empty<string>();
            return Chosen(everything.Children, ticked);
        }

        /// <summary>Parts a rule keeps that the tree does not have (XProtect does not list them now).</summary>
        public static IReadOnlyList<string> NotInTree(AppliesToNode everything, IReadOnlyList<string>? appliesTo)
        {
            if (everything is null) throw new ArgumentNullException(nameof(everything));
            var keys = new HashSet<string>(StringComparer.Ordinal);
            void Walk(AppliesToNode node)
            {
                keys.Add(node.Key);
                foreach (AppliesToNode child in node.Children) Walk(child);
            }

            Walk(everything);
            return (appliesTo ?? Array.Empty<string>()).Where(k => !keys.Contains(k)).ToList();
        }
        /// <summary>The picker's parts for a site: panels, their areas (with their points, for a point event) and their doors.</summary>
        public static IReadOnlyList<AppliesToNode> Tree(SiteSnapshot site, bool points)
        {
            if (site is null) throw new ArgumentNullException(nameof(site));
            var panels = new List<AppliesToNode>();
            foreach (PanelState panel in site.Panels)
            {
                string id = panel.Id.ToString("N");
                var under = new List<AppliesToNode>();
                foreach (AreaState area in panel.Areas.OrderBy(a => a.Number))
                {
                    string areaKey = "a:" + id + ":" + N(area.Number);
                    IReadOnlyList<AppliesToNode>? pointNodes = points
                        ? area.Points.OrderBy(p => p.Number).Select(p => new AppliesToNode(areaKey + ":" + N(p.Number), UnitNames.Point(p.Number, p.Name))).ToList()
                        : null;
                    under.Add(new AppliesToNode(areaKey, UnitNames.Area(area.Number, area.Name), pointNodes));
                }

                foreach (DoorState door in (panel.Doors ?? Array.Empty<DoorState>()).OrderBy(d => d.Number))
                {
                    under.Add(new AppliesToNode("d:" + id + ":" + N(door.Number), UnitNames.Door(door.Number, door.Name)));
                }

                panels.Add(new AppliesToNode("p:" + id, UnitNames.Panel(panel.Name), under));
            }

            return panels;
        }

        /// <summary>The leaves ticked for what a rule keeps: a kept panel or area ticks everything under it.</summary>
        public static HashSet<string> Ticked(IReadOnlyList<AppliesToNode> roots, IEnumerable<string> chosen)
        {
            if (roots is null) throw new ArgumentNullException(nameof(roots));
            var keys = new HashSet<string>(chosen ?? Array.Empty<string>(), StringComparer.Ordinal);
            var ticked = new HashSet<string>(StringComparer.Ordinal);
            void Walk(AppliesToNode node, bool covered)
            {
                bool here = covered || keys.Contains(node.Key);
                if (node.IsLeaf)
                {
                    if (here) ticked.Add(node.Key);
                    return;
                }

                foreach (AppliesToNode child in node.Children) Walk(child, here);
            }

            foreach (AppliesToNode root in roots) Walk(root, false);
            return ticked;
        }

        /// <summary>How much of a part is ticked.</summary>
        public static TickState StateOf(AppliesToNode node, ISet<string> ticked)
        {
            if (node is null) throw new ArgumentNullException(nameof(node));
            if (ticked is null) throw new ArgumentNullException(nameof(ticked));
            int all = 0, on = 0;
            foreach (string leaf in node.Leaves())
            {
                all++;
                if (ticked.Contains(leaf)) on++;
            }

            return on == 0 ? TickState.None : on == all ? TickState.All : TickState.Some;
        }

        /// <summary>Ticks or unticks a part and everything under it.</summary>
        public static void Set(AppliesToNode node, ISet<string> ticked, bool on)
        {
            if (node is null) throw new ArgumentNullException(nameof(node));
            if (ticked is null) throw new ArgumentNullException(nameof(ticked));
            foreach (string leaf in node.Leaves())
            {
                if (on) ticked.Add(leaf);
                else ticked.Remove(leaf);
            }
        }

        /// <summary>What a rule keeps for the leaves ticked: each fully ticked panel or area as itself, the rest as the parts ticked.</summary>
        public static List<string> Chosen(IReadOnlyList<AppliesToNode> roots, ISet<string> ticked)
        {
            if (roots is null) throw new ArgumentNullException(nameof(roots));
            if (ticked is null) throw new ArgumentNullException(nameof(ticked));
            var chosen = new List<string>();
            void Walk(AppliesToNode node)
            {
                TickState state = StateOf(node, ticked);
                if (state == TickState.None) return;
                if (state == TickState.All)
                {
                    chosen.Add(node.Key);
                    return;
                }

                foreach (AppliesToNode child in node.Children) Walk(child);
            }

            foreach (AppliesToNode root in roots) Walk(root);
            return chosen;
        }

        private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    }
}
