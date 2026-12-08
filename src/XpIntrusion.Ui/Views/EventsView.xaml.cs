using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using XpIntrusion.Core.Events;
using XpIntrusion.Ui.ViewModels;
using XpIntrusion.Ui.Video;

namespace XpIntrusion.Ui.Views
{
    public partial class EventsView : UserControl
    {

        /// <summary>Widening the other columns never squeezes Name below this.</summary>
        private const double NarrowestName = 80;

        /// <summary>Two pictures stand side by side only when each can be at least this wide. Less in a cell of a view.</summary>
        private double NarrowestPictureAcross => _viewModel?.IsCompact == true ? 160 : 240;

        private const double GapBetweenPictures = 14;

        /// <summary>A camera's name under its picture, with the gap above it.</summary>
        private const double CaptionRoom = 26;

        /// <summary>The row of buttons under the timeline, before it has been laid out once.</summary>
        private const double ActionsRoom = 56;

        /// <summary>However short the view, the pictures together keep at least this much height; the page then scrolls. Less in a cell of a view.</summary>
        private double ShortestPictures => _viewModel?.IsCompact == true ? 120 : 200;

        /// <summary>However short the view, a picture is never made shorter than this to fit it (unless it is too narrow for it); the page then scrolls. Less in a cell of a view.</summary>
        private double ShortestPicture => _viewModel?.IsCompact == true ? 100 : 180;

        /// <summary>The gap between the title row across a cell of a view and the list and recording under it.</summary>
        private const double UnderHead = 12;

        /// <summary>
        /// Puts the title, filters and Find over the list (the tab) or across the whole page (a cell of a view), and
        /// leaves the recording level with the list under it.
        /// </summary>
        private void PlaceHead()
        {
            bool across = _viewModel?.IsCompact == true;
            if (across && Head.Parent == ListColumn)
            {
                ListColumn.Children.Remove(Head);
                Grid.SetRow(Head, 0);
                Grid.SetColumnSpan(Head, 3);
                Page.Children.Add(Head);
            }
            else if (!across && Head.Parent == Page)
            {
                Page.Children.Remove(Head);
                Grid.SetRow(Head, 0);
                Grid.SetColumnSpan(Head, 1);
                ListColumn.Children.Add(Head);
            }

            // Find beside the filters on the one row, as wide as the row leaves it; Export CSV stays in the tab.
            if (across && FindBox.Parent == FindRow)
            {
                FindRow.Children.Remove(FindBox);
                FindBox.Width = double.NaN;
                FindBox.Margin = new Thickness(16, 0, 12, 0);
                FindBox.VerticalAlignment = VerticalAlignment.Bottom;
                Grid.SetColumn(FindBox, 1);
                FilterRow.ColumnDefinitions[0].Width = GridLength.Auto;
                FilterRow.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
                FilterRow.Children.Add(FindBox);
                FindRow.Visibility = Visibility.Collapsed;
            }
            else if (!across && FindBox.Parent == FilterRow)
            {
                FilterRow.Children.Remove(FindBox);
                FindBox.Width = 340;
                FindBox.Margin = new Thickness(0);
                FindBox.VerticalAlignment = VerticalAlignment.Stretch;
                Grid.SetColumn(FindBox, 0);
                FilterRow.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                FilterRow.ColumnDefinitions[1].Width = GridLength.Auto;
                FindRow.Children.Add(FindBox);
                FindRow.Visibility = Visibility.Visible;
            }

            // The timeline in a cell is XProtect's slim one; the slot keeps less room for it.
            TimelineSlot.MinHeight = across ? 48 : 96;

            _asideTop = across ? UnderHead : 0;
            Aside.Margin = new Thickness(0, _asideTop, 0, 0);
            FitColumns();
        }

        /// <summary>Where the recording's card starts below its row: level with the list's card.</summary>
        private double _asideTop;

        /// <summary>The height the title row takes above the list and the recording when it is across the page.</summary>
        private double HeadAbove => Head.Parent == Page ? Head.ActualHeight + UnderHead : 0;

        /// <summary>The view height the pictures were last sized for, so a new height sizes them again.</summary>
        private double _placedFor;

        private EventsViewModel? _viewModel;
        private ScrollViewer? _scroller;
        private IVideoHost? _video;

        public EventsView()
        {
            InitializeComponent();
            RecordingActions.Attach(() => _video);
            RecordingActions.Log = text => Log?.Invoke(text);
            DataContextChanged += (s, e) => Listen(e.NewValue as EventsViewModel);

            // A title that wraps to another line, or a timeline of another height, leaves the pictures another height.
            Heading.SizeChanged += (s, e) => { if (e.HeightChanged) PlacePictures(); };
            Head.SizeChanged += (s, e) =>
            {
                if (!e.HeightChanged || Head.Parent != Page) return;
                FitList();
                PlacePictures();
            };
            TimelineSlot.SizeChanged += (s, e) => { if (e.HeightChanged) PlacePictures(); };
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            SizeChanged += (s, e) => { if (e.WidthChanged) FitColumns(); };
            IsVisibleChanged += OnVisibleChanged;

            // The list is never taller than the page's view, so it scrolls inside its card and draws only the
            // lines in view. Until the page has been laid out once its view is not known: the screen's height
            // keeps the first drawing to about a screenful of lines, and the first scroll event sets it exactly.
            ListColumn.MaxHeight = Math.Max(MinimumListHeight, SystemParameters.WorkArea.Height);
        }

        /// <summary>The page's own margins above and below, which the list leaves room for within the view.</summary>
        private double PageMargins => Page.Margin.Top + Page.Margin.Bottom;

        /// <summary>However short the view, the list keeps room for a few lines; the page then scrolls. Fewer in a cell of a view.</summary>
        private double MinimumListHeight => _viewModel?.IsCompact == true ? 160 : 360;

        /// <summary>Narrower than this (inside its margins), a cell of a view shows the list or a recording, not both.</summary>
        private const double NarrowestBeside = 820;

        /// <summary>Lays the list and the recording out in one place, taking turns (narrow), or side by side.</summary>
        private void Narrow(bool narrow)
        {
            _viewModel!.IsNarrow = narrow;
            Grid.SetColumnSpan(ListColumn, narrow ? 3 : 1);
            Grid.SetColumn(Aside, narrow ? 0 : 2);
            Grid.SetColumnSpan(Aside, narrow ? 3 : 1);
            PageDivider.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;

            // Find gives its room to the filters, which share what the title leaves rather than each keeping its own width.
            FindBox.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            // The last column is the maximize button's, and keeps its own width.
            for (int i = 2; i < FilterRow.ColumnDefinitions.Count - 1; i++)
            {
                FilterRow.ColumnDefinitions[i].Width = narrow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            }

            foreach (UIElement child in FilterRow.Children)
            {
                if (!(child is ComboBox filter)) continue;
                if (narrow) filter.MinWidth = 0;
                else filter.ClearValue(MinWidthProperty);
            }
        }

        /// <summary>
        /// What the list's card takes beside its columns: its padding and border, and the heading's margins,
        /// which leave the scroll bar its place.
        /// </summary>
        private const double ListChrome = 12 + 12 + 2 + 12 + 24;

        /// <summary>
        /// Tells the list how wide its columns may be together, so the recording keeps its narrowest beside
        /// it: on a narrow page some columns give way (see <see cref="EventsLayoutViewModel.Fit"/>).
        /// </summary>
        private void FitColumns()
        {
            if (_viewModel == null || ActualWidth <= 0) return;
            double page = ActualWidth - Page.Margin.Left - Page.Margin.Right;

            // A small cell of a view has no room for both side by side: the list fills it, and an event's recording
            // takes its place until Back to List.
            bool narrow = _viewModel.IsCompact && page < NarrowestBeside;
            if (narrow != _viewModel.IsNarrow) Narrow(narrow);

            // In a cell of a view the recording keeps at least half the room: the pictures are what the cell is for.
            double recording = narrow ? 0 : _viewModel.IsCompact ? Math.Max(360, Math.Floor((page - 22) / 2)) : 360;
            if (Math.Abs(RecordingColumn.MinWidth - recording) > 0.5) RecordingColumn.MinWidth = recording;
            double room = narrow ? page - ListChrome : page - 22 - RecordingColumn.MinWidth - ListChrome;
            _viewModel.Layout.Fit(Math.Max(0, room));
        }

        /// <summary>Makes the viewer for recordings. Set by whoever hosts the screens; without it no video is shown.</summary>
        public Func<IVideoHost>? VideoFactory { get; set; }

        /// <summary>Told when video fails. Set by whoever hosts the screens, who writes it to a log.</summary>
        public Action<string>? Log { get; set; }

        /// <summary>Lets go of the viewer, its timeline and its camera connections.</summary>
        public void ReleaseVideo()
        {
            VideoSlot1.Content = null;
            VideoSlot2.Content = null;
            TimelineSlot.Content = null;
            if (_video != null)
            {
                _video.Dispose();
                _video = null;
            }
        }

        private void Listen(EventsViewModel? viewModel)
        {
            if (_viewModel != null)
            {
                _viewModel.RecordingRequested -= OnRecordingRequested;
                _viewModel.SeekRequested -= OnSeekRequested;
                _viewModel.RecordingCleared -= OnRecordingCleared;
                _viewModel.PropertyChanged -= OnViewModelChanged;
            }

            _viewModel = viewModel;
            if (_viewModel != null)
            {
                _viewModel.RecordingRequested += OnRecordingRequested;
                _viewModel.SeekRequested += OnSeekRequested;
                _viewModel.RecordingCleared += OnRecordingCleared;
                _viewModel.PropertyChanged += OnViewModelChanged;

                // An event may have been selected before this page was connected to its data.
                _viewModel.ShowSelectedRecording();
                PlaceHead();
                FitColumns();
            }
        }

        private void OnRecordingRequested(IReadOnlyList<Guid> cameras, DateTimeOffset at)
        {
            Try("shown", () =>
            {
                if (_video == null && VideoFactory != null)
                {
                    _video = VideoFactory();
                    VideoSlot1.Content = _video.View(0);
                    if (_video.Pictures > 1) VideoSlot2.Content = _video.View(1);

                    // A viewer with no timeline of its own leaves no gap where one would be.
                    TimelineSlot.Content = _video.Timeline;
                    TimelineSlot.Visibility = _video.Timeline == null ? Visibility.Collapsed : Visibility.Visible;
                }

                // Each event's pictures start unzoomed, even on a camera the last one showed too.
                _video?.ResetZoom();
                _video?.Show(cameras, at);
            });
        }

        private void OnSeekRequested(DateTimeOffset at)
        {
            Try("moved", () => _video?.Seek(at));
        }

        private void OnRecordingCleared(object? sender, EventArgs e)
        {
            Try("let go of", () => _video?.Clear());
        }

        private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(EventsViewModel.HasTwoCameras)) PlacePictures();
            if (e.PropertyName == nameof(EventsViewModel.IsCompact))
            {
                PlaceHead();
                // The margins change with it, after this: measured again once they have.
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    FitColumns();
                    FitList();
                }));
            }
        }

        private void OnPicturesSized(object sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged) PlacePictures();
        }

        /// <summary>
        /// Gives the pictures their place and size from the room there is, each in the shape of a
        /// wide-screen camera picture: as wide as the recording allows, but never so tall that the
        /// heading, the pictures, the timeline and the buttons do not fit on the screen together. Two
        /// pictures stand side by side or one above the other, whichever shows them bigger.
        /// </summary>
        private void PlacePictures()
        {
            double room = Pictures.ActualWidth;
            if (room <= 0) return;

            // The height the pictures may take: the view, less the page's margins and everything else in the recording's card.
            // The view is looked for here too: a page drawn without a window (the preview tool) is never told it was loaded.
            if (_scroller == null) _scroller = FindScroller();

            // The view's height as it says it, or, before it has said (it tells only after laying out), its own height.
            double view = _scroller == null ? 0 : _scroller.ViewportHeight > 0 ? _scroller.ViewportHeight : _scroller.ActualHeight;
            double tallest = double.PositiveInfinity;
            if (view > 0)
            {
                double actions = Actions.ActualHeight > 0 ? Math.Min(Actions.ActualHeight, ActionsRoom + 8) : ActionsRoom;
                double around = Aside.Padding.Top + Aside.Padding.Bottom + Aside.BorderThickness.Top + Aside.BorderThickness.Bottom
                    + Heading.ActualHeight + Pictures.Margin.Top
                    + TimelineSlot.Margin.Top + Math.Max(TimelineSlot.MinHeight, TimelineSlot.ActualHeight)
                    + Actions.Margin.Top + actions;
                tallest = Math.Max(ShortestPictures, view - PageMargins - HeadAbove - around);
                _placedFor = _scroller!.ViewportHeight;
            }

            // As tall as the width allows and the view leaves room for, but not squeezed below a useful size to fit a short view.
            double Tall(double width, double most) => Math.Max(0, Math.Min(width * 9 / 16, Math.Max(most, Math.Min(width * 9 / 16, ShortestPicture))));
            bool two = _viewModel != null && _viewModel.HasTwoCameras;
            double eachAcross = (room - GapBetweenPictures) / 2;
            double acrossHeight = two && eachAcross >= NarrowestPictureAcross ? Tall(eachAcross, tallest - CaptionRoom) : 0;
            double downHeight = two ? Tall(room, (tallest - GapBetweenPictures) / 2 - CaptionRoom) : Tall(room, tallest - CaptionRoom);
            bool across = two && acrossHeight >= downHeight;

            Pictures.Columns = across ? 2 : 1;
            Picture1.Margin = new Thickness(0, 0, across ? GapBetweenPictures / 2 : 0, 0);
            Picture2.Margin = across ? new Thickness(GapBetweenPictures / 2, 0, 0, 0) : new Thickness(0, GapBetweenPictures, 0, 0);

            double height = Math.Floor(across ? acrossHeight : downHeight);
            double width = Math.Floor(height * 16 / 9);
            Frame1.Height = height;
            Frame2.Height = height;
            Frame1.Width = width;
            Frame2.Width = width;
        }

        /// <summary>
        /// A divider is being dragged. Time, Event and Point are resized by their right edge. Area,
        /// Panel and the recording stand to the right of what gives way, so they are resized by their
        /// left edge: dragging left makes them wider. Either way the divider stays under the pointer.
        /// </summary>
        /// <summary>A double-click on the title makes a cell fill the view, or go back, as the button at the end of the row does.</summary>
        private void OnTitlePressed(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2 || _viewModel == null || !_viewModel.Cell.CanMaximize) return;
            _viewModel.Cell.Toggle.Execute(null);
            e.Handled = true;
        }

        /// <summary>Enter in a time box takes the time as typed, as leaving the box does.</summary>
        private void OnTimeKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || !(sender is TextBox box)) return;
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            box.SelectAll();
            e.Handled = true;
        }

        /// <summary>Coming into a time box selects what is in it, so typing replaces it.</summary>
        private void OnTimeFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is TextBox box) box.Dispatcher.BeginInvoke(new Action(box.SelectAll));
        }

        private void OnDividerDragged(object sender, DragDeltaEventArgs e)
        {
            if (_viewModel == null || !TryColumn(sender, out EventsColumn column)) return;
            EventsLayoutViewModel layout = _viewModel.Layout;

            // The divider between the list and the recording: Name grows to the right, and the recording
            // gives way, never below its own narrowest.
            if (column == EventsColumn.Name)
            {
                double give = Math.Max(0, RecordingColumn.ActualWidth - RecordingColumn.MinWidth);
                layout.Resize(EventsColumn.Name, layout.Width(EventsColumn.Name) + Math.Min(e.HorizontalChange, give));
                e.Handled = true;
                return;
            }

            bool byLeftEdge = column == EventsColumn.Area || column == EventsColumn.Panel;
            double wider = byLeftEdge ? -e.HorizontalChange : e.HorizontalChange;

            // A divider between two headings: what a column gains, Name loses, so the list keeps its width. Name is never squeezed to nothing.
            double spare = layout.Width(EventsColumn.Name) - NarrowestName;
            wider = Math.Min(wider, Math.Max(0, spare));
            double before = layout.Width(column);
            layout.Resize(column, before + wider);
            double gained = layout.Width(column) - before;
            if (gained != 0) layout.Resize(EventsColumn.Name, layout.Width(EventsColumn.Name) - gained);
            e.Handled = true;
        }

        /// <summary>A divider was double-clicked: its column goes back to the width it was designed with.</summary>
        private void OnDividerReset(object sender, MouseButtonEventArgs e)
        {
            if (_viewModel == null || !TryColumn(sender, out EventsColumn column)) return;
            _viewModel.Layout.Reset(column);
            e.Handled = true;
        }

        private static bool TryColumn(object sender, out EventsColumn column)
        {
            column = default;
            return sender is FrameworkElement divider && divider.Tag is string name && Enum.TryParse(name, out column);
        }

        private void Try(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                // A viewer that cannot be made or cannot reach its camera leaves the pictures empty.
                // The list and everything else on the page keep working.
                Log?.Invoke("The recording could not be " + what + ". " + ex);
                ReleaseVideo();
            }
        }

        private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            // Another section is showing: stop pulling video that nobody is looking at.
            // Coming back, the selected event's recording is shown again.
            if (!IsVisible) OnRecordingCleared(this, EventArgs.Empty);
            else _viewModel?.ShowSelectedRecording();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_scroller != null) _scroller.ScrollChanged -= OnScrolled;
            _scroller = FindScroller();
            if (_scroller != null) _scroller.ScrollChanged += OnScrolled;
            FitList();
        }

        /// <summary>The view the page scrolls in, if it is in one yet.</summary>
        private ScrollViewer? FindScroller()
        {
            DependencyObject? parent = VisualTreeHelper.GetParent(this);
            while (parent != null && !(parent is ScrollViewer)) parent = VisualTreeHelper.GetParent(parent);
            return parent as ScrollViewer;
        }

        /// <summary>Keeps the list within the page's view, which changes with the size of the window.</summary>
        private void FitList()
        {
            if (_scroller == null || _scroller.ViewportHeight <= 0) return;
            double most = Math.Max(MinimumListHeight, _scroller.ViewportHeight - PageMargins - HeadAbove);
            if (Math.Abs(ListColumn.MaxHeight - most) > 0.5) ListColumn.MaxHeight = most;

            // A taller or shorter view lets the pictures be taller or makes them shorter.
            if (Math.Abs(_scroller.ViewportHeight - _placedFor) > 0.5) PlacePictures();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (_scroller != null) _scroller.ScrollChanged -= OnScrolled;
            _scroller = null;
        }

        private void OnScrolled(object sender, ScrollChangedEventArgs e)
        {
            if (_scroller == null) return;
            FitList();
            if (!IsVisible) return;

            // Moved by its margin rather than drawn somewhere else, so a viewer that is a window of its
            // own moves with it. It never goes past the end of the list, which would make the page longer.
            // A recording taller than the screen first scrolls with the page until its timeline is in
            // view, and keeps its place from there.
            double room = Math.Max(0, ListColumn.ActualHeight - Aside.ActualHeight);
            double taller = Math.Max(0, Aside.ActualHeight - _scroller.ViewportHeight);
            double top = Math.Min(room, Math.Max(0, _scroller.VerticalOffset - HeadAbove - taller));
            if (Math.Abs(Aside.Margin.Top - _asideTop - top) > 0.5) Aside.Margin = new Thickness(0, _asideTop + top, 0, 0);
        }

        /// <summary>Saves the list as it is filtered now as a file a spreadsheet opens, where the operator chooses.</summary>
        private void OnExport(object sender, RoutedEventArgs e)
        {
            ExportError.Visibility = Visibility.Collapsed;
            try
            {
                if (!(DataContext is XpIntrusion.Ui.ViewModels.EventsViewModel viewModel) || !viewModel.CanExport) return;

                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Export Activity",
                    FileName = viewModel.CsvFileName,
                    DefaultExt = ".csv",
                    Filter = "Comma-Separated Values (*.csv)|*.csv",
                    OverwritePrompt = true,
                };
                if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

                // With a byte order mark, so a spreadsheet reads names with accents correctly.
                System.IO.File.WriteAllText(dialog.FileName, viewModel.CsvText, new System.Text.UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                ExportError.Text = "The list could not be saved. " + ex.Message;
                ExportError.Visibility = Visibility.Visible;
            }
        }    }
}
