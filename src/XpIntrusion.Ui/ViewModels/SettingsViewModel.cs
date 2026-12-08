using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Input;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.Video;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>
    /// The settings of one thing, opened from its row's Settings entry: the cameras that go with it and,
    /// for a point, the kind of device it is. Kept by the Event Server, for everyone. One small dialog over
    /// the tab, like the question before an action. The cameras are the ones associated with its unit in
    /// the Management Client (Access Control): shown here, changed there, so they are set in one place.
    /// </summary>
    public sealed class SettingsViewModel : ObservableObject
    {
        private const string NoCamera = "None";
        private const string Automatic = "Automatic";

        private string? _rowKey;
        private string _subject = string.Empty;
        private ThingKind _kind;
        private IReadOnlyList<Guid> _cameras = Array.Empty<Guid>();
        private IReadOnlyList<string> _cameraNames = new[] { NoCamera };
        private int _deviceType;
        private string _guess = string.Empty;
        private bool _isBusy;
        private string _error = string.Empty;

        public SettingsViewModel()
        {
            Save = new RelayCommand(SaveNow);
            Cancel = new RelayCommand(Close);
        }

        /// <summary>Where settings come from and go to. Null where they cannot be changed: nothing then opens.</summary>
        public ISettingsSource? Source { get; set; }

        /// <summary>The cameras the operator can see, for naming the ones linked. Without it they show as not available.</summary>
        public Func<IReadOnlyList<CameraChoice>>? Cameras { get; set; }

        public ICommand Save { get; }

        public ICommand Cancel { get; }

        public bool IsOpen => _rowKey != null;

        public string Title => "Settings";

        /// <summary>What the settings are of: "P14 - Kitchen Window".</summary>
        public string Subject
        {
            get => _subject;
            private set => Set(ref _subject, value);
        }

        /// <summary>The names of the cameras linked to it, or "None".</summary>
        public IReadOnlyList<string> CameraNames
        {
            get => _cameraNames;
            private set => Set(ref _cameraNames, value);
        }

        /// <summary>Where the cameras are linked, where they are shown, and what is used when there are none.</summary>
        public string CamerasNote => "Linked in the Management Client: Access Control, this panel's integration, Associated Cameras. " + (_kind switch
        {
            ThingKind.Point => "Shown with this point's events and alarms. Without cameras of its own, its area's are used, then its panel's.",
            ThingKind.Area => "Shown with this area's events and alarms, and with its points' when they have no cameras of their own.",
            ThingKind.Panel => "Shown with the panel's events and alarms, and with anything of the panel's that has no cameras of its own.",
            _ => "Shown with its events and alarms. Without cameras of its own, the panel's are used.",
        });

        /// <summary>Whether anything here can be changed: a point's device type. Everything else is only shown.</summary>
        public bool CanSave => HasDeviceType;

        /// <summary>"Cancel" when there is something to save, else "Close".</summary>
        public string CloseLabel => CanSave ? "Cancel" : "Close";

        public bool HasDeviceType => _kind == ThingKind.Point;

        public IReadOnlyList<string> DeviceTypeNames { get; } = new[] { Automatic }.Concat(PointKinds.All.Select(PointKinds.Name)).ToList();

        public int DeviceTypeIndex
        {
            get => _deviceType;
            set
            {
                if (value >= 0 && Set(ref _deviceType, Math.Min(value, DeviceTypeNames.Count - 1))) Raise(nameof(DeviceTypeNote));
            }
        }

        /// <summary>What Automatic means for this point: the guess from its name.</summary>
        public string DeviceTypeNote => _deviceType == 0
            ? (_guess.Length == 0 ? "Nothing in the point's name says what it is, so it shows as Other." : "Guessed from the point's name: " + _guess + ".")
            : "Shown as the picture beside the point and on maps.";

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (Set(ref _isBusy, value)) Raise(nameof(IsIdle));
            }
        }

        public bool IsIdle => !_isBusy;

        public string Error
        {
            get => _error;
            private set
            {
                if (Set(ref _error, value)) Raise(nameof(HasError));
            }
        }

        public bool HasError => _error.Length > 0;

        /// <summary>Opens the settings of the thing a Workspace row stands for. Nothing opens for a heading.</summary>
        /// <param name="name">The row's name, which for a point is its own text (used for the device type guess).</param>
        /// <param name="number">The row's number ("P14"), for a point, door or output: the subject is named from it, as everywhere ("P14 - Kitchen Window").</param>
        public void Open(string rowKey, string name, string number = "")
        {
            ThingKind? kind = ThingSettings.KindOf(rowKey);
            ISettingsSource? source = Source;
            if (kind == null || source == null) return;

            _kind = kind.Value;
            ThingSetting current = source.Current.Get(rowKey);

            // The cameras linked to it, by the names this operator sees them by.
            var visible = new List<CameraChoice>();
            try
            {
                visible.AddRange(Cameras?.Invoke() ?? Array.Empty<CameraChoice>());
            }
            catch (Exception)
            {
                // Without the list they show as not available.
            }

            _cameras = current.Cameras;
            CameraNames = _cameras.Count == 0
                ? new[] { NoCamera }
                : _cameras.Select(id => visible.FirstOrDefault(c => c.Id == id)?.Name ?? "Camera Not Available to You").ToList();

            _guess = kind == ThingKind.Point && PointKinds.Guess(name) is PointKind guessed && guessed != PointKind.Other ? PointKinds.Name(guessed) : string.Empty;
            _deviceType = current.DeviceType == null ? 0 : PointKinds.All.ToList().IndexOf(current.DeviceType.Value) + 1;

            int n = int.TryParse(new string(number.Where(char.IsDigit).ToArray()), out int parsed) ? parsed : 0;
            Subject = n <= 0 ? name : kind switch
            {
                ThingKind.Point => UnitNames.Point(n, name),
                ThingKind.Door => UnitNames.Door(n, name),
                ThingKind.Output => UnitNames.Output(n, name),
                _ => name,
            };
            Error = string.Empty;
            IsBusy = false;
            _rowKey = rowKey;
            Raise(nameof(CamerasNote));
            Raise(nameof(HasDeviceType));
            Raise(nameof(CanSave));
            Raise(nameof(CloseLabel));
            Raise(nameof(DeviceTypeIndex));
            Raise(nameof(DeviceTypeNote));
            Raise(nameof(IsOpen));
        }

        public void Close()
        {
            _rowKey = null;
            Error = string.Empty;
            IsBusy = false;
            Raise(nameof(IsOpen));
        }

        /// <summary>What the dialog says now, as a setting: the linked cameras as they are, and the device type chosen.</summary>
        public ThingSetting Chosen()
        {
            PointKind? kind = _kind == ThingKind.Point && _deviceType > 0 ? PointKinds.All[_deviceType - 1] : (PointKind?)null;
            return new ThingSetting(_cameras, kind);
        }

        private async void SaveNow()
        {
            string? rowKey = _rowKey;
            ISettingsSource? source = Source;
            if (rowKey == null || source == null || _isBusy || !CanSave) return;

            // An async void handler: nothing may escape it, or it takes the Smart Client down.
            try
            {
                IsBusy = true;
                Error = string.Empty;
                string refusal = await source.ChangeAsync(rowKey, Chosen(), CancellationToken.None);
                if (_rowKey != rowKey) return;
                if (refusal.Length == 0) Close();
                else Error = refusal;
            }
            catch (Exception ex)
            {
                Error = "The settings could not be kept. " + ex.Message;
            }
            finally
            {
                IsBusy = false;
            }
        }
    }
}
