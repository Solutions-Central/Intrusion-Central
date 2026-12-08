using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using XpIntrusion.Ui.Video;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>
    /// An Intrusion Point Video cell's settings, in the Smart Client's setup mode: what a point does that brings its
    /// video in, which points, and for how long. Every change is handed on at once (<see cref="Changed"/>), to be kept
    /// with the view.
    /// </summary>
    public sealed class PointVideoSettingsViewModel : ObservableObject
    {
        public static readonly IReadOnlyList<string> AfterNames = new[]
        {
            "Keep Showing It", "Back to Waiting After 30 Seconds", "Back to Waiting After 1 Minute", "Back to Waiting After 5 Minutes",
        };

        private PointVideoSettings _settings;

        public PointVideoSettingsViewModel(PointVideoSettings settings)
        {
            _settings = settings ?? PointVideoSettings.Default;
            ChoosePoints = new RelayCommand(() => ChooseWanted?.Invoke(this, EventArgs.Empty));
        }

        /// <summary>The settings changed here. Raised on the screen's thread.</summary>
        public event EventHandler<PointVideoSettings>? Changed;

        /// <summary>Choose Points… was pressed: whoever shows this opens the dialog (<see cref="ChoosePointsViewModel"/>).</summary>
        public event EventHandler? ChooseWanted;

        /// <summary>The site as it is now, for the points' names and the dialog.</summary>
        public Func<SiteSnapshot>? Site { get; set; }

        /// <summary>Which cameras go with a point, for the dialog. Without it every point says it has none.</summary>
        public CameraLookup? CameraLookup { get; set; }

        /// <summary>Every camera the operator may see, for the camera shown while waiting. Asked for once, when first needed.</summary>
        public Func<IReadOnlyList<CameraChoice>>? Cameras { get; set; }

        /// <summary>What the cell shows while it waits.</summary>
        public IReadOnlyList<string> WaitingChoices { get; } = new[] { "The Waiting Screen", "A Camera" };

        // "A Camera" picked, before a camera has been: shown as picked, kept as the waiting screen until one is.
        private bool _cameraWanted;
        private IReadOnlyList<CameraChoice>? _cameraList;
        private IReadOnlyList<string>? _cameraNames;

        public int WaitingIndex
        {
            get => _settings.WaitingCamera != Guid.Empty || _cameraWanted ? 1 : 0;
            set
            {
                if (value < 0 || value > 1 || value == WaitingIndex) return;
                _cameraWanted = value == 1;
                if (value == 0) Use(_settings.With(waitingCamera: Guid.Empty));
                Raise(nameof(WaitingIndex));
                Raise(nameof(ShowsCameraPicker));
                Raise(nameof(CameraNote));
            }
        }

        public bool ShowsCameraPicker => WaitingIndex == 1;

        private IReadOnlyList<CameraChoice> CameraList => _cameraList ??= (Cameras?.Invoke() ?? Array.Empty<CameraChoice>())
            .Where(c => c != null && c.Id != Guid.Empty)
            .GroupBy(c => c.Id).Select(g => g.First())
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        /// <summary>The cameras to choose from, by name. Made once, so the list never changes under its selection.</summary>
        public IReadOnlyList<string> CameraChoices => _cameraNames ??= CameraList.Select(c => c.Name).ToList();

        public int CameraIndex
        {
            get
            {
                Guid id = _settings.WaitingCamera;
                if (id == Guid.Empty) return -1;
                for (int i = 0; i < CameraList.Count; i++) if (CameraList[i].Id == id) return i;
                return -1;
            }
            set
            {
                if (value < 0 || value >= CameraList.Count || CameraList[value].Id == _settings.WaitingCamera) return;
                _cameraWanted = false;
                Use(_settings.With(waitingCamera: CameraList[value].Id));
            }
        }

        /// <summary>Under the camera list: what is missing, if anything.</summary>
        public string CameraNote =>
            !ShowsCameraPicker ? string.Empty
            : _settings.WaitingCamera == Guid.Empty ? "Choose the camera to show while waiting."
            : CameraIndex < 0 ? "The camera chosen is not available to you; the waiting screen shows instead."
            : "Shown live while waiting, and again once a point's time is up.";

        public PointVideoSettings Settings
        {
            get => _settings;
            set
            {
                if (value == null || value.ToText() == _settings.ToText()) return;
                _settings = value;
                RaiseAll();
            }
        }

        public bool Alarm
        {
            get => Has(PointVideoKinds.Alarm);
            set => Toggle(PointVideoKinds.Alarm, value);
        }

        public bool Open
        {
            get => Has(PointVideoKinds.Open);
            set => Toggle(PointVideoKinds.Open, value);
        }

        public bool Closed
        {
            get => Has(PointVideoKinds.Closed);
            set => Toggle(PointVideoKinds.Closed, value);
        }

        public bool Bypassed
        {
            get => Has(PointVideoKinds.Bypassed);
            set => Toggle(PointVideoKinds.Bypassed, value);
        }

        /// <summary>"6 points · Headquarters", "Every point", "No points chosen yet".</summary>
        public string PointsText
        {
            get
            {
                if (_settings.EveryPoint) return "Every point, including ones added later";
                if (_settings.Points.Count == 0) return "No points chosen yet";
                SiteSnapshot site = Site?.Invoke() ?? SiteSnapshot.Empty;
                var names = site.Panels.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().Name);
                return PointVideoText.Points(_settings, names);
            }
        }

        public ICommand ChoosePoints { get; }

        public IReadOnlyList<string> AfterChoices => AfterNames;

        public int AfterIndex
        {
            get
            {
                for (int i = 0; i < PointVideoSettings.Durations.Count; i++) if (PointVideoSettings.Durations[i] == _settings.ShowFor) return i;
                return 0;
            }
            set
            {
                if (value < 0 || value >= PointVideoSettings.Durations.Count || value == AfterIndex) return;
                TimeSpan? after = PointVideoSettings.Durations[value];
                Use(_settings.With(showFor: after, keepShowing: after == null));
            }
        }

        /// <summary>What the dialog chose.</summary>
        public void UsePoints(bool everyPoint, IEnumerable<PointKey> points) => Use(_settings.With(everyPoint: everyPoint, points: points.ToList()));

        /// <summary>The site changed: the points' line may name a panel differently.</summary>
        public void Refresh() => Raise(nameof(PointsText));

        private bool Has(PointVideoKinds kind) => (_settings.Kinds & kind) != 0;

        private void Toggle(PointVideoKinds kind, bool on)
        {
            if (Has(kind) == on) return;
            Use(_settings.With(kinds: on ? _settings.Kinds | kind : _settings.Kinds & ~kind));
        }

        private void Use(PointVideoSettings settings)
        {
            if (settings.ToText() == _settings.ToText()) return;
            _settings = settings;
            RaiseAll();
            Changed?.Invoke(this, settings);
        }

        private void RaiseAll()
        {
            Raise(nameof(Alarm));
            Raise(nameof(Open));
            Raise(nameof(Closed));
            Raise(nameof(Bypassed));
            Raise(nameof(PointsText));
            Raise(nameof(AfterIndex));
            Raise(nameof(WaitingIndex));
            Raise(nameof(ShowsCameraPicker));
            Raise(nameof(CameraIndex));
            Raise(nameof(CameraNote));
        }
    }

    /// <summary>One line of the Choose Points list: a panel, an area, or a point.</summary>
    public sealed class PickRowViewModel : ObservableObject
    {
        private readonly ChoosePointsViewModel _owner;
        private string? _side;

        internal PickRowViewModel(ChoosePointsViewModel owner, string key, int depth, string name, Guid panelId, int areaNumber, int pointNumber, bool canExpand, bool isExpanded)
        {
            _owner = owner;
            Key = key;
            Depth = depth;
            Name = name;
            PanelId = panelId;
            AreaNumber = areaNumber;
            PointNumber = pointNumber;
            CanExpand = canExpand;
            IsExpanded = isExpanded;
            Toggle = new RelayCommand(() => _owner.Toggle(this));
            Expand = new RelayCommand(() => _owner.Expand(this));
        }

        public string Key { get; }

        public int Depth { get; }

        public string Name { get; }

        public Guid PanelId { get; }

        public int AreaNumber { get; }

        /// <summary>The point's number, or zero for a panel or area line.</summary>
        public int PointNumber { get; }

        public bool IsPoint => PointNumber > 0;

        public bool CanExpand { get; }

        public bool IsExpanded { get; }

        public double ChevronAngle => IsExpanded ? 90 : 0;

        public System.Windows.Thickness Indent => new System.Windows.Thickness(14 + Depth * 24, 0, 0, 0);

        public System.Windows.FontWeight Weight => IsPoint ? System.Windows.FontWeights.Normal : System.Windows.FontWeights.SemiBold;

        /// <summary>True when chosen, false when not, null when some of what is under it is chosen.</summary>
        public bool? Check => _owner.CheckOf(this);

        public bool IsOn => Check == true;

        public bool IsPartial => Check == null;

        /// <summary>"2 Cameras" for a point, worked out only when the line is drawn; "6 of 41" for an area or a panel.</summary>
        public string Side => IsPoint ? _side ??= _owner.CamerasOf(this) : _owner.CountOf(this);

        public string AccessibleName => Name + ", " + (IsOn ? "chosen" : IsPartial ? "partly chosen" : "not chosen");

        public ICommand Toggle { get; }

        public ICommand Expand { get; }

        internal void Refresh()
        {
            Raise(nameof(Check));
            Raise(nameof(IsOn));
            Raise(nameof(IsPartial));
            Raise(nameof(AccessibleName));
            if (!IsPoint) Raise(nameof(Side));
        }
    }

    /// <summary>
    /// The Choose Points dialog: every panel, its areas and their points, each with a box; a point says how many
    /// cameras it would show. Or every point, including ones added later.
    /// </summary>
    public sealed class ChoosePointsViewModel : ObservableObject
    {
        private readonly SiteSnapshot _site;
        private readonly CameraLookup? _lookup;
        private readonly HashSet<PointKey> _chosen;
        private readonly HashSet<string> _open = new HashSet<string>();
        private readonly Dictionary<Guid, List<(AreaState Area, List<PointState> Points)>> _tree = new Dictionary<Guid, List<(AreaState, List<PointState>)>>();
        private bool _everyPoint;
        private string _find = string.Empty;

        public ChoosePointsViewModel(SiteSnapshot site, PointVideoSettings settings, CameraLookup? lookup)
        {
            _site = site ?? SiteSnapshot.Empty;
            _lookup = lookup;
            _chosen = new HashSet<PointKey>(settings.Points);
            _everyPoint = settings.EveryPoint;
            Subtitle = SubtitleFor(settings.Kinds);

            // A point is listed once, under the first area that has it.
            foreach (PanelState panel in _site.Panels)
            {
                var seen = new HashSet<int>();
                _tree[panel.Id] = panel.Areas.OrderBy(a => a.Number)
                    .Select(a => (a, a.Points.Where(p => p.Number > 0 && seen.Add(p.Number)).OrderBy(p => p.Number).ToList()))
                    .ToList();
            }

            // Open what has chosen points; with nothing chosen, the first panel.
            foreach (PanelState panel in _site.Panels)
            {
                foreach (var (area, points) in _tree[panel.Id])
                {
                    if (!points.Any(p => _chosen.Contains(new PointKey(panel.Id, p.Number)))) continue;
                    _open.Add(PanelKey(panel.Id));
                    _open.Add(AreaKey(panel.Id, area.Number));
                }
            }

            if (_open.Count == 0 && _site.Panels.Count > 0) _open.Add(PanelKey(_site.Panels[0].Id));
            Rebuild();
        }

        public string Subtitle { get; }

        public ObservableCollection<PickRowViewModel> Rows { get; } = new ObservableCollection<PickRowViewModel>();

        public bool EveryPoint
        {
            get => _everyPoint;
            set
            {
                if (!Set(ref _everyPoint, value)) return;
                Raise(nameof(CanPick));
                Raise(nameof(ChosenText));
            }
        }

        /// <summary>The list is used: not every point is chosen.</summary>
        public bool CanPick => !_everyPoint;

        public string FindText
        {
            get => _find;
            set
            {
                string text = value ?? string.Empty;
                if (!Set(ref _find, text)) return;
                Raise(nameof(HasFindText));
                Rebuild();
            }
        }

        public bool HasFindText => _find.Length > 0;

        public bool IsEmpty => Rows.Count == 0;

        public string EmptyText => _site.Panels.Count == 0 ? "No panels are reporting yet." : "Nothing matches what is typed.";

        public string ChosenText =>
            _everyPoint ? "Every Point" : _chosen.Count == 0 ? "No Points Chosen" : _chosen.Count == 1 ? "1 Point Chosen" : _chosen.Count.ToString(CultureInfo.InvariantCulture) + " Points Chosen";

        /// <summary>The points chosen, including ones of panels not reporting now, which are kept.</summary>
        public IReadOnlyList<PointKey> Chosen => _chosen.ToList();

        internal void Toggle(PickRowViewModel row)
        {
            if (_everyPoint) return;
            List<PointKey> under = Under(row).ToList();
            bool all = under.Count > 0 && under.All(_chosen.Contains);
            foreach (PointKey key in under)
            {
                if (all) _chosen.Remove(key);
                else _chosen.Add(key);
            }

            foreach (PickRowViewModel r in Rows) r.Refresh();
            Raise(nameof(ChosenText));
        }

        internal void Expand(PickRowViewModel row)
        {
            if (!row.CanExpand) return;
            if (!_open.Remove(row.Key)) _open.Add(row.Key);
            Rebuild();
        }

        internal bool? CheckOf(PickRowViewModel row)
        {
            List<PointKey> under = Under(row).ToList();
            int chosen = under.Count(_chosen.Contains);
            return chosen == 0 ? false : chosen == under.Count ? true : (bool?)null;
        }

        internal string CountOf(PickRowViewModel row)
        {
            List<PointKey> under = Under(row).ToList();
            return under.Count(_chosen.Contains).ToString(CultureInfo.InvariantCulture) + " of " + under.Count.ToString(CultureInfo.InvariantCulture);
        }

        internal string CamerasOf(PickRowViewModel row)
        {
            int count = 0;
            try
            {
                count = _lookup?.Invoke(row.PanelId, row.AreaNumber, row.PointNumber, CameraSubject.Point)?.Count ?? 0;
            }
            catch (Exception)
            {
                // Not being able to find the cameras shows as there being none.
            }

            return count == 0 ? "No Camera" : count == 1 ? "1 Camera" : Math.Min(count, 2) + " Cameras";
        }

        private IEnumerable<PointKey> Under(PickRowViewModel row)
        {
            if (row.IsPoint) return new[] { new PointKey(row.PanelId, row.PointNumber) };
            if (!_tree.TryGetValue(row.PanelId, out var areas)) return Array.Empty<PointKey>();
            return areas.Where(a => row.AreaNumber == 0 || a.Area.Number == row.AreaNumber)
                .SelectMany(a => a.Points.Select(p => new PointKey(row.PanelId, p.Number)));
        }

        private void Rebuild()
        {
            var rows = new List<PickRowViewModel>();
            string find = _find.Trim();
            bool filtering = find.Length > 0;
            bool Hit(string text) => text.IndexOf(find, StringComparison.OrdinalIgnoreCase) >= 0;

            foreach (PanelState panel in _site.Panels)
            {
                var areas = _tree[panel.Id];
                var shown = areas.Select(a => (a.Area, Points: filtering
                        ? (Hit(UnitNames.Area(a.Area.Number, a.Area.Name)) ? a.Points : a.Points.Where(p => Hit(UnitNames.Point(p.Number, p.Name))).ToList())
                        : a.Points))
                    .Where(a => !filtering || a.Points.Count > 0).ToList();
                if (filtering && shown.Count == 0 && !Hit(panel.Name)) continue;
                if (filtering && shown.Count == 0) shown = areas.Select(a => (a.Area, a.Points)).ToList();

                bool panelOpen = filtering || _open.Contains(PanelKey(panel.Id));
                rows.Add(new PickRowViewModel(this, PanelKey(panel.Id), 0, panel.Name + " · " + ModelName(panel.Model), panel.Id, 0, 0, areas.Count > 0, panelOpen));
                if (!panelOpen) continue;
                foreach (var (area, points) in shown)
                {
                    bool areaOpen = filtering || _open.Contains(AreaKey(panel.Id, area.Number));
                    rows.Add(new PickRowViewModel(this, AreaKey(panel.Id, area.Number), 1, UnitNames.Area(area.Number, area.Name), panel.Id, area.Number, 0, points.Count > 0, areaOpen));
                    if (!areaOpen) continue;
                    foreach (PointState point in points)
                    {
                        rows.Add(new PickRowViewModel(this, "t:" + panel.Id.ToString("N") + ":" + point.Number, 2, UnitNames.Point(point.Number, point.Name), panel.Id, area.Number, point.Number, false, false));
                    }
                }
            }

            Rows.Clear();
            foreach (PickRowViewModel row in rows) Rows.Add(row);
            Raise(nameof(IsEmpty));
            Raise(nameof(EmptyText));
        }

        private static string ModelName(PanelModel model) => model == PanelModel.Unknown ? "Panel" : model.ToString();

        private static string PanelKey(Guid panel) => "p:" + panel.ToString("N");

        private static string AreaKey(Guid panel, int area) => "a:" + panel.ToString("N") + ":" + area.ToString(CultureInfo.InvariantCulture);

        /// <summary>"The cell shows video when one of these is in alarm, opens or is bypassed."</summary>
        private static string SubtitleFor(PointVideoKinds kinds)
        {
            var verbs = new List<string>();
            if ((kinds & PointVideoKinds.Alarm) != 0) verbs.Add("is in alarm");
            if ((kinds & PointVideoKinds.Open) != 0) verbs.Add("opens");
            if ((kinds & PointVideoKinds.Closed) != 0) verbs.Add("closes");
            if ((kinds & PointVideoKinds.Bypassed) != 0) verbs.Add("is bypassed");
            if (verbs.Count == 0) return "Choose what brings video in, under Show Video When a Point Is, in the cell's properties.";
            string said = verbs.Count == 1 ? verbs[0] : string.Join(", ", verbs.Take(verbs.Count - 1)) + " or " + verbs[verbs.Count - 1];
            return "The cell shows video when one of these " + said + ".";
        }
    }
}
