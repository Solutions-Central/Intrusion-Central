using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using XpIntrusion.Core.Programming;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>One panel found on the network.</summary>
    public sealed class FoundPanelRow : ObservableObject
    {
        private static readonly Brush NewBrush = Frozen("#A9D2FF");
        private static readonly Brush WaitBrush = Frozen("#E8B814");
        private static readonly Brush KnownBrush = Frozen("#9AA6B5");
        private bool _isSelected;

        public FoundPanelRow(DiscoveredPanel panel, string? knownName, Action<FoundPanelRow> pick)
        {
            Panel = panel;
            State = PanelSearch.State(panel, knownName);
            StateBrush = panel.KnownPanelId != null ? KnownBrush : panel.AutomationReady ? NewBrush : WaitBrush;
            Pick = new RelayCommand(() => pick(this));
        }

        public DiscoveredPanel Panel { get; }

        public string Address => Panel.Address + (Panel.Port == Core.Config.PanelList.DefaultPort ? string.Empty : ":" + Panel.Port);

        public string Model => Panel.Model;

        public string Firmware => Panel.Firmware;

        public string Automation => Panel.AutomationReady ? "Set up" : "Not set up";

        public string State { get; }

        public Brush StateBrush { get; }

        public bool IsNew => Panel.KnownPanelId == null;

        public bool IsSelected
        {
            get => _isSelected;
            set => Set(ref _isSelected, value);
        }

        public ICommand Pick { get; }

        private static Brush Frozen(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>
    /// Find Panels: asks a range of addresses what they are (no passcode, nothing changed) through the Event
    /// Server, lists what answered, and for a new panel gives the line to add it with in the Management Client's
    /// Access Control (panels are added there, not from the Smart Client).
    /// </summary>
    public sealed class FindPanelsViewModel : ObservableObject
    {
        private IProgrammingService? _service;
        private bool _isOpen;
        private bool _isSearching;
        private string _from = "192.168.1.1";
        private string _to = "192.168.1.254";
        private string _port = "7700";
        private string _status = string.Empty;
        private string _problem = string.Empty;
        private string _name = string.Empty;
        private FoundPanelRow? _selected;
        private CancellationTokenSource? _search;

        public FindPanelsViewModel()
        {
            Search = new RelayCommand(async () => await SearchAsync());
            Back = new RelayCommand(Close);
            Copy = new RelayCommand(DoCopy);
            StopSearch = new RelayCommand(() => _search?.Cancel());
        }

        public IProgrammingService? Service
        {
            get => _service;
            set
            {
                _service = value;
                if (value == null) Close();
            }
        }

        /// <summary>Panels XProtect already has, by id, so a found one can say which it is.</summary>
        public Func<Guid, string?>? KnownName { get; set; }

        /// <summary>Puts text on the clipboard; set by the view.</summary>
        public Action<string>? CopyText { get; set; }

        public bool IsOpen
        {
            get => _isOpen;
            private set => Set(ref _isOpen, value);
        }

        public string From { get => _from; set => Set(ref _from, value ?? string.Empty); }

        public string To { get => _to; set => Set(ref _to, value ?? string.Empty); }

        public string Port { get => _port; set => Set(ref _port, value ?? string.Empty); }

        public ObservableCollection<FoundPanelRow> Results { get; } = new ObservableCollection<FoundPanelRow>();

        public bool HasResults => Results.Count > 0;

        public bool IsSearching
        {
            get => _isSearching;
            private set
            {
                if (Set(ref _isSearching, value)) Raise(nameof(IsIdle));
            }
        }

        public bool IsIdle => !_isSearching;

        public string Status
        {
            get => _status;
            private set => Set(ref _status, value);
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

        public FoundPanelRow? Selected => _selected;

        public bool HasSelected => _selected != null;

        public bool SelectedIsNew => _selected?.IsNew == true;

        public bool SelectedIsReady => _selected?.IsNew == true && _selected.Panel.AutomationReady;

        public bool SelectedNeedsPreparing => _selected?.IsNew == true && !_selected.Panel.AutomationReady;

        public string SelectedTitle => _selected == null ? string.Empty : _selected.Address + " · " + _selected.Model;

        /// <summary>The name the panel will have in XProtect.</summary>
        public string PanelName
        {
            get => _name;
            set
            {
                if (Set(ref _name, value ?? string.Empty)) Raise(nameof(AccessControlLine));
            }
        }

        public string AccessControlLine => _selected == null ? string.Empty : PanelSearch.AccessControlLine(_name, _selected.Panel.Address, _selected.Panel.Port);

        public IReadOnlyList<string> PrepareSteps { get; } = PanelSearch.PrepareSteps.Select((s, i) => (i + 1) + ". " + s).ToList();

        public string SearchNote => "Searching only asks each address what it is. Nothing is signed in to or changed.";

        public ICommand Search { get; }

        public ICommand StopSearch { get; }

        public ICommand Back { get; }

        public ICommand Copy { get; }

        public void Open()
        {
            IsOpen = true;
        }

        public void Close()
        {
            _search?.Cancel();
            IsOpen = false;
        }

        private void PickRow(FoundPanelRow row)
        {
            if (_selected != null) _selected.IsSelected = false;
            _selected = row;
            row.IsSelected = true;
            _name = row.IsNew ? row.Model + " " + row.Panel.Address.Split('.').Last() : string.Empty;
            Raise(string.Empty);
        }

        private async Task SearchAsync()
        {
            // An async handler must not let anything escape: it would take the Smart Client down.
            try
            {
                if (_service == null || _isSearching) return;
                string? problem = PanelSearch.Problem(_from, _to, _port, out int count);
                Problem = problem ?? string.Empty;
                if (problem != null) return;

                _search?.Dispose();
                _search = new CancellationTokenSource();
                IsSearching = true;
                Status = "Asking " + count + " addresses…";
                Results.Clear();
                _selected = null;
                var clock = Stopwatch.StartNew();
                IReadOnlyList<DiscoveredPanel> found = await _service.DiscoverAsync(_from.Trim(), _to.Trim(), int.Parse(_port, CultureInfo.InvariantCulture), _search.Token);
                foreach (DiscoveredPanel panel in PanelSearch.InOrder(found))
                {
                    string? known = panel.KnownPanelId is Guid id ? KnownName?.Invoke(id) : null;
                    Results.Add(new FoundPanelRow(panel, known, PickRow));
                }

                Status = count + " addresses checked in " + Math.Max(1, (int)Math.Round(clock.Elapsed.TotalSeconds)) + " s · found " + found.Count;
                FoundPanelRow? first = Results.FirstOrDefault(r => r.IsNew) ?? Results.FirstOrDefault();
                if (first != null) PickRow(first);
            }
            catch (OperationCanceledException)
            {
                Status = "Search stopped.";
            }
            catch (Exception ex)
            {
                Problem = "The search could not be done: " + ex.Message;
                Status = string.Empty;
            }
            finally
            {
                IsSearching = false;
                Raise(nameof(HasResults));
            }
        }

        private void DoCopy()
        {
            if (_selected == null || !_selected.IsNew) return;
            try
            {
                CopyText?.Invoke(AccessControlLine);
                Status = "Copied. Paste it into the Panels list of an Intrusion Panels integration (Management Client › Access Control), with the automation passcode.";
            }
            catch (Exception ex)
            {
                Problem = "Could not copy: " + ex.Message;
            }
        }
    }
}
