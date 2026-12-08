using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using System.Windows.Media;
using XpIntrusion.Core.Programming;
using XpIntrusion.Core.Shared;

namespace XpIntrusion.Ui.ViewModels
{
    public sealed class ProfileRow : ObservableObject
    {
        private bool _isSelected;

        public ProfileRow(AccessProfile profile, int people, Action<ProfileRow> pick)
        {
            Id = profile.Id;
            Name = profile.Name;
            Level = profile.PanelLevel.ToString(CultureInfo.InvariantCulture);
            People = people.ToString("N0", CultureInfo.CurrentCulture) + (people == 1 ? " person" : " people");
            Summary = SharedPermissions.Summary(profile);
            Pick = new RelayCommand(() => pick(this));
        }

        /// <summary>"Keypad: arm, disarm · Doors: none".</summary>
        public string Summary { get; }

        public Guid Id { get; }

        public string Name { get; }

        public string Level { get; }

        public string People { get; }

        public ICommand Pick { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set => Set(ref _isSelected, value);
        }
    }

    /// <summary>One row of Side by Side: a question and Yes/No per level, or the heading of the keypad or the door rows.</summary>
    public sealed class ComparisonRow
    {
        public ComparisonRow(string label, IReadOnlyList<ComparisonCell> cells, bool isHeading = false)
        {
            Label = label;
            Cells = cells;
            IsHeading = isHeading;
        }

        public string Label { get; }

        public IReadOnlyList<ComparisonCell> Cells { get; }

        public bool IsHeading { get; }

        public bool IsQuestion => !IsHeading;
    }

    /// <summary>A ready-made level to start a new one from.</summary>
    public sealed class StartingPoint
    {
        public StartingPoint(string label, ICommand pick)
        {
            Label = label;
            Pick = pick;
        }

        public string Label { get; }

        public ICommand Pick { get; }
    }

    public sealed class ComparisonCell
    {
        public ComparisonCell(bool yes)
        {
            Text = yes ? "Yes" : "No";
            Brush = yes ? SharedViewModel.TextBrush : SharedViewModel.QuietBrush;
        }

        public string Text { get; }

        public Brush Brush { get; }
    }

    /// <summary>
    /// The Permission Levels page: what a passcode does at a keypad (intrusion) and a card at a door (access
    /// control), side by side and on equal terms; each level is the same panel authority level on every panel.
    /// </summary>
    public sealed class SharedProfilesViewModel : ObservableObject
    {
        private Guid? _selected;
        private IReadOnlyList<ProfileRow> _rows = Array.Empty<ProfileRow>();
        private string _nameText = string.Empty, _levelText = string.Empty, _problem = string.Empty;
        private bool _showAll;
        private IReadOnlyList<SharedToggle> _all = Array.Empty<SharedToggle>();

        internal SharedProfilesViewModel(SharedViewModel owner)
        {
            Owner = owner;
            AddProfile = new RelayCommand(() => DoAdd(null));
            StartingPoints = SharedPermissions.Templates.Select(t => new StartingPoint(t.Name, new RelayCommand(() => DoAdd(t))))
                .Concat(new[] { new StartingPoint("Blank", new RelayCommand(() => DoAdd(null))) }).ToList();
            RemoveProfile = new RelayCommand(DoRemove);
            ToggleAll = new RelayCommand(() =>
            {
                _showAll = !_showAll;
                BuildAll();
                Raise(nameof(ShowAll));
                Raise(nameof(ShowAllLabel));
            });
        }

        internal SharedViewModel Owner { get; }

        public IReadOnlyList<ProfileRow> Rows
        {
            get => _rows;
            private set => Set(ref _rows, value);
        }

        public AccessProfile? Selected => _selected is Guid id ? Owner.Working.Profiles.FirstOrDefault(p => p.Id == id) : null;

        public bool HasSelected => Selected != null;

        public bool IsEditable => Owner.MayConfigure;

        public ICommand AddProfile { get; }

        public ICommand RemoveProfile { get; }

        public ICommand ToggleAll { get; }

        /// <summary>What Add Level can start from: the ready-made levels, then a blank one.</summary>
        public IReadOnlyList<StartingPoint> StartingPoints { get; }

        public bool ShowAll => _showAll;

        public string ShowAllLabel => _showAll ? "Hide every panel permission" : "Every panel permission, for installers…";

        public IReadOnlyList<SharedToggle> AllPermissions => _all;

        public string Name
        {
            get => _nameText;
            set
            {
                _nameText = value ?? string.Empty;
                if (_nameText.Trim().Length == 0) { Problem = "A profile needs a name."; return; }
                Problem = string.Empty;
                Change(p => p with { Name = _nameText.Trim() });
            }
        }

        public string Level
        {
            get => _levelText;
            set
            {
                _levelText = value ?? string.Empty;
                if (!int.TryParse(_levelText, out int n) || n < 1 || n > 14) { Problem = "The panel level is 1 to 14 (15 is the installer's)."; return; }
                Problem = string.Empty;
                Change(p => p with { PanelLevel = n });
            }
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

        public string Subtitle
        {
            get
            {
                if (Selected is not AccessProfile p) return string.Empty;
                int panels = PanelsUsing(p.Id).Count;
                return "Panel authority level " + p.PanelLevel + ", the same on every panel it is on · used on " + panels + (panels == 1 ? " panel" : " panels");
            }
        }

        public string Meaning => SharedPermissions.Meaning(Selected);

        // Card at a Door
        public bool CardWhileDisarmed { get => Has(SharedPermissions.AccessWhileDisarmed); set => Toggle(new[] { SharedPermissions.AccessWhileDisarmed }, value); }

        public bool CardWhilePartOn { get => Has(SharedPermissions.AccessWhilePartOn); set => Toggle(new[] { SharedPermissions.AccessWhilePartOn }, value); }

        public bool CardWhileAllOn { get => Has(SharedPermissions.AccessWhileAllOn); set => Toggle(new[] { SharedPermissions.AccessWhileAllOn }, value); }

        public bool CardDisarms { get => Has(SharedPermissions.DisarmWithCard); set => Toggle(new[] { SharedPermissions.DisarmWithCard }, value); }

        // Passcode at a Keypad
        public bool CodeArms { get => Has(SharedPermissions.Arm); set => Toggle(SharedPermissions.Arm, value); }

        public bool CodeDisarms { get => Has(SharedPermissions.Disarm); set => Toggle(SharedPermissions.Disarm, value); }

        public bool CodeBypasses { get => Has(SharedPermissions.Bypass); set => Toggle(SharedPermissions.Bypass, value); }

        public bool CodeSilences { get => Has(SharedPermissions.SilenceAndReset); set => Toggle(SharedPermissions.SilenceAndReset, value); }

        public bool CodeDoors { get => Has(SharedPermissions.DoorControl); set => Toggle(SharedPermissions.DoorControl, value); }

        public bool CodeChangesUsers { get => Has(SharedPermissions.ChangeUsersAndSchedules); set => Toggle(SharedPermissions.ChangeUsersAndSchedules, value); }

        public string CardNote => "While the building is armed this card is refused at every door it may not open then; the refusal is an event in XProtect with the door's cameras.";

        public IReadOnlyList<string> ComparisonHeaders => Owner.Working.Profiles.OrderBy(p => p.PanelLevel).Select(p => p.Name).ToList();

        public IReadOnlyList<ComparisonRow> Comparison
        {
            get
            {
                var profiles = Owner.Working.Profiles.OrderBy(p => p.PanelLevel).ToList();
                var rows = new List<ComparisonRow>();
                foreach (var side in SharedPermissions.Comparison.GroupBy(c => c.Side))
                {
                    rows.Add(new ComparisonRow(side.Key, Array.Empty<ComparisonCell>(), isHeading: true));
                    rows.AddRange(side.Select(c => new ComparisonRow(c.Label, profiles.Select(p => new ComparisonCell(c.Allows(p))).ToList())));
                }

                return rows;
            }
        }

        public int ComparisonColumns => Math.Max(1, Owner.Working.Profiles.Count);

        private bool Has(int permission) => SharedPermissions.Has(Selected?.Allows, permission);

        private bool Has(IReadOnlyList<int> set) => SharedPermissions.Has(Selected?.Allows, set);

        private void Toggle(IReadOnlyList<int> set, bool on) => Change(p => p with { Allows = SharedPermissions.With(p.Allows, set, on) });

        private void Change(Func<AccessProfile, AccessProfile> change)
        {
            if (Selected is not AccessProfile p) return;
            AccessProfile changed = change(p);
            Owner.Update(m => m with { Profiles = m.Profiles.Select(x => x.Id == p.Id ? changed : x).ToList() });
        }

        private IReadOnlyList<Guid> PanelsUsing(Guid profile) =>
            Owner.Working.People.SelectMany(p => (p.Access ?? Array.Empty<AccessAssignment>()).Where(a => a.Profile == profile))
                .SelectMany(a => SharedGroups.PanelsOf(a, Owner.Working.Groups)).Distinct().ToList();

        internal void Refresh(bool structure)
        {
            var people = Owner.Working.People;
            Rows = Owner.Working.Profiles.OrderBy(p => p.PanelLevel).Select(p =>
            {
                int count = people.Count(x => (x.Access ?? Array.Empty<AccessAssignment>()).Any(a => a.Profile == p.Id));
                var row = new ProfileRow(p, count, r => Select(r.Id));
                row.IsSelected = p.Id == _selected;
                return row;
            }).ToList();
            if (_selected is Guid id && Selected == null) Select(null);
            else if (_selected == null && _rows.Count > 0) Select(_rows[0].Id);
            else RaiseDetails(fields: false);
        }

        internal void SyncChanged() => Raise(nameof(Subtitle));

        public void Select(Guid? id)
        {
            _selected = id;
            foreach (ProfileRow r in _rows) r.IsSelected = r.Id == id;
            Problem = string.Empty;
            RaiseDetails(fields: true);
        }

        private void RaiseDetails(bool fields)
        {
            if (fields)
            {
                _nameText = Selected?.Name ?? string.Empty;
                _levelText = Selected?.PanelLevel.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                BuildAll();
                Raise(string.Empty);
                return;
            }

            foreach (string n in new[]
            {
                nameof(Selected), nameof(HasSelected), nameof(Subtitle), nameof(Meaning), nameof(CardWhileDisarmed), nameof(CardWhilePartOn), nameof(CardWhileAllOn), nameof(CardDisarms),
                nameof(CodeArms), nameof(CodeDisarms), nameof(CodeBypasses), nameof(CodeSilences), nameof(CodeDoors), nameof(CodeChangesUsers),
                nameof(ComparisonHeaders), nameof(Comparison), nameof(ComparisonColumns), nameof(IsEditable),
            })
            {
                Raise(n);
            }

            // The full checklist follows the plain choices without being rebuilt under the pointer.
            var allows = Selected?.Allows ?? Array.Empty<int>();
            foreach (SharedToggle t in _all) t.SetQuietly(allows.Contains((int)t.Value));
        }

        private void BuildAll()
        {
            var allows = Selected?.Allows ?? Array.Empty<int>();
            _all = !_showAll || Selected == null ? Array.Empty<SharedToggle>() : ProgrammingSchema.AuthorityPermissions.Select(c =>
            {
                int n = int.Parse(c.Value, CultureInfo.InvariantCulture);
                bool fixedOn = SharedPermissions.AlwaysOn.Contains(n);
                return new SharedToggle(n, c.Label + (fixedOn ? " (always on)" : string.Empty), allows.Contains(n) || fixedOn,
                    on => Toggle(new[] { n }, on), isEnabled: !fixedOn && Owner.MayConfigure);
            }).ToList();
            Raise(nameof(AllPermissions));
        }

        private void DoAdd(LevelTemplate? from)
        {
            if (!Owner.MayConfigure) return;
            int level = SharedPermissions.FreeLevel(Owner.Working.Profiles);
            if (level == 0)
            {
                Problem = "All 14 panel levels are in use. Remove a level first.";
                return;
            }

            var profile = new AccessProfile(Guid.NewGuid(), UniqueName(from?.Name ?? "New Level"), level, from?.Allows ?? SharedPermissions.With(Array.Empty<int>(), Array.Empty<int>(), true));
            Owner.Update(m => m with { Profiles = m.Profiles.Concat(new[] { profile }).ToList() }, structure: true);
            Select(profile.Id);
        }

        private void DoRemove()
        {
            if (Selected is not AccessProfile p || !Owner.MayConfigure) return;
            int users = Owner.Working.People.Count(x => (x.Access ?? Array.Empty<AccessAssignment>()).Any(a => a.Profile == p.Id));
            if (users > 0)
            {
                Problem = users + (users == 1 ? " person has" : " people have") + " this level. Give them another one first.";
                return;
            }

            Owner.Update(m => m with { Profiles = m.Profiles.Where(x => x.Id != p.Id).ToList() }, structure: true);
            Select(_rows.FirstOrDefault()?.Id);
        }

        /// <summary>"Arm and Disarm", or "Arm and Disarm 2" when that name is taken.</summary>
        private string UniqueName(string name)
        {
            var taken = new HashSet<string>(Owner.Working.Profiles.Select(p => p.Name), StringComparer.CurrentCultureIgnoreCase);
            if (!taken.Contains(name)) return name;
            int n = 2;
            while (taken.Contains(name + " " + n)) n++;
            return name + " " + n;
        }
    }
}
