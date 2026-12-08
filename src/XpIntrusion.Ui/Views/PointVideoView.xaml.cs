using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.Video;
using XpIntrusion.Ui.ViewModels;

namespace XpIntrusion.Ui.Views
{
    /// <summary>
    /// An Intrusion Point Video cell. It knows nothing about XProtect: the plugin hosts it, hands it the site and
    /// the history, says which cameras go with a point and supplies the viewers.
    /// </summary>
    public partial class PointVideoView : UserControl
    {
        private const double Gap = 10;

        /// <summary>A camera's name under its picture, with the gap above it.</summary>
        private const double CaptionRoom = 23;

        private readonly PointVideoViewModel _viewModel = new PointVideoViewModel();
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private ISiteFeed? _feed;
        private IEventFeed? _events;
        private IVideoHost? _video;
        private IReadOnlyList<Guid> _wanted = Array.Empty<Guid>();
        private int _siteWaiting;
        private int _eventsWaiting;

        public PointVideoView()
        {
            InitializeComponent();
            DataContext = _viewModel;
            _viewModel.VideoWanted += OnVideoWanted;
            _viewModel.VideoCleared += (s, e) => ClearVideo();
            _viewModel.PropertyChanged += OnViewModelChanged;
            _timer.Tick += (s, e) => _viewModel.Tick(Clock());

            // Video is pulled only while the cell is on screen; back on screen, what it shows is asked for again.
            IsVisibleChanged += (s, e) =>
            {
                if (!IsVisible) ClearVideo();
                else _viewModel.ShowAgain();
            };
        }

        public PointVideoViewModel ViewModel => _viewModel;

        /// <summary>Replaceable so the preview tool can freeze time.</summary>
        public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

        /// <summary>Makes the viewers for live video, the first time there is something to show. Without it no video is shown.</summary>
        public Func<IVideoHost>? VideoFactory { get; set; }

        /// <summary>Told when video fails. The host writes it to its log.</summary>
        public Action<string>? Log { get; set; }

        /// <summary>Says which cameras go with a point. Without it no point has any.</summary>
        public CameraLookup? CameraLookup
        {
            get => _viewModel.CameraLookup;
            set => _viewModel.CameraLookup = value;
        }

        /// <summary>A camera's name, or null when it cannot be shown: for the camera shown while waiting.</summary>
        public Func<Guid, string?>? CameraName
        {
            get => _viewModel.CameraName;
            set => _viewModel.CameraName = value;
        }

        /// <summary>What the cell shows video for, and for how long.</summary>
        public PointVideoSettings Settings
        {
            get => _viewModel.Settings;
            set => _viewModel.Settings = value;
        }

        /// <summary>Starts watching: only what happens from now on is shown.</summary>
        public void Attach(ISiteFeed feed, IEventFeed? events)
        {
            Detach();
            _viewModel.Start(Clock());
            _feed = feed ?? throw new ArgumentNullException(nameof(feed));
            _feed.Changed += OnSiteChanged;
            _viewModel.SetPanels(_feed.Current);
            _events = events;
            if (_events != null)
            {
                _events.Changed += OnEventsChanged;
                _viewModel.TakeEvents(_events.Events, Clock());
            }

            _timer.Start();
        }

        public void Detach()
        {
            _timer.Stop();
            if (_feed != null) _feed.Changed -= OnSiteChanged;
            if (_events != null) _events.Changed -= OnEventsChanged;
            _feed = null;
            _events = null;
            ReleaseVideo();
        }

        /// <summary>Lets go of the viewers and their camera connections.</summary>
        public void ReleaseVideo()
        {
            VideoSlot1.Content = null;
            VideoSlot2.Content = null;
            _video?.Dispose();
            _video = null;
        }

        // Both may be raised on any thread, many times a second. The cell takes the newest on its own thread, once.
        private void OnSiteChanged(object? sender, SiteSnapshot snapshot)
        {
            if (Interlocked.Exchange(ref _siteWaiting, 1) == 1) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref _siteWaiting, 0);
                if (_feed != null) _viewModel.SetPanels(_feed.Current);
            }));
        }

        private void OnEventsChanged(object? sender, EventArgs e)
        {
            if (Interlocked.Exchange(ref _eventsWaiting, 1) == 1) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref _eventsWaiting, 0);
                if (_events != null) _viewModel.TakeEvents(_events.Events, Clock());
            }));
        }

        private void OnVideoWanted(IReadOnlyList<Guid> cameras, bool fresh)
        {
            _wanted = cameras;
            if (!IsVisible && IsLoaded) return;
            try
            {
                if (_video == null && VideoFactory != null)
                {
                    _video = VideoFactory();
                    VideoSlot1.Content = _video.View(0);
                    if (_video.Pictures > 1) VideoSlot2.Content = _video.View(1);
                }

                // Something new on screen starts unzoomed, even on the same camera.
                if (fresh) _video?.ResetZoom();
                _video?.ShowLive(cameras);
            }
            catch (Exception ex)
            {
                // A viewer that cannot be made or cannot reach its camera leaves the pictures empty; the cell keeps working.
                Log?.Invoke("Point Video could not show live video. " + ex);
                ReleaseVideo();
            }

            PlacePictures();
        }

        private void ClearVideo()
        {
            try
            {
                _video?.Clear();
            }
            catch (Exception ex)
            {
                Log?.Invoke("Point Video could not let go of its video. " + ex);
                ReleaseVideo();
            }
        }

        private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PointVideoViewModel.HasTwoCameras)) PlacePictures();
        }

        private void OnRoomSized(object sender, SizeChangedEventArgs e) => PlacePictures();

        /// <summary>
        /// Sizes the pictures to the room there is, each in the shape of a wide-screen camera picture. Two stand side
        /// by side or one above the other, whichever shows them bigger.
        /// </summary>
        private void PlacePictures()
        {
            double width = Room.ActualWidth, height = Room.ActualHeight;
            if (width <= 0 || height <= 0) return;

            bool two = _viewModel.HasTwoCameras;
            double Fit(double w, double h) => Math.Max(0, Math.Min(w, h * 16 / 9));
            double acrossWidth = two ? Fit((width - Gap) / 2, height - CaptionRoom) : Fit(width, height - CaptionRoom);
            double downWidth = two ? Fit(width, (height - Gap) / 2 - CaptionRoom) : 0;
            bool across = !two || acrossWidth >= downWidth;
            double each = Math.Floor(across ? acrossWidth : downWidth);

            Pictures.Orientation = across ? Orientation.Horizontal : Orientation.Vertical;
            Picture2.Margin = two ? (across ? new Thickness(Gap, 0, 0, 0) : new Thickness(0, Gap, 0, 0)) : new Thickness(0);
            Frame1.Width = each;
            Frame2.Width = each;
            Frame1.Height = Math.Floor(each * 9 / 16);
            Frame2.Height = Math.Floor(each * 9 / 16);
        }
    }
}
