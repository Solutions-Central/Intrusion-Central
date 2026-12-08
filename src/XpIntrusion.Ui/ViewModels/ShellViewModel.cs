using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Ui.ViewModels
{
    public sealed class SectionViewModel : ObservableObject
    {
        private bool _isCurrent;

        public SectionViewModel(string name, Action<string> go)
        {
            Name = name;
            Go = new RelayCommand(() => go(name));
        }

        public string Name { get; }

        public ICommand Go { get; }

        public bool IsCurrent
        {
            get => _isCurrent;
            set => Set(ref _isCurrent, value);
        }
    }

    /// <summary>The frame around every section: section links, the alarm pill, and which section is showing.</summary>
    public sealed class ShellViewModel : ObservableObject
    {
        public const string WorkspaceSection = "Workspace";
        /// <summary>The page of what happened. Operators know it as Activity; the things listed on it are still events.</summary>
        public const string EventsSection = "Activity";
        public const string ReportsSection = "Reports";

        private string _current = WorkspaceSection;
        private int _alarmCount;
        private bool _isDemo;
        private string _noticeText = string.Empty;

        public ShellViewModel()
        {
            Workspace.Cell = Cell;
            Events.Cell = Cell;
            // Three sections since 2026-11-20: Workspace opens first, then Activity and Reports.
            Sections = new System.Collections.ObjectModel.ObservableCollection<SectionViewModel>(new[] { WorkspaceSection, EventsSection, ReportsSection }
                .Select(n => new SectionViewModel(n, Go)));

            // The shared (multi-panel) pages, shown when the Event Server offers shared programming (SetShared).
            Shared.OpenApply = () =>
            {
                if (_current != SharedViewModel.ApplyPage) _beforeApply = _current;
                Go(SharedViewModel.ApplyPage);
            };
            Shared.CloseApply = () => Go(_beforeApply ?? SharedViewModel.PeoplePage);
            OpenSync = new RelayCommand(() => Shared.OpenApply?.Invoke());
            ShowWorkspace = new RelayCommand(() =>
            {
                Programming.Close();
                FindPanels.Close();
                Go(WorkspaceSection);
            });

            // The red pill opens the Workspace on what is in alarm.
            ShowAlarms = new RelayCommand(() =>
            {
                Workspace.ShowAsked(WorkspaceStatusFilter.Alarm, null);
                Programming.Close();
                FindPanels.Close();
                Go(WorkspaceSection);
            });
            Workspace.ActionPicked = Confirm.Ask;
            Workspace.SettingsWanted = row => Settings.Open(row.Key, row.Name, row.Number);

            // A panel's programming and Find Panels take the Workspace's place while open.
            Workspace.ProgrammingWanted = row =>
            {
                string[] parts = row.Key.Split(':');
                if (parts.Length < 2 || !Guid.TryParseExact(parts[1], "N", out Guid panelId)) return;
                FindPanels.Close();
                Programming.SetSiteAreas(_latest.Panels.FirstOrDefault(p => p.Id == panelId)?.Areas
                    .GroupBy(a => a.Number).ToDictionary(g => g.Key, g => g.First().Name));
                Programming.Open(panelId, row.Name);
            };
            Workspace.FindPanelsWanted = () =>
            {
                Programming.Close();
                FindPanels.Open();
            };
            FindPanels.KnownName = id => _latest.Panels.FirstOrDefault(p => p.Id == id)?.Name;
            Programming.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(ProgrammingViewModel.IsOpen)) RaisePages(); };
            FindPanels.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(FindPanelsViewModel.IsOpen)) RaisePages(); };
            Go(WorkspaceSection);
        }

        private SiteSnapshot _latest = SiteSnapshot.Empty;

        /// <summary>A panel's programming tables, in the Workspace in place of the list while open.</summary>
        public ProgrammingViewModel Programming { get; } = new ProgrammingViewModel();

        /// <summary>Find Panels, in the Workspace in place of the list while open.</summary>
        public FindPanelsViewModel FindPanels { get; } = new FindPanelsViewModel();

        /// <summary>
        /// Where panels' programming comes from and goes to, or null where there is none (then panel rows offer
        /// no Programming entry and Find Panels is not offered).
        /// </summary>
        public void SetProgramming(XpIntrusion.Core.Programming.IProgrammingService? service)
        {
            Programming.Service = service;
            FindPanels.Service = service;

            // A panel's programming and Find Panels take the whole page: the tab's, never a cell's.
            Workspace.CanProgram = service != null && _only == null;
            Workspace.CanFindPanels = service?.MayConfigure == true && _only == null;
        }

        /// <summary>The Workspace section shows its list (neither programming nor Find Panels is open).</summary>
        public bool IsWorkspaceList => IsWorkspace && !Programming.IsOpen && !FindPanels.IsOpen;

        public bool IsProgrammingPage => IsWorkspace && Programming.IsOpen;

        public bool IsFindPanelsPage => IsWorkspace && FindPanels.IsOpen && !Programming.IsOpen;

        private void RaisePages()
        {
            Workspace.IsShowing = IsWorkspaceList;
            Raise(nameof(IsWorkspaceList));
            Raise(nameof(IsProgrammingPage));
            Raise(nameof(IsFindPanelsPage));
            Raise(nameof(PageScrollBar));
        }

        public System.Collections.ObjectModel.ObservableCollection<SectionViewModel> Sections { get; }

        private static readonly string[] SharedSections = { SharedViewModel.PeoplePage, SharedViewModel.SchedulesPage, SharedViewModel.ProfilesPage, SharedViewModel.GroupsPage };
        private string? _beforeApply;

        /// <summary>People, Schedules, Access Profiles, Panel Groups and Review and Apply: programming shared across panels.</summary>
        public SharedViewModel Shared { get; } = new SharedViewModel();

        /// <summary>The sync chip in the header: opens Review and Apply (progress and differences).</summary>
        public ICommand OpenSync { get; }

        public bool HasShared => Shared.HasService;

        /// <summary>
        /// Where programming shared across panels comes from and goes to (the Event Server), or null where there is
        /// none: then the People, Schedules, Access Profiles and Panel Groups sections are not offered.
        /// </summary>
        public void SetShared(XpIntrusion.Core.Shared.ISharedProgrammingService? service)
        {
            Shared.Service = service;
            foreach (SectionViewModel old in Sections.Where(s => SharedSections.Contains(s.Name)).ToList()) Sections.Remove(old);
            if (service != null)
            {
                foreach (string name in SharedSections) Sections.Add(new SectionViewModel(name, Go));
            }

            Raise(nameof(HasShared));
            Go(_current);
        }

        /// <summary>One of the shared pages (People, Schedules, Access Profiles, Panel Groups, Review and Apply) is showing.</summary>
        public bool IsSharedPage => HasShared && (SharedSections.Contains(_current) || _current == SharedViewModel.ApplyPage);

        public WorkspaceViewModel Workspace { get; } = new WorkspaceViewModel();

        public EventsViewModel Events { get; } = new EventsViewModel();

        public ReportsViewModel Reports { get; } = new ReportsViewModel();

        /// <summary>The question shown over the whole tab before anything is sent to a panel.</summary>
        public ConfirmViewModel Confirm { get; } = new ConfirmViewModel();

        /// <summary>A thing's settings (its cameras, a point's device type), over the whole tab while open.</summary>
        public SettingsViewModel Settings { get; } = new SettingsViewModel();

        /// <summary>
        /// Where things' settings are kept and which cameras can be chosen. With <paramref name="canConfigure"/>
        /// false, or no source, rows offer no Settings entry.
        /// </summary>
        public void SetSettings(XpIntrusion.Core.Link.ISettingsSource? source, Func<IReadOnlyList<XpIntrusion.Ui.Video.CameraChoice>>? cameras, bool canConfigure)
        {
            Settings.Source = source;
            Settings.Cameras = cameras;
            if (source == null) Settings.Close();
            Workspace.CanConfigure = canConfigure && source != null;
        }

        /// <summary>Says where confirmed actions go, or null when the data source cannot change a panel.</summary>
        public void SetCommands(IPanelCommands? commands)
        {
            Confirm.Commands = commands;
            Workspace.CanAct = commands != null;
        }

        /// <summary>The name in the header: back to the Workspace.</summary>
        public ICommand ShowWorkspace { get; }

        /// <summary>The red pill: the Workspace showing only what is in alarm.</summary>
        public ICommand ShowAlarms { get; }

        public string CurrentSection => _current;

        public bool IsWorkspace => _current == WorkspaceSection;

        /// <summary>
        /// Whether the page as a whole scrolls. The Workspace scrolls inside its own list instead, so the
        /// list knows how much of it is in view and draws only those lines: with hundreds of panels it can
        /// hold tens of thousands.
        /// </summary>
        public System.Windows.Controls.ScrollBarVisibility PageScrollBar =>
            IsWorkspace || IsSharedPage ? System.Windows.Controls.ScrollBarVisibility.Disabled : System.Windows.Controls.ScrollBarVisibility.Auto;

        public bool IsEvents => _current == EventsSection;

        public bool IsReports => _current == ReportsSection;

        public bool HasAlarms => _alarmCount > 0;

        public string AlarmPillText => _alarmCount == 1 ? "1 Alarm" : _alarmCount + " Alarms";

        public bool IsDemo
        {
            get => _isDemo;
            private set => Set(ref _isDemo, value);
        }

        /// <summary>The quiet line beside the name: that the data is made up, or what is wrong with where it comes from.</summary>
        public string NoticeText
        {
            get => _noticeText;
            private set
            {
                if (!Set(ref _noticeText, value)) return;
                Raise(nameof(HasNotice));
                Raise(nameof(ShowsCellNotice));
            }
        }

        public bool HasNotice => _noticeText.Length > 0;

        private string? _only;

        /// <summary>
        /// The one section this shell shows, in a cell of a Smart Client view: the Workspace or Activity, as in the
        /// Intrusion tab but compact, with no header and no way to another section. Null in the tab itself.
        /// </summary>
        public string? OnlySection => _only;

        /// <summary>In a cell of a Smart Client view (see <see cref="ShowOnly"/>).</summary>
        public bool IsCell => _only != null;

        /// <summary>The cell the page is in, when it is in one: its maximize button. Shared by the Workspace and Activity.</summary>
        public CellFrameViewModel Cell { get; } = new CellFrameViewModel();

        /// <summary>The header with the name, the section links and the alarm pill: in the tab only.</summary>
        public bool ShowsHeader => _only == null;

        /// <summary>In a cell, what is wrong with where the data comes from still shows, on one quiet line.</summary>
        public bool ShowsCellNotice => _only != null && HasNotice;

        /// <summary>Shows only this section, compact, from now on: for a cell of a Smart Client view.</summary>
        public void ShowOnly(string section)
        {
            if (section != EventsSection) section = WorkspaceSection;
            _only = section;
            Cell.CanMaximize = true;
            Workspace.CanProgram = false;
            Workspace.CanFindPanels = false;
            Programming.Close();
            FindPanels.Close();
            Workspace.IsCompact = true;
            Events.IsCompact = true;
            Go(section);
            Raise(nameof(OnlySection));
            Raise(nameof(IsCell));
            Raise(nameof(ShowsHeader));
            Raise(nameof(ShowsCellNotice));
        }

        public void Go(string section)
        {
            // A cell shows its one section whatever is asked: the alarm pill, a link, a saved name.
            if (_only != null) section = _only;

            // A name this version does not have (an old saved link, the removed pages) opens the Workspace.
            bool shared = HasShared && (SharedSections.Contains(section) || section == SharedViewModel.ApplyPage);
            if (section != EventsSection && section != ReportsSection && !shared) section = WorkspaceSection;
            _current = section;
            if (shared) Shared.CurrentPage = section;
            foreach (var s in Sections) s.IsCurrent = s.Name == section;
            Reports.IsShowing = section == ReportsSection;

            // The Workspace list is only worked out while it is on screen; it catches up when it is shown.
            Raise(nameof(CurrentSection));
            Raise(nameof(IsWorkspace));
            Raise(nameof(IsEvents));
            Raise(nameof(IsReports));
            Raise(nameof(IsSharedPage));
            Raise(nameof(PageScrollBar));
            RaisePages();
        }

        public void Apply(SiteSnapshot snapshot, DateTimeOffset now)
        {
            _latest = snapshot;
            // Only how many points are in alarm is wanted here: counted, not listed and sorted (SiteSummary.Alarms
            // holds the same points), which matters with tens of thousands of points and many changes a second.
            _alarmCount = snapshot.Panels.Sum(p => p.Areas.Sum(a => a.Points.Count(x => x.Status == PointStatus.Alarm)));
            Raise(nameof(HasAlarms));
            Raise(nameof(AlarmPillText));
            IsDemo = snapshot.IsDemo;
            NoticeText = snapshot.IsDemo ? "Demo Data · No Panel Is Connected Yet" : snapshot.Notice?.Detail ?? string.Empty;
            Workspace.Apply(snapshot, now);
            Shared.SetPanels(snapshot.Panels.Select(p => new KeyValuePair<Guid, string>(p.Id, p.Name)));
            Events.SetPanels(snapshot);
            Reports.SetPanels(snapshot);
            Confirm.Apply(snapshot);
        }

        /// <summary>Takes the history as it now is.</summary>
        public void ApplyEvents(IReadOnlyList<PanelEvent> events, DateTimeOffset now)
        {
            Events.Apply(events, now);
        }

        public void Tick(DateTimeOffset now)
        {
            Reports.Tick(DateTimeOffset.Now);
        }
    }
}
