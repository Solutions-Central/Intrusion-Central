using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using XpIntrusion.Ui.ViewModels;

namespace XpIntrusion.Ui.Views
{
    public partial class WorkspaceView : UserControl
    {
        /// <summary>Which of the list's columns is Name, the one that gives way when another is made wider.</summary>
        private const int NameColumn = 2;

        /// <summary>Widening the other columns never squeezes Name below this.</summary>
        private const double NarrowestName = 140;

        /// <summary>How long the pointer has to rest on a name before its detail card opens.</summary>
        public static readonly TimeSpan DetailDelay = TimeSpan.FromSeconds(1.5);

        private readonly DispatcherTimer _rest = new DispatcherTimer { Interval = DetailDelay };
        private FrameworkElement? _restingOn;

        public WorkspaceView()
        {
            InitializeComponent();
            _rest.Tick += OnRested;

            // A page that is put away takes its card with it.
            IsVisibleChanged += (s, e) =>
            {
                if (!IsVisible) LeaveName();
            };
            Unloaded += (s, e) => LeaveName();
            SizeChanged += (s, e) => { if (e.WidthChanged) FitColumns(); };
            DataContextChanged += (s, e) =>
            {
                if (e.OldValue is WorkspaceViewModel old) old.PropertyChanged -= OnViewModelChanged;
                if (e.NewValue is WorkspaceViewModel now) now.PropertyChanged += OnViewModelChanged;
                FitColumns();
            };
        }

        /// <summary>A double-click on the title makes a cell fill the view, or go back, as the button at the end of the row does.</summary>
        private void OnTitlePressed(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2 || !(DataContext is WorkspaceViewModel viewModel) || !viewModel.Cell.CanMaximize) return;
            viewModel.Cell.Toggle.Execute(null);
            e.Handled = true;
        }

        /// <summary>Whether rows have actions, and whether the page is in a cell, change how much room the columns have.</summary>
        private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(WorkspaceViewModel.CanAct) || e.PropertyName == nameof(WorkspaceViewModel.IsCompact))
            {
                Dispatcher.BeginInvoke(new Action(FitColumns));
            }
        }

        /// <summary>However narrow the page, Name keeps this much before the other columns give way.</summary>
        private const double NameBeforeGivingWay = 160;

        /// <summary>What the list's card takes beside its columns: its padding and border, and the room kept for the scroll bar.</summary>
        private const double ListChrome = 12 + 12 + 2 + 12;

        /// <summary>The arrow column at the start of every line, and the Actions column at the end.</summary>
        private const double ArrowColumn = 84;
        private const double ActionsColumn = 176;

        /// <summary>Narrower than this (inside its margins), a cell's filters share the row instead of each keeping its own width.</summary>
        private const double NarrowestFilters = 700;

        /// <summary>
        /// On a narrow page (a cell of a view) Last Change, then Point, then Status give way for now, so Name keeps
        /// its room; they come back with the room. The operator's own choices in the Columns menu are kept.
        /// </summary>
        private void FitColumns()
        {
            if (!(DataContext is WorkspaceViewModel viewModel) || ActualWidth <= 0) return;
            double page = ActualWidth - Page.Margin.Left - Page.Margin.Right;
            double room = page - ListChrome - ArrowColumn - (viewModel.CanAct ? ActionsColumn : 0) - NameBeforeGivingWay;
            viewModel.Layout.Fit(Math.Max(0, room), "LastChange", "Point", "Status");

            bool narrow = viewModel.IsCompact && page < NarrowestFilters;
            FilterRow.ColumnDefinitions[0].Width = narrow ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
            // The last column is the maximize button's, and keeps its own width.
            for (int i = 1; i < FilterRow.ColumnDefinitions.Count - 1; i++)
            {
                FilterRow.ColumnDefinitions[i].Width = narrow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            }

            foreach (UIElement child in FilterRow.Children)
            {
                if (!(child is ComboBox filter) || filter == ColumnsMenu) continue;
                if (narrow) filter.MinWidth = 0;
                else filter.ClearValue(MinWidthProperty);
            }
        }

        /// <summary>
        /// The panel filter never shows blank: if its list changes under it and it loses its selection, it takes the
        /// view model's choice (All Panels, or the panel chosen) back once the change is done.
        /// </summary>
        private void OnPanelFilterChanged(object sender, SelectionChangedEventArgs e)
        {
            if (PanelFilter.SelectedIndex >= 0 || PanelFilter.Items.Count == 0) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                PanelFilter.GetBindingExpression(Selector.SelectedIndexProperty)?.UpdateTarget()));
        }

        /// <summary>The pointer came onto a row's name. If it stays there, the detail card opens.</summary>
        private void OnNameEntered(object sender, MouseEventArgs e)
        {
            _restingOn = sender as FrameworkElement;
            _rest.Stop();
            _rest.Start();
        }

        /// <summary>The pointer left the name: no card, or no card any more.</summary>
        private void OnNameLeft(object sender, MouseEventArgs e) => LeaveName();

        private void LeaveName()
        {
            _rest.Stop();
            _restingOn = null;
            (DataContext as WorkspaceViewModel)?.HideDetail();
        }

        /// <summary>The pointer has rested on a name long enough. The card opens under that name.</summary>
        private void OnRested(object? sender, EventArgs e)
        {
            _rest.Stop();
            try
            {
                // The list may have been made again in the meantime, and the name with it.
                FrameworkElement? name = _restingOn;
                if (name == null || !name.IsVisible || !name.IsMouseOver) return;
                if (!(name.DataContext is WorkspaceRowViewModel row) || !(DataContext is WorkspaceViewModel viewModel)) return;

                DetailPopup.PlacementTarget = name;
                viewModel.ShowDetail(row.Key);
            }
            catch (Exception)
            {
                // The card is a convenience. Whatever goes wrong with it, the list carries on without it.
                (DataContext as WorkspaceViewModel)?.HideDetail();
            }
        }

        /// <summary>
        /// The Columns menu works like a row's Actions menu: choosing an entry shows or hides that column
        /// and clears the choice again, so the menu always shows its own name.
        /// </summary>
        private void OnColumnPicked(object sender, SelectionChangedEventArgs e)
        {
            e.Handled = true;
            if (!(sender is ComboBox menu) || !(menu.SelectedItem is string label)) return;

            menu.SelectedIndex = -1;
            (DataContext as WorkspaceViewModel)?.PickColumn(label);
        }

        /// <summary>
        /// A row's Actions menu is a list that never keeps a selection: choosing an entry hands it to
        /// the row and clears the list again, so the same entry can be chosen a second time.
        /// </summary>
        private void OnActionPicked(object sender, SelectionChangedEventArgs e)
        {
            e.Handled = true;
            if (!(sender is ComboBox menu) || !(menu.SelectedItem is string label)) return;

            var row = menu.DataContext as WorkspaceRowViewModel;
            menu.SelectedIndex = -1;
            row?.Pick(label);
        }

        /// <summary>
        /// A divider is being dragged. Point is resized by its right edge. Status and Last Change stand
        /// to the right of Name, which gives way, so they are resized by their left edge: dragging left
        /// makes them wider. Either way the divider stays under the pointer.
        /// </summary>
        private void OnDividerDragged(object sender, DragDeltaEventArgs e)
        {
            if (!(DataContext is WorkspaceViewModel viewModel) || !(sender is FrameworkElement divider) || !(divider.Tag is string column)) return;

            double wider = column == "Point" ? e.HorizontalChange : -e.HorizontalChange;

            // What a column gains, Name loses, and Name is never squeezed to nothing.
            wider = Math.Min(wider, Math.Max(0, Header.ColumnDefinitions[NameColumn].ActualWidth - NarrowestName));
            viewModel.Layout.Resize(column, viewModel.Layout.Width(column) + wider);
            e.Handled = true;
        }

        /// <summary>A divider was double-clicked: its column goes back to the width it was designed with.</summary>
        private void OnDividerReset(object sender, MouseButtonEventArgs e)
        {
            if (!(DataContext is WorkspaceViewModel viewModel) || !(sender is FrameworkElement divider) || !(divider.Tag is string column)) return;
            viewModel.Layout.Reset(column);
            e.Handled = true;
        }
    }
}
