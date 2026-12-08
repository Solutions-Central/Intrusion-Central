using System;
using System.Windows.Controls;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.ViewModels;

namespace XpIntrusion.Ui.Views
{
    /// <summary>An Intrusion Point Video cell's settings. Choose Points… opens the dialog over the Smart Client.</summary>
    public partial class PointVideoSettingsView : UserControl
    {
        public PointVideoSettingsView(PointVideoSettingsViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            DataContext = viewModel;
            viewModel.ChooseWanted += (s, e) => Choose();
        }

        public PointVideoSettingsViewModel ViewModel { get; }

        private void Choose()
        {
            SiteSnapshot site = ViewModel.Site?.Invoke() ?? SiteSnapshot.Empty;
            var dialog = new ChoosePointsViewModel(site, ViewModel.Settings, ViewModel.CameraLookup);
            if (ChoosePointsWindow.Ask(this, dialog)) ViewModel.UsePoints(dialog.EveryPoint, dialog.Chosen);
        }
    }
}
