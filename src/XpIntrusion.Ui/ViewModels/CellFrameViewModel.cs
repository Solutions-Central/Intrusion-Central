using System;
using System.Windows.Input;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>
    /// A page shown in a cell of a Smart Client view (the Workspace or Activity): whether the cell can fill the view, whether
    /// it does now, and the button at the end of the page's title row that makes it do so or go back. The host (the
    /// plugin's cell) does the maximizing and says when it happened.
    /// </summary>
    public sealed class CellFrameViewModel : ObservableObject
    {
        private bool _canMaximize;
        private bool _isMaximized;

        public CellFrameViewModel()
        {
            Toggle = new RelayCommand(() =>
            {
                if (_canMaximize) ToggleWanted?.Invoke(this, EventArgs.Empty);
            });
        }

        /// <summary>The button or a double-click on the title asked for the cell to fill the view, or to go back.</summary>
        public event EventHandler? ToggleWanted;

        /// <summary>The page is in a cell that can fill the view. False in the Intrusion tab.</summary>
        public bool CanMaximize
        {
            get => _canMaximize;
            set => Set(ref _canMaximize, value);
        }

        /// <summary>The cell fills the view now, as the Smart Client says.</summary>
        public bool IsMaximized
        {
            get => _isMaximized;
            set
            {
                if (!Set(ref _isMaximized, value)) return;
                Raise(nameof(ToggleText));
                Raise(nameof(Icon));
            }
        }

        public ICommand Toggle { get; }

        /// <summary>"Maximize" or "Restore", for the button's tooltip and name.</summary>
        public string ToggleText => _isMaximized ? "Restore" : "Maximize";

        /// <summary>Corners pointing out to fill the view, or in to go back.</summary>
        public string Icon => _isMaximized
            ? "M9,3 L9,9 L3,9 M15,3 L15,9 L21,9 M21,15 L15,15 L15,21 M3,15 L9,15 L9,21"
            : "M3,9 L3,3 L9,3 M15,3 L21,3 L21,9 M21,15 L21,21 L15,21 M9,21 L3,21 L3,15";
    }
}
