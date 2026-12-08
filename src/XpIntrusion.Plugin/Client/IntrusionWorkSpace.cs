using System;
using System.Collections.Generic;
using System.Drawing;
using VideoOS.Platform.Client;
using XpIntrusion.Ui.Views;

namespace XpIntrusion.Plugin.Client
{
    /// <summary>Adds the "Intrusion" tab to the Smart Client, filled by one full-size view item.</summary>
    internal sealed class IntrusionWorkSpacePlugin : WorkSpacePlugin
    {
        internal static readonly Guid WorkSpaceId = new Guid("0c9a4f7b-5d21-4e8a-a3f6-71b2c8d9e402");

        public override Guid Id => WorkSpaceId;

        public override string Name => "Intrusion";

        public override bool IsSetupStateSupported => false;

        public override void Init()
        {
            LoadProperties(true);
            ViewAndLayoutItem.Layout = new[] { new Rectangle(0, 0, 1000, 1000) };
            ViewAndLayoutItem.Name = Name;
            ViewAndLayoutItem.InsertViewItemPlugin(0, new IntrusionViewItemPlugin(), new Dictionary<string, string>());
        }

        public override void Close()
        {
        }
    }

    internal sealed class IntrusionViewItemPlugin : ViewItemPlugin
    {
        internal static readonly Guid ViewItemId = new Guid("b84e1d63-92f0-47ac-8c15-3e6a0f5d2b97");

        public override Guid Id => ViewItemId;

        public override string Name => "Intrusion";

        /// <summary>The tab's content is not something operators add to their own views.</summary>
        public override bool HideSetupItem => true;

        public override ViewItemManager GenerateViewItemManager() => new IntrusionViewItemManager();

        public override void Init()
        {
        }

        public override void Close()
        {
        }
    }

    internal sealed class IntrusionViewItemManager : ViewItemManager
    {
        public IntrusionViewItemManager() : base(nameof(IntrusionViewItemManager))
        {
        }

        public override ViewItemWpfUserControl GenerateViewItemWpfUserControl() => new IntrusionViewItemControl();
    }

    /// <summary>The control XProtect places in the tab. It only hosts the shell from XpIntrusion.Ui.</summary>
    internal sealed class IntrusionViewItemControl : ViewItemWpfUserControl
    {
        private readonly IntrusionShell _shell = new IntrusionShell();

        public IntrusionViewItemControl()
        {
            Content = _shell;
        }

        public override bool Maximizable => false;

        public override bool Selectable => false;

        public override bool ShowToolbar => false;

        public override void Init()
        {
            try
            {
                ShellSetup.Connect(_shell, null);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(IntrusionViewItemControl), ex);
            }
        }

        public override void Close()
        {
            _shell.Detach();
        }
    }
}
