using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using XpIntrusion.Core.Programming;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>One table's tab.</summary>
    public sealed class ProgrammingTabViewModel : ObservableObject
    {
        private bool _isCurrent;
        private string _countText = string.Empty;

        public ProgrammingTabViewModel(ProgrammingTableInfo info, Action<ProgrammingTabViewModel> pick)
        {
            Info = info;
            Pick = new RelayCommand(() => pick(this));
        }

        public ProgrammingTableInfo Info { get; }

        public string Label => Info.Label;

        public string CountText
        {
            get => _countText;
            set => Set(ref _countText, value);
        }

        public bool IsCurrent
        {
            get => _isCurrent;
            set => Set(ref _isCurrent, value);
        }

        public ICommand Pick { get; }
    }

    /// <summary>One column of the table on screen, as the grid builds it.</summary>
    public sealed class ProgrammingColumnViewModel
    {
        public ProgrammingColumnViewModel(int index, ProgrammingColumn column)
        {
            Index = index;
            Column = column;
        }

        public int Index { get; }

        public ProgrammingColumn Column { get; }

        public string Header => Column.Label;

        public bool IsLocked => !Column.IsEditable;

        /// <summary>Edited in a box of its own (days, areas, a passcode...), not in the cell.</summary>
        public bool UsesEditor => ProgrammingText.NeedsEditor(Column);

        /// <summary>Edited by picking from a list in the cell.</summary>
        public bool UsesChoices { get; set; }

        public string LockTip => Column.Source == ColumnSource.PanelReadOnly ? "Set at the panel or in RPS" : string.Empty;

        /// <summary>A starting width that suits what the column holds.</summary>
        public double Width => Column.Kind switch
        {
            ColumnKind.Text => Column.MaxLength <= 18 ? 190 : 240,
            ColumnKind.Secret => 120,
            ColumnKind.Number => Column.Key == "group" || Column.Key == "profile" || Column.Key == "area" ? 190 : 110,
            ColumnKind.Boolean => 100,
            ColumnKind.Choice => 160,
            ColumnKind.Flags => 360,
            ColumnKind.Days => 130,
            ColumnKind.Time => 84,
            ColumnKind.MonthDay => 84,
            ColumnKind.Areas => 220,
            ColumnKind.AreaLevels => 300,
            ColumnKind.Dates => 340,
            _ => 140,
        };
    }

    /// <summary>One cell: what it shows, whether it is changed or has a problem, and how it is edited.</summary>
    public sealed class ProgrammingCellViewModel : ObservableObject
    {
        private static readonly Brush ChangedBrush = Frozen("#1E3A57");
        private static readonly Brush ProblemLine = Frozen("#E8B814");
        private static readonly Brush TextBrush = Frozen("#E6EAF0");
        private static readonly Brush ChangedText = Frozen("#A9D2FF");
        private static readonly Brush LockedText = Frozen("#9AA6B5");

        private readonly ProgrammingViewModel _page;

        internal ProgrammingCellViewModel(ProgrammingViewModel page, ProgrammingTable table, int row, ProgrammingColumn column)
        {
            _page = page;
            Table = table;
            Row = row;
            Column = column;
        }

        public ProgrammingTable Table { get; }

        public int Row { get; }

        public ProgrammingColumn Column { get; }

        /// <summary>The value as the column writes it (see ColumnKind).</summary>
        public string Value => _page.Draft?.Value(Table, Row, Column.Key) ?? string.Empty;

        public string Display => ProgrammingText.Display(Column, Value, _page.Names);

        /// <summary>What an inline editor starts with.</summary>
        public string EditText => Column.Kind == ColumnKind.MonthDay ? (Value.Length == 0 ? string.Empty : Display) : Value;

        public bool IsChanged => _page.Draft?.IsChanged(Table, Row, Column.Key) == true || (_page.Draft?.IsAdded(Table, Row) == true && Value.Length > 0);

        public string? Problem => _page.Draft?.Problem(Table, Row, Column.Key);

        public bool HasProblem => Problem != null;

        public bool IsLocked => !Column.IsEditable;

        public Visibility LockVisibility => IsLocked ? Visibility.Visible : Visibility.Collapsed;

        public Brush Background => IsChanged ? ChangedBrush : Brushes.Transparent;

        public Brush ProblemBrush => HasProblem ? ProblemLine : Brushes.Transparent;

        public Brush Foreground => IsLocked ? LockedText : IsChanged ? ChangedText : TextBrush;

        public string Tip => Problem ?? (IsLocked && Column.Source == ColumnSource.PanelReadOnly ? "Set at the panel or in RPS" : ProgrammingText.Detail(Column, Value, _page.Names));

        /// <summary>The choices of an in-cell list, or null when the cell is typed into.</summary>
        public IReadOnlyList<ChoiceItem>? Options => _page.OptionsFor(Column) is IReadOnlyList<ProgrammingChoice> o ? ChoiceItem.From(o) : null;

        internal void Refresh() => Raise(string.Empty);

        private static Brush Frozen(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>One row of the table on screen.</summary>
    public sealed class ProgrammingRowViewModel : ObservableObject
    {
        private readonly ProgrammingViewModel _page;

        internal ProgrammingRowViewModel(ProgrammingViewModel page, ProgrammingTableInfo info, int number)
        {
            _page = page;
            Table = info.Table;
            Number = number;
            Cells = info.Columns.Select(c => new ProgrammingCellViewModel(page, info.Table, number, c)).ToList();
        }

        public ProgrammingTable Table { get; }

        public int Number { get; }

        public string NumberText => Number.ToString(CultureInfo.InvariantCulture);

        public IReadOnlyList<ProgrammingCellViewModel> Cells { get; }

        public bool IsAdded => _page.Draft?.IsAdded(Table, Number) == true;

        public bool IsRemoved => _page.Draft?.IsRemoved(Table, Number) == true;

        public double RowOpacity => IsRemoved ? 0.45 : 1;

        public string NumberNote => IsAdded ? "New" : IsRemoved ? "Removed" : string.Empty;

        /// <summary>Whether the row holds the filter's words in its number or any cell.</summary>
        public bool Matches(string filter) =>
            filter.Length == 0 || NumberText == filter || Cells.Any(c => c.Display.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);

        internal void Refresh()
        {
            foreach (ProgrammingCellViewModel cell in Cells) cell.Refresh();
            Raise(nameof(IsAdded));
            Raise(nameof(IsRemoved));
            Raise(nameof(RowOpacity));
            Raise(nameof(NumberNote));
        }
    }

    /// <summary>A toggle in an editor: a day, a choice, an area.</summary>
    public sealed class ToggleItem : ObservableObject
    {
        private bool _isOn;

        public ToggleItem(string value, string label, bool isOn)
        {
            Value = value;
            Label = label;
            _isOn = isOn;
        }

        public string Value { get; }

        public string Label { get; }

        public bool IsOn
        {
            get => _isOn;
            set => Set(ref _isOn, value);
        }
    }

    /// <summary>One area's authority level in the editor.</summary>
    public sealed class LevelItem : ObservableObject
    {
        private string _selected;

        public LevelItem(int area, string areaName, IReadOnlyList<ChoiceItem> choices, int level)
        {
            Area = area;
            AreaName = areaName;
            Choices = choices;
            _selected = level.ToString(CultureInfo.InvariantCulture);
        }

        public int Area { get; }

        public string AreaName { get; }

        public IReadOnlyList<ChoiceItem> Choices { get; }

        public string Selected
        {
            get => _selected;
            set => Set(ref _selected, value);
        }

        public int Level => int.TryParse(_selected, out int n) ? n : 0;
    }

    /// <summary>A date in a holiday list editor.</summary>
    public sealed class DateItem
    {
        public DateItem(int month, int day, Action<DateItem> remove)
        {
            Month = month;
            Day = day;
            Remove = new RelayCommand(() => remove(this));
        }

        public int Month { get; }

        public int Day { get; }

        public string Label => CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(Month) + " " + Day;

        public ICommand Remove { get; }
    }

    /// <summary>
    /// The box a cell is edited in when its value is more than a word: days, choices, areas, levels per area,
    /// holiday dates, or a new passcode (typed twice, never shown).
    /// </summary>
    public sealed class CellEditorViewModel : ObservableObject
    {
        private ProgrammingCellViewModel? _cell;
        private bool _isOpen;
        private string _title = string.Empty;
        private string _problem = string.Empty;
        private string _newMonth = "1";
        private string _newDay = string.Empty;
        private string _secret = string.Empty;
        private string _secretAgain = string.Empty;
        private readonly Action<ProgrammingCellViewModel, string> _save;

        internal CellEditorViewModel(Action<ProgrammingCellViewModel, string> save)
        {
            _save = save;
            Save = new RelayCommand(DoSave);
            Cancel = new RelayCommand(Close);
            AddDate = new RelayCommand(DoAddDate);
            AllOn = new RelayCommand(() => { foreach (ToggleItem t in Toggles) t.IsOn = true; });
            AllOff = new RelayCommand(() => { foreach (ToggleItem t in Toggles) t.IsOn = false; });
        }

        public bool IsOpen
        {
            get => _isOpen;
            private set => Set(ref _isOpen, value);
        }

        public string Title
        {
            get => _title;
            private set => Set(ref _title, value);
        }

        public string Subtitle { get; private set; } = string.Empty;

        public ColumnKind Kind { get; private set; }

        public bool IsToggles => _cell != null && (Kind == ColumnKind.Days || Kind == ColumnKind.Flags || Kind == ColumnKind.Areas);

        public bool IsLevels => Kind == ColumnKind.AreaLevels;

        public bool IsDates => Kind == ColumnKind.Dates;

        public bool IsSecret => Kind == ColumnKind.Secret;

        /// <summary>Flags are a long list read top to bottom; days and areas sit in a row.</summary>
        public bool TogglesAsList => Kind == ColumnKind.Flags;

        public ObservableCollection<ToggleItem> Toggles { get; } = new ObservableCollection<ToggleItem>();

        public ObservableCollection<LevelItem> Levels { get; } = new ObservableCollection<LevelItem>();

        public ObservableCollection<DateItem> Dates { get; } = new ObservableCollection<DateItem>();

        public IReadOnlyList<ChoiceItem> MonthChoices { get; } =
            Enumerable.Range(1, 12).Select(m => new ChoiceItem(m.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m))).ToList();

        public string NewMonth
        {
            get => _newMonth;
            set => Set(ref _newMonth, value);
        }

        public string NewDay
        {
            get => _newDay;
            set => Set(ref _newDay, value);
        }

        public string Problem
        {
            get => _problem;
            private set
            {
                if (Set(ref _problem, value)) Raise(nameof(HasProblem));
            }
        }

        public bool HasProblem => _problem.Length > 0;

        public ICommand Save { get; }

        public ICommand Cancel { get; }

        public ICommand AddDate { get; }

        public ICommand AllOn { get; }

        public ICommand AllOff { get; }

        /// <summary>The passcode boxes cannot be bound; the view hands their text over as it is typed.</summary>
        public void SetSecret(string first, string again)
        {
            _secret = first ?? string.Empty;
            _secretAgain = again ?? string.Empty;
        }

        internal void Open(ProgrammingCellViewModel cell, string rowTitle, ProgrammingNames names, ProgrammingSchema.Limits limits, IReadOnlyList<ProgrammingChoice>? flagChoices)
        {
            _cell = cell;
            Kind = cell.Column.Kind;
            Title = rowTitle + " · " + cell.Column.Label;
            Subtitle = Kind == ColumnKind.Secret ? "Type the new passcode twice. It goes to the panel when the changes are sent and is never shown or kept." : string.Empty;
            Problem = string.Empty;
            Toggles.Clear();
            Levels.Clear();
            Dates.Clear();
            _secret = _secretAgain = string.Empty;
            NewDay = string.Empty;
            string value = cell.Value;

            switch (Kind)
            {
                case ColumnKind.Days:
                    var days = new HashSet<string>(value.Split(','));
                    foreach (string d in ProgrammingSchema.DayNames) Toggles.Add(new ToggleItem(d, d, days.Contains(d)));
                    break;
                case ColumnKind.Flags:
                    var on = new HashSet<string>(value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
                    foreach (ProgrammingChoice c in flagChoices ?? Array.Empty<ProgrammingChoice>()) Toggles.Add(new ToggleItem(c.Value, c.Label, on.Contains(c.Value)));
                    break;
                case ColumnKind.Areas:
                    var picked = new HashSet<string>(value.Split(','));
                    if (cell.Column.Key == "holidays")
                    {
                        for (int i = 1; i <= Math.Max(1, cell.Column.Max); i++) Toggles.Add(new ToggleItem(i.ToString(CultureInfo.InvariantCulture), "List " + i, picked.Contains(i.ToString(CultureInfo.InvariantCulture))));
                    }
                    else
                    {
                        foreach (int a in AreaNumbers(names, value)) Toggles.Add(new ToggleItem(a.ToString(CultureInfo.InvariantCulture), names.AreaShort(a), picked.Contains(a.ToString(CultureInfo.InvariantCulture))));
                    }

                    break;
                case ColumnKind.AreaLevels:
                    var levels = ProgrammingText.Pairs(value).ToDictionary(p => p.Area, p => p.Level);
                    var choices = new[] { new ChoiceItem("0", "No Access") }
                        .Concat(Enumerable.Range(1, Math.Max(1, limits.AuthorityLevels)).Select(l => new ChoiceItem(l.ToString(CultureInfo.InvariantCulture), l + " · " + names.Level(l)))).ToList();
                    foreach (int a in AreaNumbers(names, string.Join(",", levels.Keys)))
                    {
                        Levels.Add(new LevelItem(a, names.Area(a), choices, levels.TryGetValue(a, out int l) ? l : 0));
                    }

                    break;
                case ColumnKind.Dates:
                    foreach (string d in value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (ProgrammingSchema.TryMonthDay(d, out int m, out int day)) Dates.Add(new DateItem(m, day, RemoveDate));
                    }

                    break;
            }

            Raise(string.Empty);
            IsOpen = true;
        }

        /// <summary>The areas an editor lists: those the panel has names for, plus any already in the value.</summary>
        private static IEnumerable<int> AreaNumbers(ProgrammingNames names, string value)
        {
            var numbers = new SortedSet<int>(names.Areas.Keys);
            foreach (string s in value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) if (int.TryParse(s, out int n)) numbers.Add(n);
            if (numbers.Count == 0) numbers.Add(1);
            return numbers;
        }

        private void RemoveDate(DateItem item) => Dates.Remove(item);

        private void DoAddDate()
        {
            if (!int.TryParse(NewMonth, out int m) || !int.TryParse(NewDay, out int d) || !ProgrammingSchema.TryMonthDay(m + "-" + d, out _, out _))
            {
                Problem = "Choose a month and type a day that month has.";
                return;
            }

            if (Dates.Any(x => x.Month == m && x.Day == d)) return;
            var all = Dates.Select(x => (x.Month, x.Day)).Concat(new[] { (m, d) }).OrderBy(x => x.Item1).ThenBy(x => x.Item2).ToList();
            Dates.Clear();
            foreach (var x in all) Dates.Add(new DateItem(x.Item1, x.Item2, RemoveDate));
            NewDay = string.Empty;
            Problem = string.Empty;
        }

        private void DoSave()
        {
            if (_cell == null) return;
            string value;
            switch (Kind)
            {
                case ColumnKind.Days:
                    value = ProgrammingText.DaysValue(Toggles.Where(t => t.IsOn).Select(t => t.Value));
                    break;
                case ColumnKind.Flags:
                    value = string.Join(",", Toggles.Where(t => t.IsOn).Select(t => t.Value));
                    break;
                case ColumnKind.Areas:
                    value = ProgrammingText.NumbersValue(Toggles.Where(t => t.IsOn).Select(t => int.Parse(t.Value, CultureInfo.InvariantCulture)));
                    break;
                case ColumnKind.AreaLevels:
                    value = ProgrammingText.AreaLevelsValue(Levels.Select(l => (l.Area, l.Level)));
                    break;
                case ColumnKind.Dates:
                    value = ProgrammingText.DatesValue(Dates.Select(x => (x.Month, x.Day)));
                    break;
                case ColumnKind.Secret:
                    if (_secret != _secretAgain)
                    {
                        Problem = "The two passcodes are not the same.";
                        return;
                    }

                    value = _secret;
                    break;
                default:
                    return;
            }

            string? problem = _cell.Column.Problem(value);
            if (problem != null && !(Kind == ColumnKind.Secret && value.Length == 0))
            {
                Problem = problem;
                return;
            }

            _save(_cell, value);
            Close();
        }

        public void Close()
        {
            // A passcode typed and not saved goes with the box.
            _secret = _secretAgain = string.Empty;
            _cell = null;
            IsOpen = false;
        }
    }

    /// <summary>One line of the Review and Send list.</summary>
    public sealed class ReviewItem : ObservableObject
    {
        private static readonly Brush DoneBrush = Frozen("#7FB77E");
        private static readonly Brush RefusedBrush = Frozen("#E8B814");
        private string _result = string.Empty;
        private bool _done;

        public ReviewItem(ProgrammingEdit edit, string what, string now, string after)
        {
            Edit = edit;
            What = what;
            Now = now;
            After = after;
        }

        public ProgrammingEdit Edit { get; }

        public string What { get; }

        public string Now { get; }

        public string After { get; }

        public string Result
        {
            get => _result;
            private set => Set(ref _result, value);
        }

        public bool HasResult => _result.Length > 0;

        public Brush ResultBrush => _done ? DoneBrush : RefusedBrush;

        internal void SetResult(bool done, string? refusal)
        {
            _done = done;
            Result = done ? "Done" : refusal ?? "Not taken";
            Raise(nameof(HasResult));
            Raise(nameof(ResultBrush));
        }

        private static Brush Frozen(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>The list of what is about to be sent, then what became of each change.</summary>
    public sealed class ReviewViewModel : ObservableObject
    {
        private readonly ProgrammingViewModel _page;
        private bool _isOpen;
        private bool _isSending;
        private bool _isDone;
        private string _summary = string.Empty;
        private string _error = string.Empty;

        internal ReviewViewModel(ProgrammingViewModel page)
        {
            _page = page;
            Send = new RelayCommand(async () => await SendAsync());
            Close = new RelayCommand(() => IsOpen = false);
        }

        public bool IsOpen
        {
            get => _isOpen;
            private set => Set(ref _isOpen, value);
        }

        public string Title { get; private set; } = string.Empty;

        public ObservableCollection<ReviewItem> Items { get; } = new ObservableCollection<ReviewItem>();

        public ObservableCollection<string> Problems { get; } = new ObservableCollection<string>();

        public bool HasProblems => Problems.Count > 0;

        public bool CanSend => !_isSending && !_isDone && Problems.Count == 0 && Items.Count > 0 && _page.MayConfigure;

        public bool IsSending
        {
            get => _isSending;
            private set
            {
                if (Set(ref _isSending, value)) Raise(nameof(CanSend));
            }
        }

        public bool IsDone
        {
            get => _isDone;
            private set
            {
                if (Set(ref _isDone, value))
                {
                    Raise(nameof(CanSend));
                    Raise(nameof(IsAsking));
                }
            }
        }

        public bool IsAsking => !_isDone;

        public string Summary
        {
            get => _summary;
            private set => Set(ref _summary, value);
        }

        public string Error
        {
            get => _error;
            private set
            {
                if (Set(ref _error, value)) Raise(nameof(HasError));
            }
        }

        public bool HasError => _error.Length > 0;

        public string Note => "These go to the panel now; nothing else on it changes. Each change is logged in Activity with your name, and the panel is read back to confirm it.";

        public ICommand Send { get; }

        public ICommand Close { get; }

        internal void Open()
        {
            ProgrammingDraft? draft = _page.Draft;
            if (draft == null) return;
            Items.Clear();
            Problems.Clear();
            foreach (ProgrammingEdit edit in draft.Edits()) Items.Add(_page.Describe(edit));
            foreach (var p in draft.Problems()) Problems.Add(_page.Describe(p.Edit).What + ": " + p.Problem);
            Title = "Send " + (Items.Count == 1 ? "1 Change" : Items.Count + " Changes") + " to " + _page.PanelName;
            Summary = string.Empty;
            Error = string.Empty;
            IsDone = false;
            IsSending = false;
            Raise(string.Empty);
            IsOpen = true;
        }

        private async Task SendAsync()
        {
            // An async handler must not let anything escape: it would take the Smart Client down.
            try
            {
                ProgrammingDraft? draft = _page.Draft;
                IProgrammingService? service = _page.Service;
                if (!CanSend || draft == null || service == null) return;
                IsSending = true;
                Error = string.Empty;
                var request = draft.ToRequest(Guid.NewGuid().ToString("N"));
                ProgrammingChangeReply reply = await service.SendAsync(request, CancellationToken.None);
                int done = 0;
                for (int i = 0; i < reply.Results.Count && i < Items.Count; i++)
                {
                    Items[i].SetResult(reply.Results[i].Done, reply.Results[i].Refusal);
                    if (reply.Results[i].Done) done++;
                }

                draft.Apply(reply);
                Summary = done == Items.Count ? (done == 1 ? "Confirmed by the panel." : "All " + done + " confirmed by the panel.")
                    : done + " of " + Items.Count + " confirmed by the panel. The others are still in the table with the panel's reason.";
                IsDone = true;
            }
            catch (Exception ex)
            {
                Error = "Nothing could be sent: " + ex.Message;
            }
            finally
            {
                IsSending = false;
            }
        }
    }

    /// <summary>
    /// A panel's programming, as tables an operator works through like a spreadsheet: one tab per table, the
    /// panel's values in the cells, changes held here until Review and Send. Columns the panel only reports
    /// are shown with a lock. Shown in the Workspace in place of the panel list.
    /// </summary>
    public sealed class ProgrammingViewModel : ObservableObject
    {
        private readonly Dictionary<Guid, ProgrammingDraft> _drafts = new Dictionary<Guid, ProgrammingDraft>();
        private readonly Dictionary<ProgrammingTable, List<ProgrammingRowViewModel>> _rowsByTable = new Dictionary<ProgrammingTable, List<ProgrammingRowViewModel>>();
        private readonly ProgrammingSchema.Limits _limits = ProgrammingSchema.Limits.B9512G;
        private IReadOnlyList<ProgrammingTableInfo> _tables;
        private IProgrammingService? _service;
        private SynchronizationContext? _context;
        private IReadOnlyDictionary<int, string>? _siteAreas;
        private ProgrammingDraft? _draft;
        private ProgrammingTabViewModel? _current;
        private bool _isOpen;
        private bool _isLoading;
        private bool _isPlanning;
        private string _filter = string.Empty;
        private string _status = string.Empty;
        private string _notRead = string.Empty;
        private IReadOnlyList<ProgrammingRowViewModel> _rows = Array.Empty<ProgrammingRowViewModel>();
        private IReadOnlyList<ProgrammingColumnViewModel> _columns = Array.Empty<ProgrammingColumnViewModel>();

        public ProgrammingViewModel()
        {
            _tables = ProgrammingSchema.Tables(_limits);
            Tabs = _tables.Select(t => new ProgrammingTabViewModel(t, PickTab)).ToList();
            Editor = new CellEditorViewModel((cell, value) => SetValue(cell, value));
            Review = new ReviewViewModel(this);
            Plan = new PointPlanViewModel(UsePlan, () => IsPlanning = false);
            Back = new RelayCommand(Close);
            Discard = new RelayCommand(() => _draft?.Discard());
            ReviewAndSend = new RelayCommand(() => { if (HasChanges) Review.Open(); });
            AddRow = new RelayCommand(DoAddRow);
            RemoveRow = new RelayCommand(p => DoRemoveRow(p as ProgrammingRowViewModel));
            OpenPlan = new RelayCommand(DoOpenPlan);
            Reload = new RelayCommand(async () => await LoadAsync());
        }

        public IProgrammingService? Service
        {
            get => _service;
            set
            {
                if (ReferenceEquals(_service, value)) return;
                if (_service != null) _service.SheetChanged -= OnSheetChanged;
                _service = value;
                if (_service != null) _service.SheetChanged += OnSheetChanged;
                Raise(nameof(MayConfigure));
                Raise(nameof(CanEdit));
                if (_service == null) Close();
            }
        }

        /// <summary>The signed-in role may change programming. Without it the tables are only looked at.</summary>
        public bool MayConfigure => _service?.MayConfigure == true;

        public bool CanEdit => MayConfigure && _draft != null && !_isLoading;

        public bool IsOpen
        {
            get => _isOpen;
            private set => Set(ref _isOpen, value);
        }

        public Guid PanelId { get; private set; }

        public string PanelName { get; private set; } = string.Empty;

        public string Title => PanelName + " · Programming";

        public IReadOnlyList<ProgrammingTabViewModel> Tabs { get; }

        public ProgrammingTabViewModel? CurrentTab => _current;

        public ProgrammingTable CurrentTable => _current?.Info.Table ?? ProgrammingTable.Areas;

        /// <summary>The columns of the table on screen, in order (the row number comes first and is not one of them).</summary>
        public IReadOnlyList<ProgrammingColumnViewModel> Columns
        {
            get => _columns;
            private set => Set(ref _columns, value);
        }

        /// <summary>The rows of the table on screen that match the filter.</summary>
        public IReadOnlyList<ProgrammingRowViewModel> Rows
        {
            get => _rows;
            private set
            {
                if (Set(ref _rows, value)) Raise(nameof(IsTableEmpty));
            }
        }

        public bool IsTableEmpty => _rows.Count == 0 && !_isLoading && _draft != null;

        public string EmptyText => _filter.Length > 0 ? "Nothing in this table matches the filter." : "The panel has nothing in this table.";

        public string RowLabel => _current?.Info.RowLabel ?? "Row";

        public bool CanAddRows => _current?.Info.CanAdd == true && CanEdit;

        public string AddRowLabel => "Add " + RowLabel;

        public string RemoveRowLabel => "Remove " + RowLabel;

        public bool IsPointsTable => CurrentTable == ProgrammingTable.Points;

        public string Filter
        {
            get => _filter;
            set
            {
                if (Set(ref _filter, value ?? string.Empty))
                {
                    ShowRows();
                    Raise(nameof(EmptyText));
                    Raise(nameof(HasNoFilter));
                }
            }
        }

        /// <summary>The filter box is empty, so its hint shows.</summary>
        public bool HasNoFilter => _filter.Length == 0;

        public ProgrammingDraft? Draft => _draft;

        public ProgrammingNames Names { get; private set; } = ProgrammingNames.None;

        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (Set(ref _isLoading, value))
                {
                    Raise(nameof(CanEdit));
                    Raise(nameof(IsTableEmpty));
                }
            }
        }

        /// <summary>Said when the panel's programming is not there to show (not read yet, or the Event Server could not be asked).</summary>
        public string NotReadText
        {
            get => _notRead;
            private set
            {
                if (Set(ref _notRead, value)) Raise(nameof(IsNotRead));
            }
        }

        public bool IsNotRead => _notRead.Length > 0;

        public bool HasSheet => _draft != null;

        public string ReadAtText { get; private set; } = string.Empty;

        /// <summary>A short line beside the bottom bar: why a cell cannot be changed, or what was just done.</summary>
        public string Status
        {
            get => _status;
            private set => Set(ref _status, value);
        }

        public bool HasChanges => _draft != null && !_draft.IsEmpty;

        public string ChangesText
        {
            get
            {
                if (_draft == null || _draft.IsEmpty) return "Everything matches the panel";
                var edits = _draft.Edits();
                var where = edits.GroupBy(e => e.Table).Select(g => Info(g.Key).Label + " " + string.Join(", ", g.Select(e => e.Row).Distinct().Take(6)) + (g.Select(e => e.Row).Distinct().Count() > 6 ? "…" : string.Empty));
                int problems = _draft.Problems().Count;
                return (edits.Count == 1 ? "1 change" : edits.Count + " changes") + " not sent · " + string.Join(" · ", where)
                    + (problems > 0 ? " · " + (problems == 1 ? "1 needs fixing" : problems + " need fixing") : string.Empty);
            }
        }

        public string KeysHint => "Ctrl+Tab next table · Tab next cell · Enter or F2 edit · Esc cancel · Ctrl+D fill down · Ctrl+V paste from a spreadsheet";

        public string ReadOnlyNote => MayConfigure ? string.Empty : "Your role can look at programming but not change it (it needs Configure).";

        public bool HasReadOnlyNote => !MayConfigure && _draft != null;

        public CellEditorViewModel Editor { get; }

        public ReviewViewModel Review { get; }

        public PointPlanViewModel Plan { get; }

        public bool IsPlanning
        {
            get => _isPlanning;
            private set
            {
                if (Set(ref _isPlanning, value)) Raise(nameof(IsTables));
            }
        }

        public bool IsTables => !_isPlanning;

        public ICommand Back { get; }

        public ICommand Discard { get; }

        public ICommand ReviewAndSend { get; }

        public ICommand AddRow { get; }

        public ICommand RemoveRow { get; }

        public ICommand OpenPlan { get; }

        public ICommand Reload { get; }

        /// <summary>Clock for "read N minutes ago"; replaceable for the preview.</summary>
        public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

        /// <summary>The site's area names, used until the panel's own are read.</summary>
        public void SetSiteAreas(IReadOnlyDictionary<int, string>? areas) => _siteAreas = areas;

        /// <summary>Opens a panel's programming on the first table (or the one given).</summary>
        public void Open(Guid panelId, string panelName, ProgrammingTable? table = null)
        {
            _context = SynchronizationContext.Current;
            PanelId = panelId;
            PanelName = panelName;
            IsPlanning = false;
            Editor.Close();
            _filter = string.Empty;
            Raise(nameof(Filter));
            Raise(nameof(Title));
            PickTab(Tabs.First(t => t.Info.Table == (table ?? ProgrammingTable.Points)));
            IsOpen = true;
            _ = LoadAsync();
        }

        public void Close()
        {
            Editor.Close();
            IsPlanning = false;
            IsOpen = false;
        }

        /// <summary>Moves to the next (or, with -1, the previous) table, wrapping round.</summary>
        public void NextTab(int step)
        {
            int i = _current == null ? 0 : Tabs.ToList().IndexOf(_current);
            int n = Tabs.Count;
            PickTab(Tabs[((i + step) % n + n) % n]);
        }

        public void ShowTable(ProgrammingTable table) => PickTab(Tabs.First(t => t.Info.Table == table));

        private ProgrammingTableInfo Info(ProgrammingTable table) => _tables.First(t => t.Table == table);

        private async Task LoadAsync()
        {
            try
            {
                if (_service == null) return;
                Guid panel = PanelId;
                IsLoading = true;
                Status = string.Empty;
                ProgrammingSheet? sheet = await _service.GetSheetAsync(panel, CancellationToken.None);
                if (panel != PanelId) return;
                if (sheet == null)
                {
                    NotReadText = "The Event Server has not read this panel's programming yet. It is read when the panel connects and every hour after.";
                    SetDraft(null);
                    return;
                }

                NotReadText = string.Empty;
                if (_drafts.TryGetValue(panel, out ProgrammingDraft? draft)) draft.Rebase(sheet);
                else _drafts[panel] = draft = new ProgrammingDraft(sheet, _tables);
                SetDraft(draft);
            }
            catch (Exception ex)
            {
                NotReadText = "The programming could not be fetched from the Event Server: " + ex.Message;
                SetDraft(null);
            }
            finally
            {
                IsLoading = false;
            }
        }

        private void OnSheetChanged(object? sender, Guid panelId)
        {
            if (panelId != PanelId || !_isOpen) return;
            void Again() => _ = LoadAsync();
            if (_context != null) _context.Post(_ => Again(), null);
            else Again();
        }

        private void SetDraft(ProgrammingDraft? draft)
        {
            if (_draft != null) _draft.Changed -= OnDraftChanged;
            _draft = draft;
            if (_draft != null) _draft.Changed += OnDraftChanged;
            Names = _draft == null ? ProgrammingNames.None : ProgrammingNames.From(_draft.Sheet, _siteAreas);
            ReadAtText = _draft?.Sheet.ReadAt is DateTimeOffset at ? "Read from the panel " + Ago(at) : string.Empty;
            _rowsByTable.Clear();
            _options.Clear();
            foreach (ProgrammingTabViewModel tab in Tabs)
            {
                int count = _draft?.Sheet.Rows(tab.Info.Table).Count ?? 0;
                tab.CountText = _draft == null ? string.Empty : count.ToString(CultureInfo.InvariantCulture);
            }

            BuildColumns();
            ShowRows();
            Raise(string.Empty);
        }

        private string Ago(DateTimeOffset at)
        {
            TimeSpan age = Clock() - at;
            if (age < TimeSpan.FromMinutes(1)) return "just now";
            if (age < TimeSpan.FromHours(1)) return (int)age.TotalMinutes + (age.TotalMinutes < 2 ? " minute ago" : " minutes ago");
            if (age < TimeSpan.FromDays(1)) return (int)age.TotalHours + (age.TotalHours < 2 ? " hour ago" : " hours ago");
            return "on " + at.ToLocalTime().ToString("MMM d", CultureInfo.InvariantCulture);
        }

        private void OnDraftChanged(object? sender, ProgrammingDraft.CellKey? key)
        {
            if (key is ProgrammingDraft.CellKey k && k.Column != null)
            {
                if (_rowsByTable.TryGetValue(k.Table, out var rows))
                {
                    rows.FirstOrDefault(r => r.Number == k.Row)?.Cells.FirstOrDefault(c => c.Column.Key == k.Column)?.Refresh();
                }
            }
            else
            {
                // Rows added or removed, a reply, a fresh read: the rows are laid out again.
                _rowsByTable.Clear();
                foreach (ProgrammingTabViewModel tab in Tabs) tab.CountText = (_draft?.Sheet.Rows(tab.Info.Table).Count ?? 0).ToString(CultureInfo.InvariantCulture);
                ShowRows();
            }

            Raise(nameof(HasChanges));
            Raise(nameof(ChangesText));
        }

        private void PickTab(ProgrammingTabViewModel tab)
        {
            if (ReferenceEquals(tab, _current) && _columns.Count > 0) return;
            if (_current != null) _current.IsCurrent = false;
            _current = tab;
            tab.IsCurrent = true;
            _filter = string.Empty;
            IsPlanning = false;
            BuildColumns();
            ShowRows();
            Raise(nameof(Filter));
            Raise(nameof(CurrentTab));
            Raise(nameof(CurrentTable));
            Raise(nameof(RowLabel));
            Raise(nameof(CanAddRows));
            Raise(nameof(AddRowLabel));
            Raise(nameof(RemoveRowLabel));
            Raise(nameof(IsPointsTable));
            Raise(nameof(EmptyText));
        }

        private void BuildColumns()
        {
            if (_current == null)
            {
                Columns = Array.Empty<ProgrammingColumnViewModel>();
                return;
            }

            Columns = _current.Info.Columns.Select((c, i) => new ProgrammingColumnViewModel(i, c) { UsesChoices = OptionsFor(c) != null && !ProgrammingText.NeedsEditor(c) }).ToList();
        }

        private void ShowRows()
        {
            if (_draft == null || _current == null)
            {
                Rows = Array.Empty<ProgrammingRowViewModel>();
                return;
            }

            ProgrammingTableInfo info = _current.Info;
            if (!_rowsByTable.TryGetValue(info.Table, out var all))
            {
                var numbers = _draft.Sheet.Rows(info.Table).Select(r => r.Number)
                    .Concat(_draft.Edits().Where(e => e.Table == info.Table && e.IsAddRow).Select(e => e.Row))
                    .Distinct().OrderBy(n => n);
                all = numbers.Select(n => new ProgrammingRowViewModel(this, info, n)).ToList();
                _rowsByTable[info.Table] = all;
            }

            string filter = _filter.Trim();
            Rows = filter.Length == 0 ? all : all.Where(r => r.Matches(filter)).ToList();
        }

        private readonly Dictionary<string, IReadOnlyList<ProgrammingChoice>?> _options = new Dictionary<string, IReadOnlyList<ProgrammingChoice>?>();

        internal IReadOnlyList<ProgrammingChoice>? OptionsFor(ProgrammingColumn column)
        {
            if (!_options.TryGetValue(column.Key + "|" + column.Kind, out var options))
            {
                options = ProgrammingText.Options(column, Names, _limits);
                _options[column.Key + "|" + column.Kind] = options;
            }

            return options;
        }

        /// <summary>The choices of a Flags column: its own, else every value the panel's rows use.</summary>
        private IReadOnlyList<ProgrammingChoice> FlagChoices(ProgrammingColumn column)
        {
            if (column.Choices != null) return column.Choices;
            return (_draft?.Sheet.Rows(CurrentTable) ?? Array.Empty<ProgrammingRow>())
                .SelectMany(r => r.Cell(column.Key).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                .Select(v => v.Trim()).Where(v => v.Length > 0).Distinct()
                .Select(v => new ProgrammingChoice(v, v)).ToList();
        }

        /// <summary>The row's words for a review line or a box title: "Point 14 (Kitchen)".</summary>
        internal string RowTitle(ProgrammingTable table, int row)
        {
            ProgrammingTableInfo info = Info(table);
            string name = info.Column("name") != null && _draft != null ? _draft.Value(table, row, "name").Trim() : string.Empty;
            return info.RowLabel + " " + row + (name.Length > 0 ? " (" + name + ")" : string.Empty);
        }

        internal ReviewItem Describe(ProgrammingEdit edit)
        {
            ProgrammingTableInfo info = Info(edit.Table);
            if (edit.Column == null)
            {
                return new ReviewItem(edit, RowTitle(edit.Table, edit.Row), edit.IsAddRow ? "—" : "In the panel", edit.IsAddRow ? "Added" : "Removed");
            }

            ProgrammingColumn column = info.Column(edit.Column)!;
            string now = column.Kind == ColumnKind.Secret ? "••••••" : edit.Before == null ? "—" : ProgrammingText.Display(column, edit.Before, Names);
            string after = column.Kind == ColumnKind.Secret ? "New Passcode" : ProgrammingText.Display(column, edit.After, Names);
            return new ReviewItem(edit, RowTitle(edit.Table, edit.Row) + " · " + column.Label, now, after);
        }

        /// <summary>Whether a cell can be changed here, and if not, why (shown in the status line).</summary>
        public bool CanChange(ProgrammingCellViewModel cell)
        {
            if (!MayConfigure)
            {
                Status = "Your role can look at programming but not change it.";
                return false;
            }

            if (cell.IsLocked)
            {
                Status = cell.Column.Label + " is set at the panel or in RPS.";
                return false;
            }

            if (_draft?.IsRemoved(cell.Table, cell.Row) == true)
            {
                Status = RowTitle(cell.Table, cell.Row) + " is being removed.";
                return false;
            }

            Status = string.Empty;
            return true;
        }

        /// <summary>Opens the box a cell is edited in (days, levels, a passcode…).</summary>
        public void OpenEditor(ProgrammingCellViewModel cell)
        {
            if (!CanChange(cell)) return;
            Editor.Open(cell, RowTitle(cell.Table, cell.Row), Names, _limits, cell.Column.Kind == ColumnKind.Flags ? FlagChoices(cell.Column) : null);
        }

        /// <summary>What was typed into a cell.</summary>
        public void Commit(ProgrammingCellViewModel cell, string? typed)
        {
            if (!CanChange(cell)) return;
            SetValue(cell, ProgrammingText.Parse(cell.Column, typed, Names));
        }

        /// <summary>What was picked from a cell's list (a value, not a label).</summary>
        public void CommitValue(ProgrammingCellViewModel cell, string? value)
        {
            if (value == null || !CanChange(cell)) return;
            SetValue(cell, value);
        }

        private void SetValue(ProgrammingCellViewModel cell, string value)
        {
            if (_draft == null) return;
            _draft.Set(cell.Table, cell.Row, cell.Column.Key, value);
            if (cell.Column.Key == "name") _options.Clear();
        }

        /// <summary>
        /// Pastes cells copied from a spreadsheet, starting at a cell: each pasted row goes to the next row on
        /// screen, each pasted cell to the next column. Cells that cannot be changed here are skipped and counted.
        /// </summary>
        public void Paste(int rowIndex, int columnIndex, string? text)
        {
            if (!MayConfigure || _draft == null) return;
            var grid = ProgrammingText.SplitPaste(text);
            int changed = 0, skipped = 0;
            for (int r = 0; r < grid.Count && rowIndex + r < _rows.Count; r++)
            {
                for (int c = 0; c < grid[r].Length && columnIndex + c < _columns.Count; c++)
                {
                    ProgrammingCellViewModel cell = _rows[rowIndex + r].Cells[columnIndex + c];
                    if (cell.IsLocked || cell.Column.Kind == ColumnKind.Secret || _draft.IsRemoved(cell.Table, cell.Row))
                    {
                        skipped++;
                        continue;
                    }

                    SetValue(cell, ProgrammingText.Parse(cell.Column, grid[r][c], Names));
                    changed++;
                }
            }

            Status = "Pasted " + changed + (changed == 1 ? " cell" : " cells") + (skipped > 0 ? "; " + skipped + " that cannot be changed here were left as they are" : string.Empty) + ".";
        }

        /// <summary>Gives every selected cell of a column the value of the topmost selected cell of that column.</summary>
        public void FillDown(IEnumerable<(int RowIndex, int ColumnIndex)> selected)
        {
            if (!MayConfigure || _draft == null) return;
            int changed = 0;
            foreach (var column in selected.GroupBy(s => s.ColumnIndex))
            {
                var rows = column.Select(s => s.RowIndex).Distinct().OrderBy(i => i).ToList();
                if (rows.Count < 2 || column.Key < 0 || column.Key >= _columns.Count) continue;
                ProgrammingCellViewModel top = _rows[rows[0]].Cells[column.Key];
                if (top.IsLocked || top.Column.Kind == ColumnKind.Secret) continue;
                foreach (int i in rows.Skip(1))
                {
                    ProgrammingCellViewModel cell = _rows[i].Cells[column.Key];
                    if (_draft.IsRemoved(cell.Table, cell.Row)) continue;
                    SetValue(cell, top.Value);
                    changed++;
                }
            }

            Status = changed == 0 ? "Select cells in a column, the first holding the value, then press Ctrl+D." : "Filled " + changed + (changed == 1 ? " cell." : " cells.");
        }

        private void DoAddRow()
        {
            if (_draft == null || _current == null || !CanAddRows) return;
            int n = _draft.NextFreeRow(_current.Info.Table);
            if (_draft.AddRow(_current.Info.Table, n))
            {
                Filter = string.Empty;
                Status = RowLabel + " " + n + " added. Fill in its cells, then Review and Send.";
            }
        }

        private void DoRemoveRow(ProgrammingRowViewModel? row)
        {
            if (_draft == null || row == null || _current?.Info.CanAdd != true || !MayConfigure) return;
            bool wasRemoved = _draft.IsRemoved(row.Table, row.Number);
            if (_draft.RemoveRow(row.Table, row.Number))
            {
                Status = wasRemoved ? RowTitle(row.Table, row.Number) + " is kept." : RowTitle(row.Table, row.Number) + " will be removed when the changes are sent.";
            }
        }

        private void DoOpenPlan()
        {
            if (_draft == null) return;
            var areas = _draft.Sheet.Rows(ProgrammingTable.Areas).Select(r => (r.Number, r.Cell("name").Trim()))
                .Where(a => a.Item2.Length > 0).ToList();
            if (areas.Count == 0) areas = Names.Areas.Select(a => (a.Key, a.Value)).ToList();
            Plan.Start(areas);
            IsPlanning = true;
        }

        /// <summary>"Use These Numbers": the plan's names go into the Points table as changes, for points the panel has.</summary>
        private void UsePlan(PointPlan plan)
        {
            if (_draft == null) return;
            int set = 0, missing = 0;
            foreach (PlannedPoint p in plan.Points)
            {
                if (!_draft.RowExists(ProgrammingTable.Points, p.Point))
                {
                    missing++;
                    continue;
                }

                if (_draft.Set(ProgrammingTable.Points, p.Point, "name", p.Name)) set++;
            }

            IsPlanning = false;
            ShowTable(ProgrammingTable.Points);
            Status = "Names for " + set + (set == 1 ? " point" : " points") + " are in the table, not sent yet"
                + (missing > 0 ? "; " + missing + " planned points the panel does not have yet were left out" : string.Empty) + ".";
        }
    }
}
