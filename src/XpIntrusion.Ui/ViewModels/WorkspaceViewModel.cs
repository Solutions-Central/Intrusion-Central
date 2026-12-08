using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.Video;

namespace XpIntrusion.Ui.ViewModels
{
    public sealed class WorkspaceRowViewModel : ObservableObject
    {
        private static readonly Brush Clear = Frozen("#00000000");
        private static readonly Brush GroundBrush = Frozen("#0F1318");
        private static readonly Brush BorderBrushColor = Frozen("#333D4A");
        private static readonly Brush TextBrush = Frozen("#E6EAF0");
        private static readonly Brush SecondaryBrush = Frozen("#9AA6B5");

        /// <summary>The menu entry that opens a thing's settings: its cameras and, for a point, its device type.</summary>
        public const string SettingsLabel = "Settings…";

        /// <summary>The menu entry of a panel row that opens the panel's programming tables.</summary>
        public const string ProgrammingLabel = "Programming…";

        private readonly Action<RowAction> _pick;
        private readonly Action<WorkspaceRowViewModel>? _settings;
        private readonly Action<WorkspaceRowViewModel>? _programming;
        private bool _configurable;
        private WorkspaceRow _row;
        private Func<IReadOnlyList<RowAction>> _actionsSource;
        private IReadOnlyList<RowAction>? _actions;
        private IReadOnlyList<string>? _actionLabels;
        private string _lastChangeText = string.Empty;

        /// <param name="settings">Opens the settings of this row's thing. Null when the operator may not change settings: the menu then has no Settings entry.</param>
        /// <param name="actions">
        /// Works out what can be done from the row. Asked only when the row is drawn or its menu is used:
        /// with hundreds of panels most rows are never on screen, and working out every row's menu on every
        /// change would take more time than everything else together.
        /// </param>
        /// <param name="programming">Opens the panel's programming. Null where programming cannot be shown: panel rows then have no Programming entry.</param>
        public WorkspaceRowViewModel(WorkspaceRow row, Func<IReadOnlyList<RowAction>> actions, DateTimeOffset now, ColumnsViewModel layout, Action<WorkspaceRowViewModel> toggle, Action<RowAction> pick,
            Action<WorkspaceRowViewModel>? settings = null, Action<WorkspaceRowViewModel>? programming = null)
        {
            _row = row;
            Layout = layout;
            _actionsSource = actions;
            _settings = settings;
            _programming = row.Kind == WorkspaceRowKind.Panel ? programming : null;
            _configurable = settings != null && ThingSettings.KindOf(row.Key) != null;
            _pick = pick;
            Toggle = new RelayCommand(() => toggle(this));
            _lastChangeText = Format(row.LastChange, now);
        }

        public ICommand Toggle { get; }

        /// <summary>The column widths, shared with the heading and every other row.</summary>
        public ColumnsViewModel Layout { get; }

        /// <summary>The entries of this row's Actions menu. Empty when nothing can be done from here.</summary>
        public IReadOnlyList<string> ActionLabels
        {
            get
            {
                if (_actionLabels == null)
                {
                    _actions = _actionsSource();
                    _actionLabels = Labels(_actions);
                }

                return _actionLabels;
            }
        }

        public bool HasActions => ActionLabels.Count > 0;

        public string ActionsTitle =>
            _row.Kind == WorkspaceRowKind.Panel ? "Panel Actions"
            : _row.Kind == WorkspaceRowKind.Area ? "Area Actions"
            : _row.Kind == WorkspaceRowKind.Door ? "Door Actions"
            : _row.Kind == WorkspaceRowKind.Output ? "Output Actions"
            : _row.Kind == WorkspaceRowKind.Device ? "Device Actions"
            : "Point Actions";

        /// <summary>A point, a door, an output or a device: the innermost rows, of which there are many.</summary>
        private bool IsLeaf => _row.Kind == WorkspaceRowKind.Point || _row.Kind == WorkspaceRowKind.Door || _row.Kind == WorkspaceRowKind.Output
            || _row.Kind == WorkspaceRowKind.Device;

        // The innermost rows are many, so their menus stay in the background until pointed at.
        public Brush ActionsBackground => IsLeaf ? Clear : GroundBrush;

        public Brush ActionsBorder => IsLeaf ? Clear : BorderBrushColor;

        public Brush ActionsForeground => IsLeaf ? SecondaryBrush : TextBrush;

        /// <summary>The menu: what can be done to the panel, then, for an administrator, the thing's settings last.</summary>
        private IReadOnlyList<string> Labels(IReadOnlyList<RowAction> actions)
        {
            var labels = actions.Select(a => a.Label).ToList();
            if (_programming != null) labels.Add(ProgrammingLabel);
            if (_configurable) labels.Add(SettingsLabel);
            return labels;
        }

        /// <summary>Called when an entry is chosen from the menu. Opens the confirmation; nothing is sent yet.</summary>
        public void Pick(string label)
        {
            if (label == SettingsLabel && _configurable)
            {
                _settings?.Invoke(this);
                return;
            }

            if (label == ProgrammingLabel && _programming != null)
            {
                _programming(this);
                return;
            }

            if (_actions == null) _ = ActionLabels;
            RowAction? action = _actions!.FirstOrDefault(a => a.Label == label);
            if (action != null) _pick(action);
        }

        public string Key => _row.Key;

        public bool CanExpand => _row.CanExpand;

        public bool IsExpanded => _row.IsExpanded;

        /// <summary>The arrow points right when closed and down when open.</summary>
        public double ChevronAngle => _row.IsExpanded ? 90 : 0;

        public string Number => _row.Number;

        public string Name => _row.Name;

        /// <summary>The small picture beside the name: what kind of device a point is, or that it is a door or an output. Null where there is none.</summary>
        public Geometry? Icon => DeviceIcons.For(_row.Icon);

        public bool HasIcon => _row.Icon != ItemIcon.None;

        public string Detail => _row.Detail;

        public string StatusText => _row.StatusText;

        public Brush PillBackground => StatusPills.Background(_row.Tone);

        public Brush PillForeground => StatusPills.Foreground(_row.Tone);

        public string LastChangeText => _lastChangeText;

        // Panels, areas and points step in and get lighter, so the list reads as an outline.
        public Thickness Indent => new Thickness(8 + 18 * Level, 0, 0, 0);

        public double RowHeight => _row.Kind == WorkspaceRowKind.Panel ? 60 : 52;

        public double NameSize => _row.Kind == WorkspaceRowKind.Panel ? 17 : 16;

        public FontWeight NameWeight => IsLeaf ? FontWeights.Normal : FontWeights.Medium;

        public string AccessibleName => _row.Name + ", " + _row.StatusText;

        // A panel's doors and outputs are listed under a heading that stands beside its areas.
        private int Level => _row.Kind == WorkspaceRowKind.Panel ? 0 : _row.Kind == WorkspaceRowKind.Area || _row.Kind == WorkspaceRowKind.Group ? 1 : 2;

        /// <summary>Takes new values for the same row, so the list does not jump when only a status changed.</summary>
        public void Update(WorkspaceRow row, Func<IReadOnlyList<RowAction>> actions, DateTimeOffset now)
        {
            // Always keep the newest actions, so what is sent matches what is on screen. The menu itself
            // is only replaced when its entries differ, so an open menu is not disturbed by a refresh. A row
            // whose menu has never been asked for (it has not been on screen) works it out when it is.
            _actionsSource = actions;
            bool sameMenu = true;
            if (_actionLabels != null)
            {
                _actions = actions();
                IReadOnlyList<string> labels = Labels(_actions);
                sameMenu = labels.SequenceEqual(_actionLabels);
                if (!sameMenu) _actionLabels = labels;
            }

            if (!Equals(row, _row) || !sameMenu)
            {
                _row = row;
                Raise(string.Empty);
            }

            string text = Format(row.LastChange, now);
            if (text != _lastChangeText)
            {
                _lastChangeText = text;
                Raise(nameof(LastChangeText));
            }
        }

        private static string Format(DateTimeOffset? at, DateTimeOffset now)
        {
            if (at == null) return string.Empty;
            DateTimeOffset local = at.Value.ToOffset(now.Offset);
            return local.Date == now.Date
                ? local.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                : local.ToString("MMM d · HH:mm", CultureInfo.InvariantCulture);
        }

        private static Brush Frozen(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>
    /// The card shown while the pointer rests on a row's name: everything known about that row. It is
    /// filled when it opens and kept current while it is open.
    /// </summary>
    public sealed class WorkspaceDetailViewModel : ObservableObject
    {
        private string _title = string.Empty;
        private bool _isOpen;

        public string Title
        {
            get => _title;
            private set => Set(ref _title, value);
        }

        public ObservableCollection<DetailLine> Lines { get; } = new ObservableCollection<DetailLine>();

        public bool IsOpen
        {
            get => _isOpen;
            private set => Set(ref _isOpen, value);
        }

        /// <summary>The row the card is about, or null while it is closed.</summary>
        public string? RowKey { get; private set; }

        internal void Show(string rowKey, DetailCard card)
        {
            RowKey = rowKey;
            Title = card.Title;
            if (!card.Lines.SequenceEqual(Lines))
            {
                Lines.Clear();
                foreach (DetailLine line in card.Lines) Lines.Add(line);
            }

            IsOpen = true;
        }

        internal void Close()
        {
            RowKey = null;
            IsOpen = false;
        }
    }

    /// <summary>The Workspace section: every panel in one list, Panel then Area then Point, with two filters.</summary>
    public sealed class WorkspaceViewModel : ObservableObject
    {
        /// <summary>The columns an operator can put away, with the words each is called by. Name is always shown.</summary>
        private static readonly KeyValuePair<string, string>[] Hideable =
        {
            new KeyValuePair<string, string>("Point", "Point"),
            new KeyValuePair<string, string>("Status", "Status"),
            new KeyValuePair<string, string>("LastChange", "Last Change"),
        };

        private const string AllPanels = "All Panels";

        private static readonly WorkspaceStatusFilter[] Filters =
        {
            WorkspaceStatusFilter.All, WorkspaceStatusFilter.NeedsAttention, WorkspaceStatusFilter.Alarm,
            WorkspaceStatusFilter.Faulted, WorkspaceStatusFilter.Trouble, WorkspaceStatusFilter.Bypassed,
        };

        private readonly Dictionary<string, bool> _expanded = new Dictionary<string, bool>();
        private SiteSnapshot _snapshot = SiteSnapshot.Empty;
        private DateTimeOffset _now = DateTimeOffset.Now;
        private List<Guid> _panelIds = new List<Guid>();
        private Guid? _panelId;
        private int _statusIndex;
        private bool _canAct;
        private string _summary = string.Empty;

        /// <summary>The lines shown. Brought in step in place (see <see cref="RowCollection{T}"/>), so the list keeps its place.</summary>
        public RowCollection<WorkspaceRowViewModel> Rows { get; } = new RowCollection<WorkspaceRowViewModel>();

        private bool _isShowing = true;
        private bool _stale;

        /// <summary>
        /// Whether the Workspace is the page on screen. While it is not, the site is only taken in: the list
        /// is worked out again when the page is shown, not on every change in between.
        /// </summary>
        public bool IsShowing
        {
            get => _isShowing;
            set
            {
                if (_isShowing == value) return;
                _isShowing = value;
                if (value && _stale) Rebuild();
            }
        }

        /// <summary>
        /// Shown in a cell of a Smart Client view rather than filling the Intrusion tab: a smaller title,
        /// tighter margins, and no hint line under the list, so the list has the room.
        /// </summary>
        public bool IsCompact
        {
            get => _isCompact;
            set => Set(ref _isCompact, value);
        }

        private bool _isCompact;

        /// <summary>The cell the page is in, for its maximize button. One that cannot maximize shows no button (the tab).</summary>
        public CellFrameViewModel Cell { get; set; } = new CellFrameViewModel();

        /// <summary>How wide the Point, Status and Last Change columns are. The operator can change them; Name takes the rest.</summary>
        public ColumnsViewModel Layout { get; } = new ColumnsViewModel(new ColumnLayout(
            new ColumnLayout.Column("Point", 64, 44, 200),
            new ColumnLayout.Column("Status", 150, 90, 320),
            new ColumnLayout.Column("LastChange", 130, 80, 320)));

        public ObservableCollection<string> PanelChoices { get; } = new ObservableCollection<string> { AllPanels };

        public IReadOnlyList<string> StatusChoices { get; } = new[] { "All Statuses", "Needs Attention", "Alarm", "Faulted", "Trouble", "Bypassed" };

        public WorkspaceViewModel()
        {
            // A saved arrangement can hide columns too, so the menu follows the layout, not only the clicks.
            Layout.Shown.PropertyChanged += (s, e) => RaiseColumns();
        }

        /// <summary>The entries of the Columns menu: each column that can be put away, offered as what choosing it would do.</summary>
        public IReadOnlyList<string> ColumnChoices =>
            Hideable.Select(c => (Layout.IsShown(c.Key) ? "Hide " : "Show ") + c.Value).ToList();

        /// <summary>An entry of the Columns menu was chosen: that column is shown if it was hidden and hidden if it was shown.</summary>
        public void PickColumn(string? label)
        {
            foreach (KeyValuePair<string, string> column in Hideable)
            {
                if (label != "Hide " + column.Value && label != "Show " + column.Value) continue;
                Layout.Show(column.Key, !Layout.IsShown(column.Key));
                return;
            }
        }

        // Where the marks that resize Status and Last Change stand. Each is at the left edge of its own
        // column, which is the right edge of the column before it; when that one is hidden, the mark
        // moves to the end of Name, so the column can still be resized.
        public Visibility PointDivider => Layout.Shown["Point"];

        public Visibility StatusDivider => Layout.Shown["Status"];

        public Visibility LastChangeDivider => Layout.IsDrawn("LastChange") && Layout.IsDrawn("Status") ? Visibility.Visible : Visibility.Collapsed;

        public Visibility LastChangeDividerAtName => Layout.IsDrawn("LastChange") && !Layout.IsDrawn("Status") ? Visibility.Visible : Visibility.Collapsed;

        private void RaiseColumns()
        {
            Raise(nameof(ColumnChoices));
            Raise(nameof(PointDivider));
            Raise(nameof(StatusDivider));
            Raise(nameof(LastChangeDivider));
            Raise(nameof(LastChangeDividerAtName));
        }

        /// <summary>The card for the row whose name the pointer is resting on.</summary>
        public WorkspaceDetailViewModel Detail { get; } = new WorkspaceDetailViewModel();

        /// <summary>Says which cameras go with a point, its area, its panel, a door or an output, for the card. Without it the card says nothing about cameras.</summary>
        public CameraLookup? CameraLookup { get; set; }

        /// <summary>Opens the card for a row. Nothing happens for a row that has gone.</summary>
        public void ShowDetail(string? rowKey)
        {
            DetailCard? card = rowKey == null ? null : WorkspaceDetail.For(_snapshot, rowKey, _now, CamerasFor(WorkspaceDetail.Subject(rowKey)));
            if (card == null) Detail.Close();
            else Detail.Show(rowKey!, card);
        }

        public void HideDetail() => Detail.Close();

        /// <summary>How many cameras go with what a row stands for, or null when that cannot be found out.</summary>
        private int? CamerasFor(RowSubject? subject)
        {
            CameraLookup? lookup = CameraLookup;
            if (subject == null || lookup == null) return null;
            try
            {
                switch (subject.Kind)
                {
                    case WorkspaceRowKind.Panel: return lookup(subject.PanelId, 0, 0).Count;
                    case WorkspaceRowKind.Area: return lookup(subject.PanelId, subject.AreaNumber, 0).Count;
                    case WorkspaceRowKind.Point: return lookup(subject.PanelId, subject.AreaNumber, subject.Number).Count;
                    case WorkspaceRowKind.Door: return lookup(subject.PanelId, 0, subject.Number, CameraSubject.Door).Count;
                    case WorkspaceRowKind.Output: return lookup(subject.PanelId, 0, subject.Number, CameraSubject.Output).Count;
                    case WorkspaceRowKind.Device: return lookup(subject.PanelId, 0, subject.Number, CameraSubject.Device).Count;
                    default: return null;
                }
            }
            catch (Exception)
            {
                // Not being able to find the cameras leaves that line off the card.
                return null;
            }
        }

        public string Summary
        {
            get => _summary;
            private set => Set(ref _summary, value);
        }

        public bool IsEmpty => Rows.Count == 0;

        /// <summary>What the empty list says: there are no panels at all, or the filters hide them all.</summary>
        public string EmptyText => _snapshot.Panels.Count == 0 ? _snapshot.Notice?.Title ?? "No Panels Yet" : "Nothing Matches These Filters";

        /// <summary>Called with the action an operator picked from a row's menu. Set by the shell, which asks for confirmation.</summary>
        public Action<RowAction>? ActionPicked { get; set; }

        /// <summary>Called with the row whose Settings entry was chosen. Set by the shell, which opens the settings.</summary>
        public Action<WorkspaceRowViewModel>? SettingsWanted { get; set; }

        private bool _canConfigure;

        /// <summary>Whether the operator may change things' settings (cameras, device types). When true, rows offer Settings last in their menus.</summary>
        public bool CanConfigure
        {
            get => _canConfigure;
            set
            {
                if (!Set(ref _canConfigure, value)) return;

                // The menus are made with the rows, so the rows are made again.
                Rows.Clear();
                _byPanel.Clear();
                Rebuild();
            }
        }

        /// <summary>Called with the panel row whose Programming entry was chosen. Set by the shell, which opens the programming tables.</summary>
        public Action<WorkspaceRowViewModel>? ProgrammingWanted { get; set; }

        private bool _canProgram;

        /// <summary>Whether panels' programming can be shown (an Event Server that serves it). When true, panel rows offer Programming in their menus.</summary>
        public bool CanProgram
        {
            get => _canProgram;
            set
            {
                if (!Set(ref _canProgram, value)) return;
                Rows.Clear();
                _byPanel.Clear();
                Rebuild();
            }
        }

        /// <summary>Called when Find Panels is chosen. Set by the shell.</summary>
        public Action? FindPanelsWanted { get; set; }

        /// <summary>The "Find Panels…" link under the title.</summary>
        public ICommand FindPanels => _findPanels ??= new RelayCommand(() => FindPanelsWanted?.Invoke());

        private ICommand? _findPanels;

        /// <summary>Whether the operator may look for panels on the network (Configure).</summary>
        public bool CanFindPanels
        {
            get => _canFindPanels;
            set => Set(ref _canFindPanels, value);
        }

        private bool _canFindPanels;

        /// <summary>Whether the current data source can change a panel. When false, rows offer no actions.</summary>
        public bool CanAct
        {
            get => _canAct;
            set
            {
                if (!Set(ref _canAct, value)) return;
                Rebuild();
            }
        }

        public int SelectedPanelIndex
        {
            get => _panelId == null ? 0 : Math.Max(0, _panelIds.IndexOf(_panelId.Value) + 1);
            set
            {
                Guid? chosen = value <= 0 || value > _panelIds.Count ? (Guid?)null : _panelIds[value - 1];
                if (chosen == _panelId) return;
                _panelId = chosen;
                Raise();
                Rebuild();
            }
        }

        public int SelectedStatusIndex
        {
            get => _statusIndex;
            set
            {
                int index = value < 0 || value >= Filters.Length ? 0 : value;
                if (!Set(ref _statusIndex, index)) return;
                Rebuild();
            }
        }

        /// <summary>Sets the filters as the Ask bar worked them out: a status, and one panel or all of them.</summary>
        public void ShowAsked(WorkspaceStatusFilter status, Guid? panelId)
        {
            int index = Array.IndexOf(Filters, status);
            _statusIndex = index < 0 ? 0 : index;
            _panelId = panelId != null && _panelIds.Contains(panelId.Value) ? panelId : null;
            Raise(nameof(SelectedStatusIndex));
            Raise(nameof(SelectedPanelIndex));
            Rebuild();
        }

        public void Apply(SiteSnapshot snapshot, DateTimeOffset now)
        {
            _snapshot = snapshot;
            _now = now;

            // Keep the panel list in step with the site without disturbing the current choice.
            var ids = snapshot.Panels.Select(p => p.Id).ToList();
            var names = new[] { AllPanels }.Concat(snapshot.Panels.Select(p => p.Name)).ToList();
            if (!names.SequenceEqual(PanelChoices))
            {
                _panelIds = ids;
                if (_panelId != null && !ids.Contains(_panelId.Value)) _panelId = null;

                // Changed in place, never cleared: "All Panels" stays first throughout, so the drop-down always has a
                // selection to show. Clearing it left the box blank in the Smart Client.
                for (int i = 1; i < names.Count; i++)
                {
                    if (i >= PanelChoices.Count) PanelChoices.Add(names[i]);
                    else if (PanelChoices[i] != names[i]) PanelChoices[i] = names[i];
                }

                while (PanelChoices.Count > names.Count) PanelChoices.RemoveAt(PanelChoices.Count - 1);
                Raise(nameof(SelectedPanelIndex));
            }
            else
            {
                _panelIds = ids;
            }

            Rebuild();
        }

        private void Toggle(WorkspaceRowViewModel row)
        {
            if (!row.CanExpand) return;
            _expanded[row.Key] = !row.IsExpanded;

            // Only the panel the row belongs to is laid out again ("p:{panel}", "a:{panel}:{area}", "dg:{panel}"...).
            string[] parts = row.Key.Split(':');
            if (parts.Length > 1 && Guid.TryParseExact(parts[1], "N", out Guid panelId) && _byPanel.TryGetValue(panelId, out PanelLines? lines)) lines.Panel = null;
            else ForgetLayout();
            Rebuild();
        }

        /// <summary>One panel's lines as last laid out, and the panel they were laid out from.</summary>
        private sealed class PanelLines
        {
            public PanelLines(PanelState? panel, bool onlyPanel, List<WorkspaceRowViewModel> lines)
            {
                Panel = panel;
                OnlyPanel = onlyPanel;
                Lines = lines;
            }

            /// <summary>The panel the lines show, or null when they must be laid out again.</summary>
            public PanelState? Panel { get; set; }

            public bool OnlyPanel { get; }

            public List<WorkspaceRowViewModel> Lines { get; }
        }

        // With hundreds of panels a change is nearly always to one of them. The lines of every other panel
        // are kept as they are: a panel that holds the same values as last time, under the same filter, opened
        // the same way, shows the same lines. A site read afresh is all new objects, so the values are
        // compared, which costs a small part of laying the panel out again.
        private readonly Dictionary<Guid, PanelLines> _byPanel = new Dictionary<Guid, PanelLines>();

        private const int FewLines = 8;

        // What every panel's lines depend on besides the panel: the filter, whether rows have actions, and
        // the day (a change made today shows its time, an older one its date too).
        private (WorkspaceStatusFilter Filter, bool CanAct, DateTime Day, TimeSpan Offset) _linesMadeFor;

        /// <summary>Lays every panel out again on the next rebuild, keeping the lines it can by key.</summary>
        private void ForgetLayout()
        {
            foreach (PanelLines lines in _byPanel.Values) lines.Panel = null;
        }

        private void Rebuild()
        {
            if (!_isShowing)
            {
                _stale = true;
                return;
            }

            _stale = false;
            WorkspaceStatusFilter filter = Filters[_statusIndex];
            var madeFor = (filter, _canAct, _now.Date, _now.Offset);
            if (!madeFor.Equals(_linesMadeFor))
            {
                ForgetLayout();
                _linesMadeFor = madeFor;
            }

            Summary = WorkspaceTree.Summary(_snapshot, _panelId);

            // What can be done from a row is worked out from the newest site when it is asked for, and only for
            // rows that are drawn. (Not from the site of the time the row was made: kept rows would hold on to
            // every older site.)
            bool canAct = _canAct;
            Func<IReadOnlyList<RowAction>> ActionsFor(WorkspaceRow row) => canAct ? () => WorkspaceActions.For(_snapshot, row.Key) : (Func<IReadOnlyList<RowAction>>)(() => Array.Empty<RowAction>());
            Action<WorkspaceRowViewModel>? settings = _canConfigure ? r => SettingsWanted?.Invoke(r) : (Action<WorkspaceRowViewModel>?)null;
            Action<WorkspaceRowViewModel>? programming = _canProgram ? r => ProgrammingWanted?.Invoke(r) : (Action<WorkspaceRowViewModel>?)null;

            var shown = _snapshot.Panels.Where(p => _panelId == null || p.Id == _panelId).ToList();
            bool onlyPanel = shown.Count == 1;
            var wanted = new List<WorkspaceRowViewModel>(Math.Max(Rows.Count, shown.Count));
            var seen = new HashSet<Guid>();
            foreach (PanelState panel in shown)
            {
                _byPanel.TryGetValue(panel.Id, out PanelLines? before);

                // The same panel twice (which a site should never send) is laid out each time, not cached.
                bool first = seen.Add(panel.Id);
                // A panel showing only a few lines (closed, say) is laid out again rather than compared: that
                // costs less than comparing every one of its points.
                if (first && before?.Panel != null && before.OnlyPanel == onlyPanel
                    && (ReferenceEquals(before.Panel, panel) || (before.Lines.Count > FewLines && WorkspaceTree.SameValues(before.Panel, panel))))
                {
                    before.Panel = panel;
                    wanted.AddRange(before.Lines);
                    continue;
                }

                IReadOnlyList<WorkspaceRow> rows = WorkspaceTree.BuildPanel(panel, onlyPanel, filter, _expanded);
                if (filter == WorkspaceStatusFilter.All) WorkspaceTree.RememberOpen(rows, _expanded);

                // Rows that are still wanted are kept and updated in place, so nothing flickers or loses its place;
                // only rows that came or went are put in or taken out.
                var kept = new Dictionary<string, WorkspaceRowViewModel>(StringComparer.Ordinal);
                if (first && before != null) foreach (WorkspaceRowViewModel line in before.Lines) kept[line.Key] = line;
                var lines = new List<WorkspaceRowViewModel>(rows.Count);
                foreach (WorkspaceRow row in rows)
                {
                    if (kept.TryGetValue(row.Key, out WorkspaceRowViewModel? line)) line.Update(row, ActionsFor(row), _now);
                    else line = new WorkspaceRowViewModel(row, ActionsFor(row), _now, Layout, Toggle, a => ActionPicked?.Invoke(a), settings, programming);
                    lines.Add(line);
                }

                if (first) _byPanel[panel.Id] = new PanelLines(panel, onlyPanel, lines);
                wanted.AddRange(lines);
            }

            // Panels that have left the site take their lines with them.
            if (_byPanel.Count > _snapshot.Panels.Count)
            {
                var onSite = new HashSet<Guid>(_snapshot.Panels.Select(p => p.Id));
                foreach (Guid gone in _byPanel.Keys.Where(id => !onSite.Contains(id)).ToList()) _byPanel.Remove(gone);
            }

            Rows.Become(wanted, r => r.Key);

            // A card that is open follows the row it is about, and goes with it.
            if (Detail.IsOpen)
            {
                if (Detail.RowKey != null && wanted.Any(r => r.Key == Detail.RowKey)) ShowDetail(Detail.RowKey);
                else Detail.Close();
            }

            Raise(nameof(IsEmpty));
            Raise(nameof(EmptyText));
        }
    }
}
