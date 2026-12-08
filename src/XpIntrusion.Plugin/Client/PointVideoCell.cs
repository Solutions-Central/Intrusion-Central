using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using XpIntrusion.Ui.Video;
using VideoOS.Platform.Client;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.ViewModels;
using XpIntrusion.Ui.Views;

namespace XpIntrusion.Plugin.Client
{
    /// <summary>
    /// "Intrusion Point Video": a cell of any view that shows a point live, with the cameras linked to it, when a
    /// chosen point goes into alarm, opens, closes or is bypassed (as chosen). Set up in the Smart Client's setup
    /// mode, in the cell's properties; the settings are kept with the view.
    /// </summary>
    internal sealed class PointVideoCellPlugin : ViewItemPlugin
    {
        internal static readonly Guid PointVideoCellId = new Guid("39bccc77-a5b6-470a-b8bd-b7ed213fdde3");

        public PointVideoCellPlugin()
        {
            IconSource = CellIcons.From(() => PluginIcons.Point(16));
        }

        public override Guid Id => PointVideoCellId;

        public override string Name => "Intrusion Point Video";

        public override ViewItemManager GenerateViewItemManager() => new PointVideoCellManager();

        public override void Init()
        {
        }

        public override void Close()
        {
        }
    }

    /// <summary>One Point Video cell of one view: its settings, kept with the view as one property.</summary>
    internal sealed class PointVideoCellManager : ViewItemManager
    {
        private const string SettingsKey = "PointVideo";

        public PointVideoCellManager() : base(nameof(PointVideoCellManager))
        {
        }

        /// <summary>The settings changed: in the properties, or when the view's saved settings were read.</summary>
        public event EventHandler? SettingsChanged;

        public PointVideoSettings Settings => PointVideoSettings.Parse(GetProperty(SettingsKey));

        /// <summary>Keeps these settings with the view: XProtect saves the view when the operator leaves setup mode.</summary>
        public void Save(PointVideoSettings settings)
        {
            SetProperty(SettingsKey, settings.ToText());
            SaveProperties();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        public override void PropertiesLoaded()
        {
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        public override ViewItemWpfUserControl GenerateViewItemWpfUserControl() => new PointVideoCellControl(this);

        public override PropertiesWpfUserControl GeneratePropertiesWpfUserControl() => new PointVideoPropertiesControl(this);
    }

    /// <summary>The cell's settings in the Smart Client's Properties pane, in setup mode.</summary>
    internal sealed class PointVideoPropertiesControl : PropertiesWpfUserControl
    {
        private readonly PointVideoCellManager _manager;
        private PointVideoSettingsViewModel? _viewModel;

        public PointVideoPropertiesControl(PointVideoCellManager manager)
        {
            _manager = manager;
        }

        public override void Init()
        {
            try
            {
                var viewModel = new PointVideoSettingsViewModel(_manager.Settings)
                {
                    Site = () => ClientRuntime.Feed.Current,
                    CameraLookup = CameraLinks.For,
                    Cameras = CameraNames.All,
                };
                viewModel.Changed += (s, settings) => _manager.Save(settings);
                _viewModel = viewModel;
                Content = new PointVideoSettingsView(viewModel);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(PointVideoPropertiesControl), ex);
            }
        }

        public override void Close()
        {
            _viewModel = null;
            Content = null;
        }
    }

    /// <summary>XProtect's cameras by name, as the signed-in operator may see them: for the camera shown while a cell waits.</summary>
    internal static class CameraNames
    {
        /// <summary>A camera's name, or null when it is gone or not this operator's to see.</summary>
        public static string? Of(Guid id)
        {
            if (id == Guid.Empty) return null;
            if (ClientRuntime.IsDemo) return Core.Feed.DemoSettings.Cameras.FirstOrDefault(c => c.Key == id).Value;
            try
            {
                return VideoOS.Platform.Configuration.Instance.GetItem(id, VideoOS.Platform.Kind.Camera)?.Name;
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(CameraNames), ex);
                return null;
            }
        }

        /// <summary>Every camera the operator may see, by name.</summary>
        public static IReadOnlyList<CameraChoice> All()
        {
            if (ClientRuntime.IsDemo) return Core.Feed.DemoSettings.Cameras.Select(c => new CameraChoice(c.Key, c.Value)).ToList();
            return ClientSettings.Cameras();
        }
    }

    /// <summary>The control XProtect places in the cell.</summary>
    internal sealed class PointVideoCellControl : ViewItemWpfUserControl
    {
        private readonly PointVideoCellManager _manager;
        private readonly PointVideoView _view = new PointVideoView();

        public PointVideoCellControl(PointVideoCellManager manager)
        {
            _manager = manager;
            Content = _view;
        }

        /// <summary>The cell is watched, not operated: double-clicking it makes it fill the view, as a camera's does.</summary>
        public override bool Maximizable => true;

        public override bool Selectable => true;

        public override bool ShowToolbar => false;

        public override void Init()
        {
            try
            {
                _view.CameraLookup = CameraLinks.For;
                _view.CameraName = CameraNames.Of;
                _view.VideoFactory = () => new MipVideoHost(slim: true, zoom: true);
                _view.Log = text => PluginLog.Info("Point Video", text);
                _view.Settings = _manager.Settings;
                _manager.SettingsChanged += OnSettingsChanged;
                _view.MouseLeftButtonUp += OnClicked;
                _view.MouseDoubleClick += OnDoubleClicked;
                _view.Attach(ClientRuntime.Feed, ClientRuntime.Events);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(PointVideoCellControl), ex);
            }
        }

        public override void Close()
        {
            _manager.SettingsChanged -= OnSettingsChanged;
            _view.MouseLeftButtonUp -= OnClicked;
            _view.MouseDoubleClick -= OnDoubleClicked;
            _view.Detach();
        }

        private void OnSettingsChanged(object? sender, EventArgs e)
        {
            // Raised from the Properties pane and when XProtect reads the view; the cell lives on the screen's thread.
            if (Dispatcher.CheckAccess()) _view.Settings = _manager.Settings;
            else Dispatcher.BeginInvoke(new Action(() => _view.Settings = _manager.Settings));
        }

        private void OnClicked(object sender, System.Windows.Input.MouseButtonEventArgs e) => FireClickEvent();

        private void OnDoubleClicked(object sender, System.Windows.Input.MouseButtonEventArgs e) => FireDoubleClickEvent();
    }
}
