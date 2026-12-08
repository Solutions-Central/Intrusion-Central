using System;
using System.Collections.Generic;
using VideoOS.Platform;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// Removes the items versions before 2026-11-20 kept in XProtect's configuration: the Intrusion Panels
    /// items under Devices (panels, areas, points, doors, outputs, keypads and modules, users, user groups,
    /// authority levels, schedules). Panels are now set up as XProtect Access integrations and nothing reads
    /// these any more, but a panel item still held its address and passcode. Runs at every Event Server start;
    /// once they are gone it finds nothing and says nothing. Only items of this plugin and of these kinds are
    /// touched. Children go before their parent, because XProtect refuses to remove an item that has children,
    /// including children its REST API does not list.
    /// </summary>
    internal static class OldItemsCleanup
    {
        // Deepest first, so a parent is reached after its children.
        private static readonly Guid[] Kinds =
        {
            Ids.PointKind, Ids.AreaKind, Ids.DoorKind, Ids.OutputKind, Ids.DeviceKind, Ids.UserKind, Ids.UserGroupKind,
            Ids.AuthorityKind, Ids.ScheduleKind, Ids.SectionKind, Ids.DmpKind, Ids.PanelKind, Ids.RootKind,
        };

        public static void Run()
        {
            int removed = 0;
            int failed = 0;
            Exception? first = null;

            List<Item> Under(Item? parent, Guid kind)
            {
                try
                {
                    return Configuration.Instance.GetItemConfigurations(Ids.Plugin, parent, kind) ?? new List<Item>();
                }
                catch (Exception ex)
                {
                    first ??= ex;
                    return new List<Item>();
                }
            }

            void Remove(Item item, int depth)
            {
                if (depth < 6)
                {
                    foreach (Guid kind in Kinds)
                    {
                        foreach (Item child in Under(item, kind)) Remove(child, depth + 1);
                    }
                }

                try
                {
                    Configuration.Instance.DeleteItemConfiguration(Ids.Plugin, item);
                    removed++;
                }
                catch (Exception ex)
                {
                    failed++;
                    first ??= ex;
                }
            }

            foreach (Guid kind in Kinds)
            {
                foreach (Item item in Under(null, kind)) Remove(item, 0);
            }

            if (removed > 0 || failed > 0)
            {
                PluginLog.Info(nameof(OldItemsCleanup), "Removed " + removed + " item(s) left by versions before 2026-11-20" + (failed > 0 ? "; " + failed + " could not be removed." : "."));
            }

            if (first != null) PluginLog.Error(nameof(OldItemsCleanup), first);
        }
    }
}
