using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using XpIntrusion.Ui.ViewModels;

namespace XpIntrusion.Ui.Views
{
    /// <summary>The Choose Points dialog's content. <see cref="ChoosePointsWindow"/> shows it over the Smart Client.</summary>
    public partial class ChoosePointsView : UserControl
    {
        public ChoosePointsView(ChoosePointsViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

            // The window has no title bar of its own: it is moved by its heading.
            Heading.MouseLeftButtonDown += (s, e) => Window.GetWindow(this)?.DragMove();
            Loaded += (s, e) => Find.Focus();
        }

        /// <summary>Use These Points (true) or Cancel (false) was pressed.</summary>
        public event Action<bool>? Closed;

        private void OnUse(object sender, RoutedEventArgs e) => Closed?.Invoke(true);

        private void OnCancel(object sender, RoutedEventArgs e) => Closed?.Invoke(false);
    }

    /// <summary>Shows Choose Points as a dialog over the window the settings are in.</summary>
    public static class ChoosePointsWindow
    {
        /// <returns>True when the operator pressed Use These Points.</returns>
        public static bool Ask(FrameworkElement from, ChoosePointsViewModel viewModel)
        {
            var view = new ChoosePointsView(viewModel);
            var window = new Window
            {
                Content = view,
                Title = "Choose Points",
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };

            // Over the Smart Client: its own window when the settings are in a WPF window, else the window that holds them.
            Window? owner = Window.GetWindow(from);
            if (owner != null) window.Owner = owner;
            else if (PresentationSource.FromVisual(from) is HwndSource source) new WindowInteropHelper(window).Owner = source.Handle;
            if (window.Owner == null) window.WindowStartupLocation = WindowStartupLocation.CenterScreen;

            bool chosen = false;
            view.Closed += used =>
            {
                chosen = used;
                window.Close();
            };
            window.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                window.Close();
                e.Handled = true;
            };
            window.ShowDialog();
            return chosen;
        }
    }
}
