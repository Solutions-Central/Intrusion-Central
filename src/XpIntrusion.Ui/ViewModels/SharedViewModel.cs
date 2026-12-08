using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using XpIntrusion.Core.Shared;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>A choice in a list: a value (a group, a panel, a profile) with its words.</summary>
    public sealed class SharedOption
    {
        public SharedOption(object? value, string label)
        {
            Value = value;
            Label = label;
        }

        public object? Value { get; }

        public string Label { get; }

        public override string ToString() => Label;

        // The same choice when it stands for the same thing. Lists of choices are rebuilt as the shared programming
        // changes; without this a rebuilt list looked like a new selection to a ComboBox, which wrote it back, which
        // rebuilt the list again, until the Smart Client ran out of stack.
        public override bool Equals(object? obj) => obj is SharedOption other && Equals(Value, other.Value);

        public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    }

    /// <summary>A small on/off choice (a day, a calendar, a panel, a group).</summary>
    public sealed class SharedToggle : ObservableObject
    {
        private readonly Action<bool> _changed;
        private bool _isOn;

        public SharedToggle(object value, string label, bool isOn, Action<bool> changed, bool isEnabled = true)
        {
            Value = value;
            Label = label;
            _isOn = isOn;
            _changed = changed;
            IsEnabled = isEnabled;
        }

        public object Value { get; }

        public string Label { get; }

        public bool IsEnabled { get; }

        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (Set(ref _isOn, value)) _changed(value);
            }
        }

        /// <summary>Shows a new state without reporting it as a change.</summary>
        internal void SetQuietly(bool isOn) => Set(ref _isOn, isOn, nameof(IsOn));
    }

    /// <summary>
    /// The shared (multi-panel) programming pages: People, Schedules, Permission Levels, Panel Groups and Review and
    /// Apply. Edits are made to a working copy; nothing reaches the Event Server until Apply. Passcodes typed here are
    /// held only until Apply (or Discard) and are never shown.
    /// </summary>
    public sealed class SharedViewModel : ObservableObject
    {
        public const string PeoplePage = "People";
        public const string SchedulesPage = "Schedules";
        public const string ProfilesPage = "Permission Levels";
        public const string GroupsPage = "Panel Groups";
        public const string ApplyPage = "Apply";

        internal static readonly Brush DoneBrush = Frozen("#7FB77E");
        internal static readonly Brush ProblemBrush = Frozen("#E8B814");
        internal static readonly Brush QuietBrush = Frozen("#9AA6B5");
        internal static readonly Brush TextBrush = Frozen("#FFFFFF");
        internal static readonly Brush SendingBrush = Frozen("#A9D2FF");

        private ISharedProgrammingService? _service;
        private SynchronizationContext? _ui;
        private SharedProgramming _saved = SharedProgramming.Empty;
        private SharedProgramming _working = SharedProgramming.Empty;
        private readonly Dictionary<Guid, string> _passcodes = new Dictionary<Guid, string>();
        private IReadOnlyList<PanelSync> _sync = Array.Empty<PanelSync>();
        private Dictionary<Guid, PanelSync> _syncByPanel = new Dictionary<Guid, PanelSync>();
        private readonly Dictionary<Guid, string> _panelNames = new Dictionary<Guid, string>();
        private string _page = PeoplePage;
        private string _notice = string.Empty;
        private int _previewTicket;
        private Timer? _previewTimer;
        private IReadOnlyList<PanelPlanSummary> _plan = Array.Empty<PanelPlanSummary>();
        private IReadOnlyList<string> _changes = Array.Empty<string>();
        private IReadOnlyList<string> _problems = Array.Empty<string>();

        public SharedViewModel()
        {
            People = new SharedPeopleViewModel(this);
            Profiles = new SharedProfilesViewModel(this);
            Schedules = new SharedSchedulesViewModel(this);
            Groups = new SharedGroupsViewModel(this);
            Apply = new SharedApplyViewModel(this);
            Passcode = new PasscodeDialogViewModel(this);
            Discard = new RelayCommand(DoDiscard);
            ReviewAndApply = new RelayCommand(() => OpenApply?.Invoke());
        }

        public SharedPeopleViewModel People { get; }

        public SharedProfilesViewModel Profiles { get; }

        public SharedSchedulesViewModel Schedules { get; }

        public SharedGroupsViewModel Groups { get; }

        public SharedApplyViewModel Apply { get; }

        public PasscodeDialogViewModel Passcode { get; }

        /// <summary>Set by the shell: show the Review and Apply page.</summary>
        public Action? OpenApply { get; set; }

        /// <summary>Set by the shell: go back to the page before Review and Apply.</summary>
        public Action? CloseApply { get; set; }

        public ISharedProgrammingService? Service
        {
            get => _service;
            set
            {
                if (_service != null) _service.Changed -= OnServiceChanged;
                _service = value;
                _ui = SynchronizationContext.Current;
                _passcodes.Clear();
                _saved = _working = SharedProgramming.Empty;
                _sync = Array.Empty<PanelSync>();
                _syncByPanel = new Dictionary<Guid, PanelSync>();
                if (_service != null) _service.Changed += OnServiceChanged;
                Raise(nameof(HasService));
                Raise(nameof(MayConfigure));
                Raise(nameof(ReadOnlyReason));
                Raise(nameof(IsReadOnly));
                WorkingChanged(structure: true);
                SyncChanged();
                if (_service != null) _ = LoadAsync(reloadModel: true);
            }
        }

        public bool HasService => _service != null;

        public bool MayConfigure => _service?.MayConfigure == true;

        public bool IsReadOnly => !MayConfigure;

        public string ReadOnlyReason => MayConfigure ? string.Empty : "Your role can look but not change shared programming (it needs the Configure permission in Roles › Intrusion).";

        /// <summary>The shared programming as edited here (not yet applied).</summary>
        public SharedProgramming Working => _working;

        public SharedProgramming Saved => _saved;

        public IReadOnlyList<PanelSync> Sync => _sync;

        public string CurrentPage
        {
            get => _page;
            set
            {
                if (!Set(ref _page, value)) return;
                Raise(nameof(IsPeople));
                Raise(nameof(IsSchedules));
                Raise(nameof(IsProfiles));
                Raise(nameof(IsGroups));
                Raise(nameof(IsApply));
                Raise(nameof(ShowsBar));
                if (value == ApplyPage) Apply.Opened();
            }
        }

        public bool IsPeople => _page == PeoplePage;

        public bool IsSchedules => _page == SchedulesPage;

        public bool IsProfiles => _page == ProfilesPage;

        public bool IsGroups => _page == GroupsPage;

        public bool IsApply => _page == ApplyPage;

        /// <summary>The bar of changes not applied, under every shared page except Review and Apply.</summary>
        public bool ShowsBar => !IsApply;

        public string SyncText => SharedText.SyncSummary(_sync);

        /// <summary>
        /// The header chip shows only once a panel is in shared programming. Before that it said "No Panels Yet"
        /// beside a connected panel, which read as if the panel were missing.
        /// </summary>
        public bool ShowsSyncChip => HasService && _sync != null && _sync.Count > 0;

        public bool SyncNeedsAttention => SharedText.SyncNeedsAttention(_sync);

        public int ChangeCount => _changes.Count + _passcodes.Keys.Count(id => !_changes.Any(c => c.StartsWith("Person " + PersonName(id) + " ·", StringComparison.Ordinal)));

        public bool HasChanges => ChangeCount > 0;

        public string ChangesText
        {
            get
            {
                int n = ChangeCount;
                if (n == 0) return "Everything is applied";
                // "Person Jordan Lee · Changed" → "Jordan Lee" (names may hold "·" themselves).
                string where = string.Join(", ", _changes.Take(3).Select(c =>
                {
                    int end = c.LastIndexOf(" · ", StringComparison.Ordinal);
                    string what = end > 0 ? c.Substring(0, end) : c;
                    foreach (string kind in new[] { "Person ", "Permission Level ", "Panel Group ", "Schedule ", "Holiday Calendar " })
                    {
                        if (what.StartsWith(kind, StringComparison.Ordinal)) return what.Substring(kind.Length);
                    }

                    return what;
                }));
                return n + (n == 1 ? " change" : " changes") + " not applied" + (where.Length > 0 ? " · " + where + (_changes.Count > 3 ? " …" : string.Empty) : string.Empty)
                    + (_problems.Count > 0 ? " · " + _problems.Count + " need fixing" : string.Empty);
            }
        }

        public IReadOnlyList<string> LocalChanges => _changes;

        public IReadOnlyList<string> Problems => _problems;

        public bool HasProblems => _problems.Count > 0;

        public IReadOnlyList<PanelPlanSummary> Plan => _plan;

        /// <summary>Warnings from the Event Server's preview of the changes (levels already used differently, panels full…).</summary>
        public IReadOnlyList<string> PlanWarnings => SharedText.GroupWarnings(_plan).Select(w => w.Panels > 1 ? w.Text + " · " + w.Panels + " panels" : w.Text).ToList();

        public bool HasPlanWarnings => _plan.Any(p => p.Warnings.Count > 0);

        /// <summary>A quiet line when something went wrong talking to the Event Server.</summary>
        public string Notice
        {
            get => _notice;
            private set
            {
                if (Set(ref _notice, value)) Raise(nameof(HasNotice));
            }
        }

        public bool HasNotice => _notice.Length > 0;

        public ICommand Discard { get; }

        public ICommand ReviewAndApply { get; }

        /// <summary>Passcodes typed here, by person, until Apply. Never shown.</summary>
        internal IReadOnlyDictionary<Guid, string> Passcodes => _passcodes;

        public bool HasNewPasscode(Guid person) => _passcodes.ContainsKey(person);

        // ---- Panels ----

        /// <summary>The panels XProtect has, by id (from the Workspace), for names and pickers.</summary>
        public void SetPanels(IEnumerable<KeyValuePair<Guid, string>> panels)
        {
            bool changed = false;
            foreach (var p in panels)
            {
                if (!_panelNames.TryGetValue(p.Key, out string? was) || was != p.Value)
                {
                    _panelNames[p.Key] = p.Value;
                    changed = true;
                }
            }

            if (changed) WorkingChanged(structure: true);
        }

        public IReadOnlyList<KeyValuePair<Guid, string>> KnownPanels =>
            _panelNames.OrderBy(p => p.Value, StringComparer.CurrentCultureIgnoreCase).ToList();

        public string PanelName(Guid id) => _panelNames.TryGetValue(id, out string? name) ? name : "Panel " + id.ToString("N").Substring(0, 4).ToUpperInvariant();

        public string GroupName(Guid id) => _working.Groups.FirstOrDefault(g => g.Id == id)?.Name ?? "Removed Group";

        public string PersonName(Guid id) => _working.People.FirstOrDefault(p => p.Id == id)?.Name ?? string.Empty;

        public PanelSync? SyncOf(Guid panel) => _syncByPanel.TryGetValue(panel, out PanelSync? s) ? s : null;

        /// <summary>"10 of 11 · 1 waiting" for a set of panels.</summary>
        public (string Text, Brush Brush) OnPanels(IReadOnlyList<Guid> panels)
        {
            if (panels.Count == 0) return ("No panels", QuietBrush);
            int inStep = panels.Count(p => SyncOf(p)?.State == PanelSyncState.InStep);
            int waiting = panels.Count(p => SyncOf(p)?.State == PanelSyncState.Waiting || SyncOf(p) == null);
            int refused = panels.Count(p => SyncOf(p)?.State == PanelSyncState.Refused);
            string text = inStep + " of " + panels.Count + (waiting > 0 ? " · " + waiting + " waiting" : string.Empty) + (refused > 0 ? " · " + refused + " refused" : string.Empty);
            return (text, refused > 0 ? ProblemBrush : inStep == panels.Count ? DoneBrush : QuietBrush);
        }

        // ---- Editing ----

        /// <summary>Changes the working copy. <paramref name="structure"/>: lists (rows) need rebuilding, not just words.</summary>
        internal void Update(Func<SharedProgramming, SharedProgramming> change, bool structure = false)
        {
            if (!MayConfigure) return;
            _working = change(_working);
            WorkingChanged(structure);
        }

        internal void SetPasscode(Guid person, string passcode)
        {
            _passcodes[person] = passcode;
            Update(m => m with { People = m.People.Select(p => p.Id == person ? p with { HasPasscode = true } : p).ToList() });
        }

        private void WorkingChanged(bool structure)
        {
            _changes = SharedDiff.Changes(_saved, _working);
            _problems = SharedDiff.Problems(_working);
            Raise(nameof(Working));
            Raise(nameof(ChangeCount));
            Raise(nameof(HasChanges));
            Raise(nameof(ChangesText));
            Raise(nameof(LocalChanges));
            Raise(nameof(Problems));
            Raise(nameof(HasProblems));
            People.Refresh(structure);
            Profiles.Refresh(structure);
            Schedules.Refresh(structure);
            Groups.Refresh(structure);
            Apply.Refresh();
            SchedulePreview();
        }

        private void DoDiscard()
        {
            _passcodes.Clear();
            _working = _saved;
            _plan = Array.Empty<PanelPlanSummary>();
            WorkingChanged(structure: true);
            RaisePlan();
        }

        // ---- The Event Server ----

        private void OnServiceChanged(object? sender, EventArgs e)
        {
            void Reload() => _ = LoadAsync(reloadModel: !HasChanges);
            if (_ui != null) _ui.Post(_ => Reload(), null);
            else Reload();
        }

        internal async Task LoadAsync(bool reloadModel)
        {
            // An async method started from an event must let nothing escape.
            try
            {
                ISharedProgrammingService? service = _service;
                if (service == null) return;
                if (reloadModel)
                {
                    SharedProgramming model = await service.GetAsync(CancellationToken.None);
                    if (service != _service) return;
                    _saved = model;
                    if (!HasChanges) _working = model;
                    WorkingChanged(structure: true);
                }

                IReadOnlyList<PanelSync> sync = await service.GetSyncAsync(CancellationToken.None);
                if (service != _service) return;
                _sync = sync;
                SyncChanged();
                Notice = string.Empty;
            }
            catch (Exception ex)
            {
                Notice = "Could not read the shared programming from the Event Server: " + ex.Message;
            }
        }

        private void SyncChanged()
        {
            _syncByPanel = _sync.GroupBy(s => s.PanelId).ToDictionary(g => g.Key, g => g.First());
            Raise(nameof(Sync));
            Raise(nameof(SyncText));
            Raise(nameof(SyncNeedsAttention));
            Raise(nameof(ShowsSyncChip));
            People.SyncChanged();
            Schedules.SyncChanged();
            Profiles.SyncChanged();
            Apply.SyncChanged();
        }

        private void SchedulePreview()
        {
            int ticket = Interlocked.Increment(ref _previewTicket);
            _previewTimer?.Dispose();
            if (_service == null || !HasChanges)
            {
                if (_plan.Count > 0)
                {
                    _plan = Array.Empty<PanelPlanSummary>();
                    RaisePlan();
                }

                return;
            }

            // Asked once typing pauses, not on every key.
            SynchronizationContext? ui = _ui;
            _previewTimer = new Timer(_ =>
            {
                if (ui != null) ui.Post(__ => _ = PreviewAsync(ticket), null);
                else _ = PreviewAsync(ticket);
            }, null, 700, Timeout.Infinite);
        }

        internal async Task PreviewAsync(int ticket = 0)
        {
            try
            {
                ISharedProgrammingService? service = _service;
                if (service == null) return;
                SharedProgramming asked = _working;
                IReadOnlyList<PanelPlanSummary> plan = await service.PreviewAsync(asked, CancellationToken.None);
                if (ticket != 0 && ticket != _previewTicket) return;
                if (!ReferenceEquals(asked, _working)) return;
                _plan = plan;
                RaisePlan();
            }
            catch (Exception ex)
            {
                Notice = "Could not work out what applying would change: " + ex.Message;
            }
        }

        private void RaisePlan()
        {
            Raise(nameof(Plan));
            Raise(nameof(PlanWarnings));
            Raise(nameof(HasPlanWarnings));
            Apply.PlanChanged();
        }

        /// <summary>Saves the working copy; the Event Server then applies it to the panels. Passcodes are dropped once sent.</summary>
        internal async Task<SharedSaveResult?> SaveAsync()
        {
            ISharedProgrammingService? service = _service;
            if (service == null || !MayConfigure) return null;
            var passcodes = new Dictionary<Guid, string>(_passcodes);
            SharedSaveResult result = await service.SaveAsync(_working, passcodes, CancellationToken.None);
            passcodes.Clear();
            if (result.Problem == null)
            {
                _passcodes.Clear();
                _saved = _working = _working with { Version = result.Version };
                _plan = Array.Empty<PanelPlanSummary>();
                WorkingChanged(structure: true);
                RaisePlan();
                await LoadAsync(reloadModel: true);
            }

            return result;
        }

        internal async Task AnswerAsync(string key, DifferenceAnswer answer)
        {
            ISharedProgrammingService? service = _service;
            if (service == null || !MayConfigure) return;
            await service.AnswerAsync(key, answer, CancellationToken.None);
            await LoadAsync(reloadModel: false);
        }

        internal static Brush Frozen(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>Set New Passcode: typed twice, masked, never shown; held until Apply.</summary>
    public sealed class PasscodeDialogViewModel : ObservableObject
    {
        private readonly SharedViewModel _owner;
        private Guid _person;
        private bool _isOpen;
        private string _problem = string.Empty;
        private string _first = string.Empty;
        private string _second = string.Empty;

        public PasscodeDialogViewModel(SharedViewModel owner)
        {
            _owner = owner;
            Ok = new RelayCommand(DoOk);
            Cancel = new RelayCommand(Close);
        }

        public bool IsOpen
        {
            get => _isOpen;
            private set => Set(ref _isOpen, value);
        }

        public string Title { get; private set; } = string.Empty;

        public string Problem
        {
            get => _problem;
            private set
            {
                if (Set(ref _problem, value)) Raise(nameof(HasProblem));
            }
        }

        public bool HasProblem => _problem.Length > 0;

        /// <summary>Told by the view's password boxes; never read back into them.</summary>
        public string First { set => _first = value ?? string.Empty; }

        public string Second { set => _second = value ?? string.Empty; }

        /// <summary>Set by the view: empties the two boxes.</summary>
        public Action? ClearBoxes { get; set; }

        public ICommand Ok { get; }

        public ICommand Cancel { get; }

        public void Open(Guid person, string name)
        {
            _person = person;
            Title = "New Passcode for " + name;
            Raise(nameof(Title));
            Problem = string.Empty;
            _first = _second = string.Empty;
            ClearBoxes?.Invoke();
            IsOpen = true;
        }

        private void DoOk()
        {
            if (_first.Length < 3 || _first.Length > 6 || !_first.All(char.IsDigit))
            {
                Problem = "A passcode is 3 to 6 digits.";
                return;
            }

            if (_first != _second)
            {
                Problem = "The two passcodes are not the same.";
                return;
            }

            _owner.SetPasscode(_person, _first);
            Close();
        }

        private void Close()
        {
            _first = _second = string.Empty;
            ClearBoxes?.Invoke();
            IsOpen = false;
        }
    }
}
