using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Threading;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.Video;
using XpIntrusion.Ui.ViewModels;

namespace XpIntrusion.Ui.Views
{
    /// <summary>
    /// The whole Intrusion tab: header plus the current section. It knows nothing about XProtect;
    /// the plugin hosts it and hands it a feed.
    /// </summary>
    public partial class IntrusionShell : UserControl
    {
        private readonly ShellViewModel _viewModel = new ShellViewModel();
        private const string EventsPageName = "Events";
        private const string WorkspacePageName = "Workspace";

        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _layoutTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private LayoutFile? _layoutFile;
        private ISiteFeed? _feed;
        private IEventFeed? _events;
        private int _ticks;

        // With hundreds of panels, changes arrive many times a second. The screens take the newest site and
        // history at most four times a second (see UpdateGate); what arrives in between is folded in.
        private static readonly TimeSpan UpdateGap = TimeSpan.FromMilliseconds(250);
        private readonly UpdateGate _siteGate;
        private readonly UpdateGate _eventsGate;
        private SiteSnapshot? _latestSite;

        /// <summary>When the oldest update not yet on screen arrived, as <see cref="System.Diagnostics.Stopwatch"/> counts; zero when none is waiting.</summary>
        private long _siteArrived;

        /// <summary>How long updates wait for the screen, for the log: long waits mean the Smart Client was busy.</summary>
        private readonly DelayTally _screenTiming = new DelayTally("Timing: updates waiting for the screen", 750);

        private Action<string>? _log;

        public IntrusionShell()
        {
            InitializeComponent();
            DataContext = _viewModel;
            _siteGate = new UpdateGate(Dispatcher, UpdateGap, () =>
            {
                SiteSnapshot? site = Interlocked.Exchange(ref _latestSite, null);
                long arrived = Interlocked.Exchange(ref _siteArrived, 0);
                if (site != null) _viewModel.Apply(site, Clock());
                if (site != null && arrived != 0) TimeScreen(arrived);
            });
            _eventsGate = new UpdateGate(Dispatcher, UpdateGap, () =>
            {
                if (_events == null) return;
                _viewModel.ApplyEvents(_events.Events, Clock());

                // A history that comes from the Event Server arrives newest first and then page by page.
                _viewModel.Events.OlderNote = (_events as RemoteEventFeed)?.Note ?? string.Empty;
            });
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) =>
            {
                _viewModel.Tick(Clock());

                // "Last Hour" and "Today" move with the clock even when nothing new happens.
                if (++_ticks % 60 == 0 && _events != null) _viewModel.ApplyEvents(_events.Events, Clock());
            };

            // A divider is dragged through many widths on its way. Only where it comes to rest is saved.
            EventHandler widthChanged = (s, e) =>
            {
                _layoutTimer.Stop();
                _layoutTimer.Start();
            };
            _viewModel.Events.Layout.Changed += widthChanged;
            _viewModel.Workspace.Layout.Changed += widthChanged;
            _layoutTimer.Tick += (s, e) => SaveLayout();

            // A shared person's new passcode: the boxes tell the dialog what is typed; nothing is ever put back in them.
            PasscodeFirst.PasswordChanged += (s, e) => _viewModel.Shared.Passcode.First = PasscodeFirst.Password;
            PasscodeSecond.PasswordChanged += (s, e) => _viewModel.Shared.Passcode.Second = PasscodeSecond.Password;
            _viewModel.Shared.Passcode.ClearBoxes = () =>
            {
                PasscodeFirst.Clear();
                PasscodeSecond.Clear();
            };
            _viewModel.Shared.Passcode.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(PasscodeDialogViewModel.IsOpen) && _viewModel.Shared.Passcode.IsOpen)
                {
                    Dispatcher.BeginInvoke(new Action(() => PasscodeFirst.Focus()), DispatcherPriority.Input);
                }
            };

            // When the question opens, the keyboard starts on Cancel, so Enter or Space cannot send by accident.
            _viewModel.Confirm.PropertyChanged += (s, e) =>
            {
                if (_viewModel.Confirm.IsOpen && !ConfirmCancel.IsKeyboardFocusWithin && _viewModel.Confirm.IsIdle && !_viewModel.Confirm.HasError)
                {
                    Dispatcher.BeginInvoke(new Action(() => ConfirmCancel.Focus()), DispatcherPriority.Input);
                }
            };
        }

        /// <summary>Replaceable so the preview tool and tests can freeze time.</summary>
        public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

        public ShellViewModel ViewModel => _viewModel;

        /// <summary>
        /// Shows only the Workspace or Activity, compact, with no header: for a cell of a Smart Client view.
        /// Column widths changed in it are kept for that page alone.
        /// </summary>
        public void ShowOnly(string section) => _viewModel.ShowOnly(section);

        /// <summary>
        /// Makes the viewer for the recordings on the Activity page, made the first time the page has
        /// something to show. Without it no video is shown.
        /// </summary>
        public Func<IVideoHost>? VideoFactory
        {
            get => EventsPage.VideoFactory;
            set => EventsPage.VideoFactory = value;
        }

        /// <summary>Told when a page fails at something it can carry on without, such as showing video. The host writes it to its log.</summary>
        public Action<string>? Log
        {
            get => EventsPage.Log;
            set
            {
                _log = value;
                EventsPage.Log = value;
                ReportsPage.Log = value;
            }
        }

        /// <summary>
        /// Where things' settings are kept (their cameras, a point's device type), the cameras the operator
        /// can choose from, and whether this operator may change settings. Without a source, or when the
        /// operator may not, rows offer no Settings entry.
        /// </summary>
        public void SetSettings(ISettingsSource? source, Func<IReadOnlyList<CameraChoice>>? cameras, bool canConfigure) =>
            _viewModel.SetSettings(source, cameras, canConfigure);

        /// <summary>
        /// Where panels' programming is read from and sent to (the Event Server), or null where there is none:
        /// then panel rows offer no Programming entry and Find Panels is not offered.
        /// </summary>
        public void SetProgramming(XpIntrusion.Core.Programming.IProgrammingService? service) => _viewModel.SetProgramming(service);

        /// <summary>
        /// Where programming shared across panels (people, access profiles, panel groups, schedules, holidays) is
        /// read from and saved to (the Event Server), or null where there is none: then the People, Schedules,
        /// Access Profiles and Panel Groups sections are not offered. Call on the screen's thread.
        /// </summary>
        public void SetShared(XpIntrusion.Core.Shared.ISharedProgrammingService? service) => _viewModel.SetShared(service);

        /// <summary>Says which cameras go with a point, its area or its panel. Without it there are none.</summary>
        public CameraLookup? CameraLookup
        {
            get => _viewModel.Events.CameraLookup;
            set
            {
                _viewModel.Events.CameraLookup = value;
                _viewModel.Workspace.CameraLookup = value;
            }
        }

        /// <summary>
        /// Where the operator's own column widths are kept between sessions. Setting it takes what was
        /// saved. Without it the pages open as designed and a change lasts until the client is closed.
        /// </summary>
        public LayoutFile? LayoutFile
        {
            get => _layoutFile;
            set
            {
                _layoutFile = value;
                string? events = value?.Read(EventsPageName);
                if (events != null) _viewModel.Events.Layout.Text = events;
                string? workspace = value?.Read(WorkspacePageName);
                if (workspace != null) _viewModel.Workspace.Layout.Text = workspace;
            }
        }

        /// <param name="events">The history for the Activity page, or null where there is none to show.</param>
        /// <param name="reports">Where reports are worked out, or null where there is nowhere to ask.</param>
        /// <param name="search">Finds events by date and time, as far back as they are kept. Without it a custom range searches the week held here.</param>
        public void Attach(ISiteFeed feed, IEventFeed? events = null, IReportSource? reports = null, IEventSearch? search = null)
        {
            if (feed is null) throw new ArgumentNullException(nameof(feed));
            Detach();
            _feed = feed;
            _feed.Changed += OnFeedChanged;

            // A feed that can also change a panel says so by offering commands. Others only show status.
            _viewModel.SetCommands(feed as IPanelCommands);
            _viewModel.Apply(_feed.Current, Clock());

            _events = events;
            if (_events != null)
            {
                _events.Changed += OnEventsChanged;
                _viewModel.ApplyEvents(_events.Events, Clock());
                _viewModel.Events.OlderNote = (_events as RemoteEventFeed)?.Note ?? string.Empty;
            }

            _viewModel.Reports.Source = reports;
            _viewModel.Events.Search = search;

            // The Event Server's history is searched for every range; a client holds only the latest events.
            _viewModel.Events.SearchesHistory = search is RemoteEventSearch;
            _timer.Start();
        }

        public void Detach()
        {
            _timer.Stop();
            _viewModel.SetCommands(null);
            _viewModel.Reports.Source = null;
            _viewModel.Events.Search = null;
            if (_feed != null)
            {
                _feed.Changed -= OnFeedChanged;
                _feed = null;
            }

            if (_events != null)
            {
                _events.Changed -= OnEventsChanged;
                _events = null;
            }

            _siteGate.Cancel();
            _eventsGate.Cancel();
            _latestSite = null;

            EventsPage.ReleaseVideo();

            // A width changed in the last moment before closing is still kept.
            if (_layoutTimer.IsEnabled) SaveLayout();
        }

        private void SaveLayout()
        {
            _layoutTimer.Stop();

            // A cell keeps only its own page's widths, so it never writes back another page's older ones over
            // what was changed in the tab or another cell meanwhile.
            string? only = _viewModel.OnlySection;
            if (only == null || only == ShellViewModel.EventsSection) _layoutFile?.Write(EventsPageName, _viewModel.Events.Layout.Text);
            if (only == null || only == ShellViewModel.WorkspaceSection) _layoutFile?.Write(WorkspacePageName, _viewModel.Workspace.Layout.Text);
        }

        // Read on the screen's own thread, so a burst of events draws once with the latest list.
        private void OnEventsChanged(object? sender, EventArgs e) => _eventsGate.Signal();

        private void OnFeedChanged(object? sender, SiteSnapshot snapshot)
        {
            // The feed may call from any thread; the screens are only touched on their own, with the newest site.
            Interlocked.CompareExchange(ref _siteArrived, System.Diagnostics.Stopwatch.GetTimestamp(), 0);
            Interlocked.Exchange(ref _latestSite, snapshot);
            _siteGate.Signal();
        }

        /// <summary>Logs how long an update waited from arriving to being on screen, including the gate's own quarter second.</summary>
        private void TimeScreen(long arrived)
        {
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - arrived) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            Action<string>? log = _log;
            foreach (string line in _screenTiming.Add(ms)) log?.Invoke(line);
        }
    }
}
