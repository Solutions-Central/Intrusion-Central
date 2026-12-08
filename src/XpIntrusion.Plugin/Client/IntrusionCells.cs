using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using VideoOS.Platform.Client;
using XpIntrusion.Core.Config;
using XpIntrusion.Ui.ViewModels;
using XpIntrusion.Ui.Views;

namespace XpIntrusion.Plugin.Client
{
    /// <summary>Connects the screens to the Event Server's data, the same way in the Intrusion tab and in a cell of a view.</summary>
    internal static class ShellSetup
    {
        /// <param name="only">The one section a cell shows (Workspace or Activity), or null for the whole tab.</param>
        public static void Connect(IntrusionShell shell, string? only)
        {
            if (only != null) shell.ShowOnly(only);
            shell.CameraLookup = CameraLinks.For;
            shell.VideoFactory = () => new MipVideoHost(slim: only != null, zoom: true);

            // Problems with the pages themselves go to the plugin's log, where they can be found.
            shell.Log = text => PluginLog.Info("Screens", text);

            // Column widths are each operator's own: kept for the Windows user, on this computer. A cell keeps the same
            // widths as the page in the tab.
            shell.LayoutFile = new LayoutFile(
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XpIntrusion", "layout.txt"),
                text => PluginLog.Info(nameof(LayoutFile), text));

            shell.Attach(ClientRuntime.Feed, ClientRuntime.Events, ClientRuntime.Reports, ClientRuntime.EventSearch);

            // Each thing's cameras and device type, kept by the Event Server and changed here by administrators.
            Func<IReadOnlyList<XpIntrusion.Ui.Video.CameraChoice>> cameras = ClientRuntime.IsDemo
                ? () => Core.Feed.DemoSettings.Cameras.Select(c => new XpIntrusion.Ui.Video.CameraChoice(c.Key, c.Value)).ToList()
                : (Func<IReadOnlyList<XpIntrusion.Ui.Video.CameraChoice>>)ClientSettings.Cameras;
            shell.SetSettings(ClientRuntime.Settings, cameras, ClientRuntime.IsDemo || ClientSettings.IsAdministrator()
                || IntrusionPermissions.SignedInUser(XpIntrusion.Core.Link.PanelPermissions.Configure));

            // A panel's programming and Find Panels belong to the tab: in a cell there is no room for them.
            if (only != null || ClientRuntime.IsDemo) return;

            // Panel programming (Programming… on a panel, Find Panels…), read and changed through the Event Server.
            shell.SetProgramming(XpIntrusion.Plugin.Link.ClientLink.Programming);

            // People, Schedules, Permission Levels and Panel Groups, shared across panels: hidden for now (2026-12-08).
            if (ClientRuntime.SharedPagesShown) shell.SetShared(XpIntrusion.Plugin.Link.ClientLink.SharedProgramming);
        }
    }

    /// <summary>
    /// A page of the Intrusion tab that operators can put in a cell of any Smart Client view: the Workspace or
    /// Activity, as they are in the tab, compact, with no header. Dragged in from the view items in setup mode.
    /// </summary>
    internal sealed class IntrusionCellPlugin : ViewItemPlugin
    {
        internal static readonly Guid WorkspaceCellId = new Guid("397aedca-b1ed-4f0a-9af9-be2c2b05ec3e");
        internal static readonly Guid ActivityCellId = new Guid("0f07c421-34c7-4a31-b450-4f7a54d06e3e");

        private readonly Guid _id;
        private readonly string _name;
        private readonly string _section;

        private IntrusionCellPlugin(Guid id, string name, string section, Func<Image> icon)
        {
            _id = id;
            _name = name;
            _section = section;
            IconSource = CellIcons.From(icon);
        }

        public static IntrusionCellPlugin Workspace() =>
            new IntrusionCellPlugin(WorkspaceCellId, "Intrusion Workspace", ShellViewModel.WorkspaceSection, () => PluginIcons.Panels(16));

        public static IntrusionCellPlugin Activity() =>
            new IntrusionCellPlugin(ActivityCellId, "Intrusion Activity", ShellViewModel.EventsSection, () => PluginIcons.Schedule(16));

        public override Guid Id => _id;

        public override string Name => _name;

        public override ViewItemManager GenerateViewItemManager() => new IntrusionCellManager(_section);

        public override void Init()
        {
        }

        public override void Close()
        {
        }
    }

    /// <summary>The small picture beside a view item's name in the Smart Client's setup mode.</summary>
    internal static class CellIcons
    {
        public static VideoOS.Platform.UI.Controls.VideoOSIconSourceBase? From(Func<Image> draw)
        {
            try
            {
                using (Image image = draw())
                using (var stream = new System.IO.MemoryStream())
                {
                    image.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                    stream.Position = 0;
                    var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return new VideoOS.Platform.UI.Controls.VideoOSIconBitmapSource { BitmapSource = bitmap };
                }
            }
            catch (Exception ex)
            {
                // Without a picture the name still shows.
                PluginLog.Error(nameof(CellIcons), ex);
                return null;
            }
        }
    }

    internal sealed class IntrusionCellManager : ViewItemManager
    {
        private readonly string _section;

        public IntrusionCellManager(string section) : base(nameof(IntrusionCellManager))
        {
            _section = section;
        }

        public override ViewItemWpfUserControl GenerateViewItemWpfUserControl() => new IntrusionCellControl(_section);
    }

    /// <summary>The control XProtect places in the cell. It hosts the shell, showing one page.</summary>
    internal sealed class IntrusionCellControl : ViewItemWpfUserControl
    {
        private readonly IntrusionShell _shell = new IntrusionShell();
        private readonly string _section;

        public IntrusionCellControl(string section)
        {
            _section = section;
            Content = _shell;
            _shell.ViewModel.Cell.ToggleWanted += OnToggleWanted;
        }

        /// <summary>
        /// The cell can fill the view, from the button at the end of the page's title row or a double-click on the title,
        /// never from a click in the list: the page is operated in place, like the tab.
        /// </summary>
        public override bool Maximizable => true;

        public override bool Selectable => false;

        /// <summary>Set by the Smart Client when the cell fills the view or goes back; the button follows it.</summary>
        public override bool Maximized
        {
            get => base.Maximized;
            set
            {
                base.Maximized = value;
                _shell.ViewModel.Cell.IsMaximized = value;
            }
        }

        private void OnToggleWanted(object? sender, EventArgs e)
        {
            try
            {
                if (Maximized) FireRestoreRequestEvent();
                else FireMaximizeRequestEvent();
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(IntrusionCellControl) + ": maximize", ex);
            }
        }

        public override bool ShowToolbar => false;

        public override void Init()
        {
            try
            {
                ShellSetup.Connect(_shell, _section);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(IntrusionCellControl), ex);
            }
        }

        public override void Close()
        {
            _shell.ViewModel.Cell.ToggleWanted -= OnToggleWanted;
            _shell.Detach();
        }
    }
}
