using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Reports;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>One column or one bar of the report on screen, with the share of the chart it fills.</summary>
    public sealed class ReportBarViewModel
    {
        public ReportBarViewModel(ReportBar bar, double top)
        {
            Label = bar.Label;
            ValueText = bar.ValueText;
            Tip = bar.Tip;
            double share = top <= 0 ? 0 : Math.Max(0, Math.Min(1, bar.Value / top));
            Fill = new GridLength(share, GridUnitType.Star);
            Rest = new GridLength(1 - share, GridUnitType.Star);
            HasValue = bar.Value > 0;
        }

        public string Label { get; }

        public string ValueText { get; }

        public string Tip { get; }

        /// <summary>The part of the chart's height, or of the bar's room, that the value takes.</summary>
        public GridLength Fill { get; }

        public GridLength Rest { get; }

        public bool HasValue { get; }
    }

    /// <summary>
    /// The Reports section: one report at a time. A report is one large number, what it counts, a
    /// sentence or two, and a chart or a table of what is behind it. The Event Server works it out
    /// from the history and the incidents it keeps.
    /// </summary>
    public sealed class ReportsViewModel : ObservableObject
    {
        private const string AllPanels = "All Panels";

        /// <summary>A report on screen is asked for again after this long, so it does not go stale while it is looked at.</summary>
        private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(2);

        private readonly ChoiceViewModel _chartChoice;
        private readonly ChoiceViewModel _tableChoice;
        private List<Guid> _panelIds = new List<Guid>();
        private ReportKind _kind = ReportKind.AlarmSummary;
        private ReportRange _range = ReportRange.Last30Days;
        private Guid? _panelId;
        private Report? _report;
        private IReportSource? _source;
        private DateTimeOffset _loadedAt = DateTimeOffset.MinValue;
        private bool _asTable;
        private bool _isBusy;
        private bool _isShowing;
        private bool _stale = true;
        private int _asked;
        private string _error = string.Empty;

        public ReportsViewModel()
        {
            Groups = ReportCatalog.Groups.Select(g => new SectionViewModel(g, PickGroup)).ToList();
            _chartChoice = new ChoiceViewModel("Chart", () => SetTable(false)) { IsChosen = true };
            _tableChoice = new ChoiceViewModel("Table", () => SetTable(true));
            Forms = new[] { _chartChoice, _tableChoice };
            ShowGroup(ReportCatalog.Of(_kind).Group);
        }

        /// <summary>Where reports come from. Set by the shell; without it the page says there is nothing to ask.</summary>
        public IReportSource? Source
        {
            get => _source;
            set
            {
                _source = value;
                _stale = true;
                if (_isShowing) Load();
            }
        }

        public IReadOnlyList<SectionViewModel> Groups { get; }

        /// <summary>The reports of the group that is chosen.</summary>
        public ObservableCollection<ChoiceViewModel> Reports { get; } = new ObservableCollection<ChoiceViewModel>();

        public IReadOnlyList<ChoiceViewModel> Forms { get; }

        public IReadOnlyList<string> RangeChoices => ReportCatalog.RangeChoices;

        public ObservableCollection<string> PanelChoices { get; } = new ObservableCollection<string> { AllPanels };

        public ObservableCollection<ReportBarViewModel> Bars { get; } = new ObservableCollection<ReportBarViewModel>();

        public int SelectedRangeIndex
        {
            get => (int)_range;
            set
            {
                if (value < 0 || value > 2 || (int)_range == value) return;
                _range = (ReportRange)value;
                Raise();
                Load();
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
                Load();
            }
        }

        /// <summary>Only worth showing when there is more than one panel to choose between.</summary>
        public bool HasPanelChoice => _panelIds.Count > 1;

        public string Name => ReportCatalog.Of(_kind).Name;

        public bool HasReport => _report != null;

        public string Hero => _report?.Hero ?? string.Empty;

        public string Caption => _report?.Caption ?? string.Empty;

        public string Summary => _report?.Summary ?? string.Empty;

        public string Note => _report?.Note ?? string.Empty;

        public bool HasNote => Note.Length > 0;

        public string LabelHeading => _report?.LabelHeading ?? string.Empty;

        public string ValueHeading => _report?.ValueHeading ?? string.Empty;

        public bool IsColumns => _report != null && !_asTable && _report.Form == ReportForm.Columns;

        public bool IsBars => _report != null && !_asTable && _report.Form == ReportForm.Bars && _report.Bars.Count > 0;

        /// <summary>A report with a bar for each thing counted has nothing to draw when nothing was counted.</summary>
        public bool IsEmptyBars => _report != null && !_asTable && _report.Form == ReportForm.Bars && _report.Bars.Count == 0;

        public bool IsTable => _report != null && _asTable;

        /// <summary>
        /// The fuller table of a report whose lines carry several facts each: a user with their group
        /// and authority, a door with each thing done to it. Null for a report that is all in its bars.
        /// </summary>
        public ReportTable? Detail => _report?.Detail;

        /// <summary>The table of two columns the bars make, for a report without a fuller one.</summary>
        public bool IsPlainTable => IsTable && Detail == null;

        public bool IsDetailTable => IsTable && Detail != null;

        /// <summary>False for a report on how a panel is set up now, which no time range applies to. The page then offers none.</summary>
        public bool UsesRange => ReportCatalog.Of(_kind).CoversTime;

        /// <summary>The report on screen, for printing it. Null when there is none.</summary>
        public Report? Current => _report;

        /// <summary>True when the table, not the chart, is what is on screen.</summary>
        public bool AsTable => _asTable;

        /// <summary>The panel the report is for, as the panel choice names it.</summary>
        public string PanelText => SelectedPanelIndex > 0 && SelectedPanelIndex < PanelChoices.Count ? PanelChoices[SelectedPanelIndex] : AllPanels;

        /// <summary>The line under the page: how many reports there are, and where they come from.</summary>
        public string Footnote => ReportCatalog.All.Count + " reports in " + ReportCatalog.Groups.Count
            + " groups, worked out from what the Event Server has recorded and read. Access control reports appear here once a system is connected.";

        // The scale beside a column chart: the top, the middle, and nothing at the bottom line.
        public string AxisTop { get; private set; } = string.Empty;

        public string AxisMiddle { get; private set; } = string.Empty;

        // Under a column chart: its first, middle and last column, which is enough to read the rest by.
        public string FirstLabel => _report == null || _report.Bars.Count == 0 ? string.Empty : _report.Bars[0].Label;

        public string MiddleLabel => _report == null || _report.Bars.Count < 3 ? string.Empty : _report.Bars[_report.Bars.Count / 2].Label;

        public string LastLabel => _report == null || _report.Bars.Count < 2 ? string.Empty : _report.Bars[_report.Bars.Count - 1].Label;

        public bool IsBusy
        {
            get => _isBusy;
            private set => Set(ref _isBusy, value);
        }

        /// <summary>Why there is no report to show. Empty when there is one, or while the first is on its way.</summary>
        public string Error
        {
            get => _error;
            private set
            {
                if (Set(ref _error, value)) Raise(nameof(HasError));
            }
        }

        public bool HasError => _error.Length > 0;

        public bool CanExport => _report != null;

        /// <summary>The report on screen as a file a spreadsheet opens, or empty when there is none.</summary>
        public string CsvText => _report?.ToCsv() ?? string.Empty;

        /// <summary>A name for that file: the report and the day it was made.</summary>
        public string CsvFileName => _report == null ? string.Empty
            : _report.Name.Replace(' ', '-') + "-" + _report.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv";

        /// <summary>
        /// True while this section is the one on screen. Reports are only asked for while it is, and
        /// the one on screen is asked for again when the section is come back to after a while.
        /// </summary>
        public bool IsShowing
        {
            get => _isShowing;
            set
            {
                if (!Set(ref _isShowing, value) || !value) return;
                if (_stale || _report == null) Load();
            }
        }

        /// <summary>Takes the panels there are, for the panel choice.</summary>
        public void SetPanels(SiteSnapshot snapshot)
        {
            var ids = snapshot.Panels.Select(p => p.Id).ToList();
            var names = new[] { AllPanels }.Concat(snapshot.Panels.Select(p => p.Name)).ToList();
            _panelIds = ids;
            if (names.SequenceEqual(PanelChoices)) return;

            PanelChoices.Clear();
            foreach (string name in names) PanelChoices.Add(name);
            bool lost = _panelId != null && !ids.Contains(_panelId.Value);
            if (lost) _panelId = null;
            Raise(nameof(SelectedPanelIndex));
            Raise(nameof(HasPanelChoice));
            if (lost) Load();
        }

        /// <summary>Called as time passes: a report that has been on screen a while is brought up to date.</summary>
        public void Tick(DateTimeOffset now)
        {
            if (now - _loadedAt < RefreshEvery) return;
            if (_isShowing && !_isBusy) Load();
            else _stale = true;
        }

        /// <summary>Shows a report by its kind, as choosing it on the page does.</summary>
        public void Show(ReportKind kind)
        {
            _kind = kind;
            ShowGroup(ReportCatalog.Of(kind).Group);
            Raise(nameof(Name));
            Raise(nameof(UsesRange));
            Load();
        }

        private void PickGroup(string group)
        {
            // Choosing a group shows its first report.
            Show(ReportCatalog.All.First(e => e.Group == group).Kind);
        }

        private void ShowGroup(string group)
        {
            foreach (SectionViewModel g in Groups) g.IsCurrent = g.Name == group;

            List<ReportCatalog.Entry> wanted = ReportCatalog.All.Where(e => e.Group == group).ToList();
            if (!wanted.Select(e => e.Name).SequenceEqual(Reports.Select(r => r.Label)))
            {
                Reports.Clear();
                foreach (ReportCatalog.Entry entry in wanted) Reports.Add(new ChoiceViewModel(entry.Name, () => Show(entry.Kind)));
            }

            for (int i = 0; i < wanted.Count; i++) Reports[i].IsChosen = wanted[i].Kind == _kind;
        }

        private void SetTable(bool table)
        {
            _asTable = table;
            _chartChoice.IsChosen = !table;
            _tableChoice.IsChosen = table;
            Raise(string.Empty);
        }

        /// <summary>Asks for the chosen report. The answer to an earlier question is dropped when a newer one has been asked.</summary>
        private async void Load()
        {
            IReportSource? source = _source;
            if (!_isShowing)
            {
                _stale = true;
                return;
            }

            int asked = ++_asked;
            _stale = false;
            if (source == null)
            {
                Apply(null, "Reports are not connected here.");
                return;
            }

            IsBusy = true;
            Report? report = null;
            string error = string.Empty;
            try
            {
                report = await source.GetAsync(new ReportQuery(_kind, _range, _panelId), CancellationToken.None);
            }
            catch (Exception ex)
            {
                // An async void handler must not let anything escape: it would take the host application down.
                error = ex is InvalidOperationException && ex.Message.Length > 0 ? ex.Message : "The report could not be made. " + ex.Message;
            }

            if (asked != _asked) return;
            IsBusy = false;
            try
            {
                Apply(report, error);
            }
            catch (Exception ex)
            {
                // Nothing about putting a report on screen may escape either.
                _report = null;
                Bars.Clear();
                _error = "The report could not be shown. " + ex.Message;
                Raise(string.Empty);
            }
        }

        private void Apply(Report? report, string error)
        {
            _report = report;
            _loadedAt = DateTimeOffset.Now;
            Bars.Clear();
            if (report != null)
            {
                // Columns stand against a round number just above the tallest; bars run to the longest.
                double top = report.Form == ReportForm.Columns ? ReportScale.Top(report.Bars.Count == 0 ? 0 : report.Bars.Max(b => b.Value)) : report.Peak;
                foreach (ReportBar bar in report.Bars) Bars.Add(new ReportBarViewModel(bar, top));

                AxisTop = top.ToString("N0", CultureInfo.InvariantCulture);
                AxisMiddle = (top / 2).ToString("N0", CultureInfo.InvariantCulture);
            }

            _error = error;
            Raise(string.Empty);
        }
    }
}
