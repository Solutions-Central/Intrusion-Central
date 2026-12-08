using System;
using System.Collections.Generic;
using System.Linq;
using XpIntrusion.Core.Events;

namespace XpIntrusion.Core.Alarms
{
    /// <summary>
    /// The XProtect Access event category an event of each kind is put in, so XProtect alarm definitions can
    /// be triggered by the category: one definition covers every point, door and device of a panel. Restore
    /// is for the events that say a condition is over; no definition is made for it.
    /// </summary>
    public enum EventCategory
    {
        None = 0,
        Alarm,
        Trouble,
        Warning,
        Restore,
    }

    /// <summary>One alarm definition each panel gets: the category that triggers it, its priority, and the kinds of event it covers.</summary>
    public sealed class AlarmDefinitionSpec
    {
        internal AlarmDefinitionSpec(EventCategory category, AlarmPriority priority, params PanelEventKind[] kinds)
        {
            Category = category;
            Priority = priority;
            Kinds = kinds;
        }

        public EventCategory Category { get; }

        /// <summary>The priority it is made with. An administrator may change it afterwards; that is kept.</summary>
        public AlarmPriority Priority { get; }

        public IReadOnlyList<PanelEventKind> Kinds { get; }
    }

    /// <summary>
    /// What the user decided on 2026-12-08: real XProtect alarm definitions, made by the plugin for each panel
    /// when it comes online, triggered through Access Control event categories:
    ///   Alarm   (Point Alarm)                                                          High
    ///   Trouble (Device Trouble, Door Trouble, Panel Trouble, Panel Offline, Point Trouble) Medium
    ///   Warning (Point Bypassed)                                                       Low
    /// Alarm and Warning are XProtect's own categories; Trouble and Restore are the plugin's, so they exist on
    /// any site. A site's own category of the same name, made in the Management Client, is used instead when
    /// it has one.
    /// </summary>
    public static class IntrusionAlarms
    {
        /// <summary>XProtect's keys for its built-in event categories, as an event type of a plugin declares them.</summary>
        public const string AlarmCategoryKey = "BuiltInEventTypeCategories.Alarm";
        public const string WarningCategoryKey = "BuiltInEventTypeCategories.Warning";

        /// <summary>The plugin's own categories' ids, as it declares them to XProtect Access. Never change: definitions refer to them.</summary>
        public const string TroubleCategoryId = "intrusion.category.trouble";
        public const string RestoreCategoryId = "intrusion.category.restore";

        /// <summary>The Event Server's event type group "Access Control Event Categories", which alarm definitions are triggered from.</summary>
        public static readonly Guid CategoryGroup = new Guid("921f36dc-8d7a-4895-bb9b-265d44f9e784");

        public static IReadOnlyList<AlarmDefinitionSpec> Definitions { get; } = new[]
        {
            new AlarmDefinitionSpec(EventCategory.Alarm, AlarmPriority.High, PanelEventKind.PointAlarm),
            new AlarmDefinitionSpec(EventCategory.Trouble, AlarmPriority.Medium,
                PanelEventKind.DeviceTrouble, PanelEventKind.DoorTrouble, PanelEventKind.PanelTrouble, PanelEventKind.PanelOffline, PanelEventKind.PointTrouble),
            new AlarmDefinitionSpec(EventCategory.Warning, AlarmPriority.Low, PanelEventKind.PointBypassed),
        };

        /// <summary>The category an event of this kind is in, as the plugin declares it to XProtect Access.</summary>
        public static EventCategory CategoryOf(PanelEventKind kind)
        {
            AlarmDefinitionSpec? spec = DefinitionFor(kind);
            if (spec != null) return spec.Category;
            switch (kind)
            {
                case PanelEventKind.PointRestored:
                case PanelEventKind.PointUnbypassed:
                case PanelEventKind.DeviceRestored:
                case PanelEventKind.PanelTroubleCleared:
                case PanelEventKind.PanelOnline:
                case PanelEventKind.DoorLocked:
                    return EventCategory.Restore;
                default:
                    return EventCategory.None;
            }
        }

        /// <summary>The definition that covers events of this kind, or null when none does.</summary>
        public static AlarmDefinitionSpec? DefinitionFor(PanelEventKind kind) => Definitions.FirstOrDefault(d => d.Kinds.Contains(kind));

        public static AlarmDefinitionSpec Spec(EventCategory category) => Definitions.First(d => d.Category == category);

        /// <summary>The id XProtect gives one of its own categories.</summary>
        public static Guid BuiltInCategoryId(string key) => NameBasedGuid.Create(Guid.Empty, key);

        /// <summary>The id XProtect gives one of the plugin's categories: from the access control plugin's id and the category's.</summary>
        public static Guid PluginCategoryId(Guid accessPluginId, string categoryId) => NameBasedGuid.Create(accessPluginId, categoryId);

        /// <summary>
        /// The id of the category a definition is triggered by, from the categories the Event Server lists
        /// (group "Access Control Event Categories"). Alarm and Warning are XProtect's own. For Trouble a site's
        /// own category of that name is preferred to the plugin's, so a site that made one keeps using it.
        /// Null when the Event Server does not list it (yet): no definition is made for it then.
        /// </summary>
        public static Guid? ResolveCategory(EventCategory category, Guid accessPluginId, IEnumerable<KeyValuePair<Guid, string>> listed)
        {
            if (listed is null) throw new ArgumentNullException(nameof(listed));
            List<KeyValuePair<Guid, string>> all = listed.ToList();
            bool Has(Guid id) => all.Any(c => c.Key == id);

            switch (category)
            {
                case EventCategory.Alarm:
                {
                    Guid id = BuiltInCategoryId(AlarmCategoryKey);
                    return Has(id) ? id : (Guid?)null;
                }

                case EventCategory.Warning:
                {
                    Guid id = BuiltInCategoryId(WarningCategoryKey);
                    return Has(id) ? id : (Guid?)null;
                }

                case EventCategory.Trouble:
                case EventCategory.Restore:
                {
                    Guid own = PluginCategoryId(accessPluginId, category == EventCategory.Trouble ? TroubleCategoryId : RestoreCategoryId);
                    string name = category.ToString();
                    List<Guid> named = all.Where(c => string.Equals((c.Value ?? string.Empty).Trim(), name, StringComparison.OrdinalIgnoreCase)).Select(c => c.Key).ToList();
                    Guid sites = named.FirstOrDefault(id => id != own);
                    if (sites != Guid.Empty) return sites;
                    return Has(own) ? own : (Guid?)null;
                }

                default:
                    return null;
            }
        }
    }
}
