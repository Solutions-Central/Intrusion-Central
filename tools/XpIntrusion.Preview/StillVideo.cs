using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using XpIntrusion.Ui.Video;

namespace XpIntrusion.Preview
{
    /// <summary>
    /// What stands where the video goes when there is no XProtect: two drawn rooms with the moment the
    /// viewer was asked to show, and a drawn bar where XProtect's timeline would be. It is plainly not
    /// video and not a working timeline, and says so. It is for checking where things go on the page.
    /// </summary>
    internal sealed class StillVideo : IVideoHost
    {
        private readonly Grid[] _views = new Grid[2];
        private readonly TextBlock[] _labels = new TextBlock[2];
        private readonly TextBlock[] _times = new TextBlock[2];
        private readonly TextBlock _timelineTime = new TextBlock { Foreground = Brush("#E6EAF0"), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center };
        private readonly FrameworkElement _timeline;
        private DateTimeOffset _at;

        public StillVideo()
        {
            for (int i = 0; i < _views.Length; i++) Build(i);
            _timeline = BuildTimeline();
            Clear();
        }

        public int Pictures => _views.Length;

        public FrameworkElement View(int index) => _views[index];

        public FrameworkElement? Timeline => _timeline;

        public void Show(IReadOnlyList<Guid> cameraIds, DateTimeOffset at) => Seek(at);

        /// <summary>Still pictures have nothing to zoom.</summary>
        public void ResetZoom()
        {
        }

        public void ShowLive(IReadOnlyList<Guid> cameraIds)
        {
            foreach (TextBlock label in _labels) label.Text = "Live · Preview Only";
            foreach (TextBlock text in _times) text.Text = "Now";
            _timelineTime.Text = string.Empty;
        }

        public void Seek(DateTimeOffset at)
        {
            _at = at;
            string time = _at.ToString("h:mm:ss tt", CultureInfo.InvariantCulture);
            foreach (TextBlock label in _labels) label.Text = "Recorded · Preview Only";
            foreach (TextBlock text in _times) text.Text = time;
            _timelineTime.Text = time;
        }

        public void Clear()
        {
            foreach (TextBlock label in _labels) label.Text = "No Recording";
            foreach (TextBlock text in _times) text.Text = string.Empty;
            _timelineTime.Text = string.Empty;
        }

        /// <summary>There is no Smart Client here to open: nothing happens.</summary>
        public void OpenInPlayback(IReadOnlyList<Guid> cameraIds, DateTimeOffset at)
        {
        }

        /// <summary>A clip that stays part way, so the page's saving state can be looked at. Nothing is written.</summary>
        public IClipExport StartExport(XpIntrusion.Core.Recording.ClipRequest request) => new PreviewClip("exporting");

        public void AddToExportList(IReadOnlyList<Guid> cameraIds, DateTimeOffset from, DateTimeOffset to)
        {
        }
        public void Dispose()
        {
        }

        private void Build(int index)
        {
            var view = new Grid { Background = Brush("#0B0E12") };
            var room = new Viewbox { Stretch = Stretch.Fill };
            var canvas = new Canvas { Width = 320, Height = 180 };
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,180 L118,92 H202 L320,180 Z"), Fill = Brush("#131A22") });
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                // The second picture is the same room from the other end, so the two are told apart at a glance.
                Data = Geometry.Parse(index == 0
                    ? "M118,92 V40 H202 V92 M0,26 L118,40 M320,26 L202,40 M44,148 L134,82 M276,148 L186,82"
                    : "M118,92 V40 H202 V92 M0,26 L118,40 M320,26 L202,40 M150,92 V58 H170 V92"),
                Stroke = Brush("#2C3846"),
                StrokeThickness = 1,
            });
            room.Child = canvas;
            view.Children.Add(room);

            _labels[index] = new TextBlock { Foreground = Brush("#E6EAF0"), FontSize = 13, Margin = new Thickness(12, 4, 12, 4) };
            _times[index] = new TextBlock { Foreground = Brush("#9AA6B5"), FontSize = 13, Margin = new Thickness(12, 4, 12, 4) };
            view.Children.Add(Pill(_labels[index], HorizontalAlignment.Left, VerticalAlignment.Top));
            view.Children.Add(Pill(_times[index], HorizontalAlignment.Right, VerticalAlignment.Bottom));
            _views[index] = view;
        }

        /// <summary>A bar the size XProtect's timeline is given, with the moment shown in the middle the way a timeline shows it.</summary>
        private FrameworkElement BuildTimeline()
        {
            var bar = new Grid { Background = Brush("#0B0E12") };
            bar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            bar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var track = new Border { Height = 18, Margin = new Thickness(12, 0, 12, 0), Background = Brush("#1B222B"), VerticalAlignment = VerticalAlignment.Bottom };
            var recorded = new Border { Height = 18, Margin = new Thickness(60, 0, 90, 0), Background = Brush("#2C3846"), VerticalAlignment = VerticalAlignment.Bottom };
            var now = new Border { Width = 2, Height = 30, Background = Brush("#E6EAF0"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
            bar.Children.Add(track);
            bar.Children.Add(recorded);
            bar.Children.Add(now);

            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(_timelineTime);
            words.Children.Add(new TextBlock
            {
                Text = "XProtect's Timeline Goes Here · Preview Only",
                Foreground = Brush("#9AA6B5"),
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetRow(words, 1);
            bar.Children.Add(words);
            return bar;
        }

        private static Border Pill(TextBlock text, HorizontalAlignment across, VerticalAlignment down) => new Border
        {
            Child = text,
            Background = Brush("#0F1318"),
            CornerRadius = new CornerRadius(12),
            HorizontalAlignment = across,
            VerticalAlignment = down,
            Margin = new Thickness(12),
        };

        private static Brush Brush(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
    }
}
