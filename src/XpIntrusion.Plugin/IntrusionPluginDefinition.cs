using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using VideoOS.Platform;
using VideoOS.Platform.Admin;
using VideoOS.Platform.Background;
using VideoOS.Platform.Client;
using XpIntrusion.Core.Link;
using XpIntrusion.Plugin.Client;
using XpIntrusion.Plugin.Link;
using XpIntrusion.Plugin.Server;

namespace XpIntrusion.Plugin
{
    /// <summary>
    /// The entry point XProtect looks for. It declares what the plugin adds in each place it loads; the work
    /// happens in the classes it lists.
    ///   Event Server       - connects to the panels and keeps their state; the panels are XProtect Access
    ///                        integrations (acplugin.def, same assembly), set up one per panel in the
    ///                        Management Client under Access Control.
    ///   Management Client  - Intrusion's permissions, under Roles, and Rules and Events, Intrusion Events
    ///                        (which points keep their Faulted and Restored events).
    ///   Smart Client       - the Intrusion tab, its Workspace and Activity for cells of any view, and Point Video:
    ///                        a cell that shows chosen points live when they go into alarm, open, close or are bypassed.
    ///
    /// Panels were set up under Devices, Intrusion Panels, until 2026-11-20, when everything moved to
    /// XProtect Access (the user's decision). That tree and its items, the plugin's own map items, its
    /// own XProtect events and its rule actions are gone; XProtect Access provides each of them natively.
    /// </summary>
    public class IntrusionPluginDefinition : PluginDefinition
    {
        private readonly List<ItemNode> _itemNodes = new List<ItemNode>();
        private readonly List<BackgroundPlugin> _background = new List<BackgroundPlugin>();
        private readonly List<WorkSpacePlugin> _workSpaces = new List<WorkSpacePlugin>();
        private readonly List<ViewItemPlugin> _viewItems = new List<ViewItemPlugin>();
        private Image? _icon;

        public override Guid Id => Ids.Plugin;

        public override string Name => "Intrusion";

        public override string Manufacturer => "Solutions Central";

        public override string VersionString => typeof(IntrusionPluginDefinition).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        public override Image Icon => _icon ??= PluginIcons.Shield(16);

        /// <summary>None: the panels and their parts are XProtect Access units.</summary>
        public override List<ItemNode> ItemNodes => _itemNodes;

        /// <summary>
        /// Intrusion's permissions, granted per role in the Management Client (Roles, under Intrusion). They
        /// belong to the plugin itself, not to any item, so they hold for every panel however it is set up,
        /// and need nothing in the Management Client's tree. XProtect keeps them in a security namespace
        /// with the plugin's id (VideoOS.Administration.AddIn.MIPAdminRights, 2026 R1). Append only: see
        /// <see cref="PanelPermissions.Declared"/>.
        /// </summary>
        public override List<SecurityAction> SecurityActions => _securityActions;

        private readonly List<SecurityAction> _securityActions =
            PanelPermissions.Declared.Select(p => new SecurityAction(p.Key, p.Value)).ToList();

        public override List<BackgroundPlugin> BackgroundPlugins => _background;

        public override List<WorkSpacePlugin> WorkSpacePlugins => _workSpaces;

        public override List<ViewItemPlugin> ViewItemPlugins => _viewItems;

        public override void Init()
        {
            try
            {
                switch (EnvironmentManager.Instance.EnvironmentType)
                {
                    case EnvironmentType.Service:
                        _background.Add(new IntrusionEventServerPlugin());
                        break;
                    case EnvironmentType.Administration:
                        // Rules and Events, Intrusion Events: which points keep their Faulted and Restored events.
                        _itemNodes.Add(new ItemNode(Ids.EventsKind, Guid.Empty, "Panel", PluginIcons.PanelBox(16, true), "Intrusion Events", PluginIcons.Panels(16),
                            Category.Text, false, ItemsAllowed.Many, new Admin.IntrusionEventsItemManager(), null, null, null, null, PlacementHint.RulesEvents));
                        break;
                    case EnvironmentType.SmartClient:
                        ClientRuntime.Start();
                        _viewItems.Add(new IntrusionViewItemPlugin());

                        // The Workspace and Activity, for a cell of any view (offered in the Smart Client's setup mode).
                        _viewItems.Add(IntrusionCellPlugin.Workspace());
                        _viewItems.Add(IntrusionCellPlugin.Activity());

                        // A cell that shows chosen points live when they go into alarm, open, close or are bypassed.
                        _viewItems.Add(new PointVideoCellPlugin());
                        _workSpaces.Add(new IntrusionWorkSpacePlugin());
                        break;
                }
            }
            catch (Exception ex)
            {
                // A plugin must never take its host down.
                PluginLog.Error(nameof(IntrusionPluginDefinition), ex);
            }
        }

        public override void Close()
        {
            _itemNodes.Clear();
            _background.Clear();
            _workSpaces.Clear();
            _viewItems.Clear();
            ClientRuntime.Stop();
            ClientLink.Shutdown();
        }
    }
}
