using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using System.Windows.Media;
using XpIntrusion.Core.Programming;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>One area's line of device counts. Each count is typed; the plan follows as it is typed.</summary>
    public sealed class PlanAreaRow : ObservableObject
    {
        private readonly int[] _counts = new int[6];
        private readonly Action _changed;

        public PlanAreaRow(int number, string name, Action changed)
        {
            Number = number;
            Name = name;
            _changed = changed;
        }

        public int Number { get; }

        public string Name { get; }

        public string Label => Number + " · " + Name;

        public string Doors { get => Text(0); set => SetCount(0, value); }

        public string Windows { get => Text(1); set => SetCount(1, value); }

        public string Motion { get => Text(2); set => SetCount(2, value); }

        public string Glass { get => Text(3); set => SetCount(3, value); }

        public string Fire { get => Text(4); set => SetCount(4, value); }

        public string Other { get => Text(5); set => SetCount(5, value); }

        public int Count(int i) => _counts[i];

        private string Text(int i) => _counts[i].ToString(CultureInfo.InvariantCulture);

        private void SetCount(int i, string? value)
        {
            int n = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ? Math.Max(0, Math.Min(599, x)) : 0;
            if (_counts[i] == n) return;
            _counts[i] = n;
            Raise(string.Empty);
            _changed();
        }

        public PlanArea ToArea() => new PlanArea(Number, Name, new Dictionary<PlanDevice, int>
        {
            [PlanDevice.Door] = _counts[0], [PlanDevice.Window] = _counts[1], [PlanDevice.Motion] = _counts[2],
            [PlanDevice.GlassBreak] = _counts[3], [PlanDevice.Fire] = _counts[4], [PlanDevice.Other] = _counts[5],
        });
    }

    /// <summary>One line of the suggested plan, as shown.</summary>
    public sealed class PlanLineRow
    {
        private static readonly Brush NewModule = Frozen("#1F2C37");

        public PlanLineRow(PlanLine line, int index)
        {
            Points = line.Points;
            Wiring = line.Wiring;
            Area = line.Area + " · " + line.AreaName;
            Devices = line.Devices;
            Profiles = line.Profiles;
            Why = line.Why;
            Background = line.NeedsNewModule ? NewModule : index % 2 == 1 ? Frozen("#121820") : Brushes.Transparent;
        }

        public string Points { get; }

        public string Wiring { get; }

        public string Area { get; }

        public string Devices { get; }

        public string Profiles { get; }

        public string Why { get; }

        public Brush Background { get; }

        private static Brush Frozen(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>
    /// Plan Point Numbers: the devices going into each area in, suggested point numbers, wiring and profiles
    /// out, as the operator types. "Use These Numbers" puts the suggested names into the Points table as
    /// changes; nothing is sent until Review and Send.
    /// </summary>
    public sealed class PointPlanViewModel : ObservableObject
    {
        private readonly Action<PointPlan> _use;
        private bool _oneAreaPerModule = true;
        private bool _doorsFirst = true;
        private bool _fireLast = true;
        private string _spare = "2";
        private string _installed = "0";
        private PointPlan? _plan;

        internal PointPlanViewModel(Action<PointPlan> use, Action back)
        {
            _use = use;
            Use = new RelayCommand(() => { if (_plan != null && _plan.Points.Count > 0) _use(_plan); });
            Back = new RelayCommand(back);
        }

        public ModuleLayout Layout { get; set; } = ModuleLayout.PlaceholderB9512G;

        public ObservableCollection<PlanAreaRow> Areas { get; } = new ObservableCollection<PlanAreaRow>();

        public IReadOnlyList<PlanLineRow> Lines { get; private set; } = Array.Empty<PlanLineRow>();

        public bool OneAreaPerModule { get => _oneAreaPerModule; set { if (Set(ref _oneAreaPerModule, value)) Recompute(); } }

        public bool DoorsFirst { get => _doorsFirst; set { if (Set(ref _doorsFirst, value)) Recompute(); } }

        public bool FireLast { get => _fireLast; set { if (Set(ref _fireLast, value)) Recompute(); } }

        public string SparePerModule { get => _spare; set { if (Set(ref _spare, value ?? "0")) Recompute(); } }

        public string InstalledModules { get => _installed; set { if (Set(ref _installed, value ?? "0")) Recompute(); } }

        public string TotalText => "Total " + Areas.Sum(a => Enumerable.Range(0, 6).Sum(a.Count));

        public string OnboardText => _plan == null ? string.Empty : _plan.OnboardUsed + " of " + _plan.OnboardInputs + " used";

        public string ModulesText => _plan == null ? string.Empty : _plan.ModulesNeeded.ToString(CultureInfo.InvariantCulture);

        public string NewModulesText => _plan == null || _plan.NewModuleAddresses.Count == 0 ? "None"
            : (_plan.NewModuleAddresses.Count == 1 ? "1 module · address " : _plan.NewModuleAddresses.Count + " modules · addresses ") + string.Join(", ", _plan.NewModuleAddresses);

        public bool NeedsNewModules => _plan?.NewModuleAddresses.Count > 0;

        public string PointsLeftText => _plan?.PointsLeft.ToString("N0", CultureInfo.InvariantCulture) ?? string.Empty;

        public string ProblemText => _plan == null ? string.Empty : string.Join(" ", _plan.Problems);

        public bool HasProblem => ProblemText.Length > 0;

        public string LayoutNote => Layout.Note;

        public bool IsPlaceholderLayout => Layout.IsPlaceholder;

        public bool CanUse => _plan?.Points.Count > 0;

        public string UseText => _plan == null || _plan.Points.Count == 0 ? "Use These Numbers" : "Use These Numbers (" + _plan.Points.Count + ")";

        public ICommand Use { get; }

        public ICommand Back { get; }

        /// <summary>Starts a plan for these areas, every count at zero.</summary>
        public void Start(IReadOnlyList<(int Number, string Name)> areas)
        {
            Areas.Clear();
            foreach (var a in areas.OrderBy(a => a.Number)) Areas.Add(new PlanAreaRow(a.Number, a.Name, Recompute));
            Recompute();
        }

        private void Recompute()
        {
            int spare = int.TryParse(_spare, out int s) ? Math.Max(0, s) : 0;
            int installed = int.TryParse(_installed, out int i) ? Math.Max(0, i) : 0;
            _plan = PointPlanner.Plan(Areas.Select(a => a.ToArea()).ToList(), new PlanOptions(spare, _oneAreaPerModule, _doorsFirst, _fireLast, installed), Layout);
            Lines = _plan.Lines.Select((l, n) => new PlanLineRow(l, n)).ToList();
            Raise(string.Empty);
        }
    }
}
