using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using System.Windows.Media;
using XpIntrusion.Core.Shared;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>One person in the People list.</summary>
    public sealed class PersonRow : ObservableObject
    {
        private bool _isSelected;

        public PersonRow(Person person, string canDo, int panels, Action<PersonRow> pick)
        {
            Id = person.Id;
            Name = person.Name;
            CanDo = canDo;
            Panels = panels.ToString("N0", CultureInfo.CurrentCulture);
            Pick = new RelayCommand(() => pick(this));
        }

        public Guid Id { get; }

        public string Name { get; }

        /// <summary>The person's permission level, "Several Levels", or "Not on a panel".</summary>
        public string CanDo { get; }

        public string Panels { get; }

        public ICommand Pick { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set => Set(ref _isSelected, value);
        }
    }

    /// <summary>One of the choices under What They Can Do: a ready-made level or one of the site's own.</summary>
    public sealed class LevelChoice
    {
        public LevelChoice(string name, string keypad, string doors, bool isSelected, ICommand pick)
        {
            Name = name;
            Keypad = keypad;
            Doors = doors;
            IsSelected = isSelected;
            Pick = pick;
        }

        public string Name { get; }

        /// <summary>"Keypad: arms and disarms".</summary>
        public string Keypad { get; }

        /// <summary>"Doors: none".</summary>
        public string Doors { get; }

        public bool IsSelected { get; }

        public ICommand Pick { get; }
    }

    /// <summary>One place a person is on: a panel group or a panel, which of its areas, and (when places differ) the level there.</summary>
    public sealed class AssignmentRow : ObservableObject
    {
        private readonly SharedPeopleViewModel _page;
        private readonly int _index;
        private string _areas;
        private bool _choosingAreas;

        internal AssignmentRow(SharedPeopleViewModel page, int index, AccessAssignment assignment)
        {
            _page = page;
            _index = index;
            Assignment = assignment;
            _areas = assignment.Areas == null || assignment.Areas.Count == 0 ? string.Empty : string.Join(", ", assignment.Areas);
            Remove = new RelayCommand(() => _page.RemoveAssignment(_index));
        }

        internal AccessAssignment Assignment { get; private set; }

        public IReadOnlyList<SharedOption> Targets => _page.Targets;

        public IReadOnlyList<SharedOption> ProfileChoices => _page.ProfileChoices;

        public SharedOption? Target
        {
            get => Targets.FirstOrDefault(t => (Assignment.PanelGroup is Guid g && Equals(t.Value, "g:" + g)) || (Assignment.Panel is Guid p && Equals(t.Value, "p:" + p)));
            set
            {
                if (value?.Value is not string key || Equals(value, Target)) return;
                Guid id = Guid.Parse(key.Substring(2));
                Change(key.StartsWith("g:", StringComparison.Ordinal) ? Assignment with { PanelGroup = id, Panel = null } : Assignment with { Panel = id, PanelGroup = null });
            }
        }

        public SharedOption? Profile
        {
            get => ProfileChoices.FirstOrDefault(p => Equals(p.Value, Assignment.Profile));
            set
            {
                if (value?.Value is Guid id && id != Assignment.Profile) Change(Assignment with { Profile = id });
            }
        }

        /// <summary>Every area of the panels; unticked, the areas are typed as numbers.</summary>
        public bool AllAreas
        {
            get => !_choosingAreas && (Assignment.Areas == null || Assignment.Areas.Count == 0);
            set
            {
                if (value)
                {
                    _choosingAreas = false;
                    _areas = string.Empty;
                    AreasProblem = string.Empty;
                    Change(Assignment with { Areas = null });
                }
                else
                {
                    _choosingAreas = true;
                    Raise(string.Empty);
                }
            }
        }

        public bool ChoosesAreas => !AllAreas;

        /// <summary>Area numbers, "1, 3".</summary>
        public string Areas
        {
            get => _areas;
            set
            {
                _areas = value ?? string.Empty;
                string t = _areas.Trim();
                if (t.Length == 0)
                {
                    AreasProblem = "Type the area numbers, like 1, 3, or tick All Areas.";
                    Raise(nameof(AreasProblem));
                    return;
                }

                var numbers = t.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => int.TryParse(x, out int n) && n >= 1 && n <= 32 ? n : -1).ToList();
                if (numbers.Any(n => n < 0))
                {
                    AreasProblem = "Areas are numbers 1 to 32, like 1, 3.";
                    Raise(nameof(AreasProblem));
                    return;
                }

                AreasProblem = string.Empty;
                _choosingAreas = false;
                Change(Assignment with { Areas = numbers.Distinct().OrderBy(n => n).ToList() });
            }
        }

        public string AreasProblem { get; private set; } = string.Empty;

        public bool IsHome
        {
            get => Assignment.IsHome;
            set => Change(Assignment with { IsHome = value });
        }

        /// <summary>The level is chosen per place only when the person's places have different levels.</summary>
        public bool ShowsLevel => _page.HasSeveralLevels;

        public bool ShowsHome => _page.ShowMore;

        public string OnPanels => _page.Owner.OnPanels(SharedGroups.PanelsOf(Assignment, _page.Owner.Working.Groups)).Text;

        public Brush OnPanelsBrush => _page.Owner.OnPanels(SharedGroups.PanelsOf(Assignment, _page.Owner.Working.Groups)).Brush;

        public bool IsEditable => _page.Owner.MayConfigure;

        public ICommand Remove { get; }

        private void Change(AccessAssignment changed)
        {
            Assignment = changed;
            _page.ChangeAssignment(_index, changed);
            Raise(string.Empty);
        }

        internal void Refreshed()
        {
            Raise(nameof(OnPanels));
            Raise(nameof(OnPanelsBrush));
            Raise(nameof(ShowsLevel));
            Raise(nameof(ShowsHome));
        }
    }

    /// <summary>
    /// The People page: everyone XProtect keeps on panels. One person reads top to bottom: who, what they can do
    /// (a ready-made level, keypad and door on equal terms), where, and how they identify; the rest under More Options.
    /// </summary>
    public sealed class SharedPeopleViewModel : ObservableObject
    {
        private string _find = string.Empty;
        private Guid? _selected;
        private IReadOnlyList<PersonRow> _rows = Array.Empty<PersonRow>();
        private IReadOnlyList<AssignmentRow> _assignments = Array.Empty<AssignmentRow>();
        private IReadOnlyList<LevelChoice> _levels = Array.Empty<LevelChoice>();
        private string _nameText = string.Empty, _numberText = string.Empty, _groupText = string.Empty, _siteText = string.Empty, _cardText = string.Empty, _fobText = string.Empty, _fromText = string.Empty, _untilText = string.Empty;
        private string _fieldProblem = string.Empty;
        private string _rowsKey = string.Empty;
        private bool _showNumber, _showMore;

        // Levels made here by picking a ready-made one, so one picked and then changed again is let go.
        private readonly HashSet<Guid> _madeHere = new HashSet<Guid>();

        internal SharedPeopleViewModel(SharedViewModel owner)
        {
            Owner = owner;
            AddPerson = new RelayCommand(DoAddPerson);
            RemovePerson = new RelayCommand(DoRemovePerson);
            AddAccess = new RelayCommand(DoAddAccess);
            SetPasscode = new RelayCommand(() =>
            {
                if (Selected is Person p) Owner.Passcode.Open(p.Id, p.Name);
            });
            ChangeNumber = new RelayCommand(() =>
            {
                _showNumber = !_showNumber;
                Raise(nameof(ShowNumber));
                Raise(nameof(NumberLink));
            });
            ToggleMore = new RelayCommand(() =>
            {
                _showMore = !_showMore;
                Raise(nameof(ShowMore));
                Raise(nameof(MoreLabel));
                foreach (AssignmentRow a in _assignments) a.Refreshed();
            });
        }

        internal SharedViewModel Owner { get; }

        public string Find
        {
            get => _find;
            set
            {
                if (Set(ref _find, value ?? string.Empty)) Refresh(structure: true);
            }
        }

        public IReadOnlyList<PersonRow> Rows
        {
            get => _rows;
            private set => Set(ref _rows, value);
        }

        public string CountText
        {
            get
            {
                int all = Owner.Working.People.Count;
                return _find.Trim().Length == 0 ? all.ToString("N0", CultureInfo.CurrentCulture) + (all == 1 ? " person" : " people") : _rows.Count.ToString("N0", CultureInfo.CurrentCulture) + " of " + all.ToString("N0", CultureInfo.CurrentCulture);
            }
        }

        public Person? Selected => _selected is Guid id ? Owner.Working.People.FirstOrDefault(p => p.Id == id) : null;

        public bool HasSelected => Selected != null;

        public bool IsEditable => Owner.MayConfigure;

        public ICommand AddPerson { get; }

        public ICommand RemovePerson { get; }

        public ICommand AddAccess { get; }

        public ICommand SetPasscode { get; }

        public ICommand ChangeNumber { get; }

        public ICommand ToggleMore { get; }

        public string SyncLine
        {
            get
            {
                if (Selected is not Person p) return string.Empty;
                var panels = SharedGroups.PanelsOf(p, Owner.Working.Groups);
                if (panels.Count == 0) return "Not on any panel yet";
                string text = Owner.OnPanels(panels).Text;
                int more = text.IndexOf(" · ", StringComparison.Ordinal);
                return "On " + (more < 0 ? text + " panels" : text.Substring(0, more) + " panels" + text.Substring(more));
            }
        }

        public Brush SyncBrush => Selected is Person p ? Owner.OnPanels(SharedGroups.PanelsOf(p, Owner.Working.Groups)).Brush : SharedViewModel.QuietBrush;

        // ---- Who ----

        /// <summary>"User 1000 on every panel", with ", picked for you" while the person is new here.</summary>
        public string NumberNote => Selected is Person p
            ? "User " + p.UserNumber + " on every panel" + (_showNumber || Owner.Saved.People.Any(x => x.Id == p.Id) ? string.Empty : ", picked for you")
            : string.Empty;

        public string NumberLink => _showNumber ? "Done" : "Change";

        public bool ShowNumber => _showNumber;

        // ---- What they can do ----

        public IReadOnlyList<LevelChoice> LevelChoices
        {
            get => _levels;
            private set => Set(ref _levels, value);
        }

        /// <summary>The person's places have different levels, so each place shows its own.</summary>
        public bool HasSeveralLevels => Selected is Person p && (p.Access ?? Array.Empty<AccessAssignment>()).Select(a => a.Profile).Distinct().Count() > 1;

        public string LevelNote => HasSeveralLevels ? "Their places have different levels: each is set under Where. Picking one here gives it to every place." : string.Empty;

        public bool HasLevelNote => HasSeveralLevels;

        // ---- How they identify ----

        public string PasscodeText => Selected is not Person p ? string.Empty
            : Owner.HasNewPasscode(p.Id) ? "New passcode · sent when applied"
            : p.HasPasscode ? "Set · ••••••" : "Not set";

        public string PasscodeNote => Selected is Person p
            ? "3 to 6 digits, the same on all " + SharedGroups.PanelsOf(p, Owner.Working.Groups).Count + " of their panels. Typed into a prompt here and never shown."
            : string.Empty;

        // ---- More options ----

        public bool ShowMore => _showMore;

        public string MoreLabel => _showMore ? "Fewer Options" : "More Options: user group, valid from and until, home building";

        public string Name { get => _nameText; set => Field(ref _nameText, value, p => (value ?? string.Empty).Trim().Length == 0 ? null : p with { Name = value!.Trim() }, "A person needs a name."); }

        public string UserNumber { get => _numberText; set => Field(ref _numberText, value, p => int.TryParse(value, out int n) && n >= 1 && n <= 2000 ? p with { UserNumber = n } : null, "The user number is 1 to 2000."); }

        public string UserGroup { get => _groupText; set => Field(ref _groupText, value, p => int.TryParse(value, out int n) && n >= 0 && n <= 32 ? p with { UserGroup = n } : null, "The user group is 0 (none) to 32."); }

        public string SiteCode { get => _siteText; set => Field(ref _siteText, value, p => Credential(p, site: value), "The site code is 0 to 255, or empty."); }

        public string CardNumber { get => _cardText; set => Field(ref _cardText, value, p => Credential(p, card: value), "The card number is 0 to 65535, or empty."); }

        public string Fob { get => _fobText; set => Field(ref _fobText, value, p => Credential(p, fob: value), "A fob ID is up to 8 hex digits, or empty."); }

        public string ValidFrom { get => _fromText; set => Field(ref _fromText, value, p => Date(value, out DateTime? d) ? p with { ValidFrom = d } : null, "A date like 2026-08-01, or empty."); }

        public string ValidUntil { get => _untilText; set => Field(ref _untilText, value, p => Date(value, out DateTime? d) ? p with { ValidUntil = d } : null, "A date like 2027-06-30, or empty."); }

        public string ValidNote => Selected?.ValidUntil is DateTime u ? "Removed from every panel after " + u.ToString("MMM d, yyyy", CultureInfo.InvariantCulture) + "." : "No end date.";

        public string FieldProblem
        {
            get => _fieldProblem;
            private set
            {
                if (Set(ref _fieldProblem, value)) Raise(nameof(HasFieldProblem));
            }
        }

        public bool HasFieldProblem => _fieldProblem.Length > 0;

        // ---- Where ----

        public IReadOnlyList<AssignmentRow> Assignments
        {
            get => _assignments;
            private set => Set(ref _assignments, value);
        }

        public bool HasAssignments => _assignments.Count > 0;

        public bool HasNoAssignments => !HasAssignments;

        public bool CanAddPlace => HasAssignments && Owner.MayConfigure;

        /// <summary>Panel groups first, then single panels, as "g:{id}" / "p:{id}".</summary>
        public IReadOnlyList<SharedOption> Targets { get; private set; } = Array.Empty<SharedOption>();

        public IReadOnlyList<SharedOption> ProfileChoices { get; private set; } = Array.Empty<SharedOption>();

        // ---- What saving does ----

        /// <summary>What applying would do for this person, in a sentence or two, before anything reaches a panel.</summary>
        public string Summary
        {
            get
            {
                if (Selected is not Person p) return string.Empty;
                var access = p.Access ?? Array.Empty<AccessAssignment>();
                if (access.Count == 0) return p.Name + " isn't on a panel yet. Pick what they can do, and where.";
                var panels = SharedGroups.PanelsOf(p, Owner.Working.Groups);
                string text = p.Name + " goes on " + panels.Count + (panels.Count == 1 ? " panel" : " panels") + " as user " + p.UserNumber + ".";
                AccessProfile? level = HasSeveralLevels ? null : Owner.Working.Profiles.FirstOrDefault(x => x.Id == access[0].Profile);
                if (HasSeveralLevels) text += " What they can do differs by place.";
                else if (level == null) return text + " Pick what they can do.";
                else text += " " + SharedPermissions.Meaning(level);

                bool code = p.HasPasscode || Owner.HasNewPasscode(p.Id);
                var levels = access.Select(a => Owner.Working.Profiles.FirstOrDefault(x => x.Id == a.Profile)).Where(x => x != null).ToList();
                bool keypad = levels.Any(x => SharedPermissions.KeypadWords(x!.Allows) != "none");
                bool doors = levels.Any(x => SharedPermissions.DoorWords(x!.Allows) != "none");
                if (keypad && !code) text += " Set a passcode so they can use a keypad.";
                if (doors && p.Credential == null) text += " Add a card or fob so they can open doors.";
                return text;
            }
        }

        internal void Refresh(bool structure)
        {
            if (structure)
            {
                Targets = Owner.Working.Groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(g => new SharedOption("g:" + g.Id, g.Name + " · group of " + SharedGroups.PanelsOf(g.Id, Owner.Working.Groups).Count))
                    .Concat(Owner.KnownPanels.Select(p => new SharedOption("p:" + p.Key, p.Value))).ToList();
                ProfileChoices = Owner.Working.Profiles.OrderBy(p => p.PanelLevel).Select(p => new SharedOption(p.Id, p.Name)).ToList();
                Raise(nameof(Targets));
                Raise(nameof(ProfileChoices));
            }

            // The list is rebuilt only when what it shows changes (names, levels, who is there, Find), not on every key.
            var groups = Owner.Working.Groups;
            var people = Owner.Working.People;
            string key = _find + "|" + people.Count + "|" + string.Join(";", people.Select(p => p.Id.GetHashCode() ^ p.Name.GetHashCode()
                ^ string.Join(",", (p.Access ?? Array.Empty<AccessAssignment>()).Select(a => a.Profile + "@" + a.PanelGroup + a.Panel)).GetHashCode()))
                + "|" + string.Join(";", Owner.Working.Profiles.Select(x => x.Id + x.Name));
            if (structure || key != _rowsKey)
            {
                _rowsKey = key;
                var rows = new List<PersonRow>(people.Count);
                foreach (Person p in people.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    string home = SharedGroups.Home(p, Owner.PanelName, Owner.GroupName);
                    if (!SharedDiff.Matches(p, _find, home)) continue;
                    var row = new PersonRow(p, CanDo(p), SharedGroups.PanelsOf(p, groups).Count, Pick);
                    row.IsSelected = p.Id == _selected;
                    rows.Add(row);
                }

                Rows = rows;
                Raise(nameof(CountText));
            }

            if (_selected is Guid id && !people.Any(p => p.Id == id)) Select(null);
            else if (_selected == null && _rows.Count > 0) Select(_rows[0].Id);
            else
            {
                // What is being typed stays as typed; only places added or removed (or new choices) rebuild the place lines.
                if (structure || (Selected?.Access?.Count ?? 0) != _assignments.Count)
                {
                    Assignments = (Selected?.Access ?? Array.Empty<AccessAssignment>()).Select((a, i) => new AssignmentRow(this, i, a)).ToList();
                    Raise(nameof(HasAssignments));
                    Raise(nameof(HasNoAssignments));
                }

                RaiseDetails(fields: false);
            }
        }

        /// <summary>"Arm and Disarm", "Several Levels" or "Not on a panel", for the list.</summary>
        private string CanDo(Person p)
        {
            var ids = (p.Access ?? Array.Empty<AccessAssignment>()).Select(a => a.Profile).Distinct().ToList();
            if (ids.Count == 0) return "Not on a panel";
            if (ids.Count > 1) return "Several Levels";
            return Owner.Working.Profiles.FirstOrDefault(x => x.Id == ids[0])?.Name ?? "No level chosen";
        }

        internal void SyncChanged()
        {
            Raise(nameof(SyncLine));
            Raise(nameof(SyncBrush));
            foreach (AssignmentRow a in _assignments) a.Refreshed();
        }

        private void Pick(PersonRow row) => Select(row.Id);

        public void Select(Guid? id)
        {
            if (_selected != id) _showNumber = false;
            _selected = id;
            foreach (PersonRow r in _rows) r.IsSelected = r.Id == id;
            FieldProblem = string.Empty;
            RaiseDetails(fields: true);
        }

        private void RaiseDetails(bool fields)
        {
            Person? p = Selected;
            LevelChoices = BuildLevels(p);
            if (fields)
            {
                _nameText = p?.Name ?? string.Empty;
                _numberText = p?.UserNumber.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                _groupText = p?.UserGroup.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                _siteText = p?.Credential?.SiteCode?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                _cardText = p?.Credential?.CardNumber?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                _fobText = p?.Credential?.Fob ?? string.Empty;
                _fromText = p?.ValidFrom?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
                _untilText = p?.ValidUntil?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
                Assignments = (p?.Access ?? Array.Empty<AccessAssignment>()).Select((a, i) => new AssignmentRow(this, i, a)).ToList();
                Raise(string.Empty);
                return;
            }

            foreach (string name in new[]
            {
                nameof(Selected), nameof(HasSelected), nameof(SyncLine), nameof(SyncBrush), nameof(NumberNote), nameof(PasscodeText), nameof(PasscodeNote), nameof(ValidNote),
                nameof(IsEditable), nameof(HasSeveralLevels), nameof(LevelNote), nameof(HasLevelNote), nameof(Summary), nameof(HasAssignments), nameof(HasNoAssignments), nameof(CanAddPlace),
            })
            {
                Raise(name);
            }

            foreach (AssignmentRow a in _assignments) a.Refreshed();
        }

        /// <summary>
        /// The ready-made levels (as the site's own level that allows exactly the same, when there is one), then the
        /// site's other levels. The person's level is the one picked, unless their places differ.
        /// </summary>
        private IReadOnlyList<LevelChoice> BuildLevels(Person? p)
        {
            var mine = (p?.Access ?? Array.Empty<AccessAssignment>()).Select(a => a.Profile).Distinct().ToList();
            Guid? only = mine.Count == 1 ? mine[0] : null;
            var shown = new HashSet<Guid>();
            var choices = new List<LevelChoice>();
            foreach (LevelTemplate t in SharedPermissions.Templates)
            {
                AccessProfile? same = Owner.Working.Profiles.OrderBy(x => x.PanelLevel).FirstOrDefault(x => SharedPermissions.SameAllows(x.Allows, t.Allows));
                if (same != null) shown.Add(same.Id);
                choices.Add(new LevelChoice(same?.Name ?? t.Name, t.Keypad, t.Doors, same != null && same.Id == only, new RelayCommand(() => PickLevel(same, t))));
            }

            foreach (AccessProfile x in Owner.Working.Profiles.Where(x => !shown.Contains(x.Id)).OrderBy(x => x.PanelLevel))
            {
                choices.Add(new LevelChoice(x.Name, "Keypad: " + SharedPermissions.KeypadWords(x.Allows), "Doors: " + SharedPermissions.DoorWords(x.Allows), x.Id == only,
                    new RelayCommand(() => PickLevel(x, null))));
            }

            return choices;
        }

        /// <summary>
        /// Gives the person this level at every place they are on, or at a first place when they have none. A ready-made
        /// level the site does not have yet is made, on the highest panel level free.
        /// </summary>
        private void PickLevel(AccessProfile? existing, LevelTemplate? template)
        {
            if (Selected is not Person p || !Owner.MayConfigure) return;
            var profiles = Owner.Working.Profiles.ToList();
            AccessProfile? level = existing;
            if (level == null && template != null)
            {
                int number = SharedPermissions.FreeLevel(profiles);
                if (number == 0)
                {
                    FieldProblem = "All 14 panel levels are in use. Remove one under Permission Levels first.";
                    return;
                }

                level = new AccessProfile(Guid.NewGuid(), UniqueLevelName(template.Name, profiles), number, template.Allows);
                profiles.Add(level);
                _madeHere.Add(level.Id);
            }

            if (level == null) return;
            var access = (p.Access ?? Array.Empty<AccessAssignment>()).ToList();
            var before = access.Select(a => a.Profile).Distinct().ToList();
            if (access.Count == 0)
            {
                Guid? group = Owner.Working.Groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => (Guid?)g.Id).FirstOrDefault();
                Guid? panel = group == null ? Owner.KnownPanels.Select(k => (Guid?)k.Key).FirstOrDefault() : null;
                access.Add(new AccessAssignment(group, panel, level.Id, null, false));
            }
            else
            {
                access = access.Select(a => a with { Profile = level.Id }).ToList();
            }

            Person updated = p with { Access = access };
            var people = Owner.Working.People.Select(x => x.Id == p.Id ? updated : x).ToList();

            // A level made a moment ago by picking, that nobody has now, is let go again.
            foreach (Guid was in before.Where(b => b != level.Id && _madeHere.Contains(b)))
            {
                if (people.Any(x => (x.Access ?? Array.Empty<AccessAssignment>()).Any(a => a.Profile == was))) continue;
                profiles.RemoveAll(x => x.Id == was);
                _madeHere.Remove(was);
            }

            FieldProblem = string.Empty;
            Owner.Update(m => m with { Profiles = profiles, People = people }, structure: true);
            Select(p.Id);
        }

        private static string UniqueLevelName(string name, IEnumerable<AccessProfile> profiles)
        {
            var taken = new HashSet<string>(profiles.Select(x => x.Name), StringComparer.CurrentCultureIgnoreCase);
            if (!taken.Contains(name)) return name;
            int n = 2;
            while (taken.Contains(name + " " + n)) n++;
            return name + " " + n;
        }

        private void Field(ref string text, string? value, Func<Person, Person?> change, string problem, bool structure = false)
        {
            text = value ?? string.Empty;
            if (Selected is not Person p) return;
            Person? changed = change(p);
            if (changed == null)
            {
                FieldProblem = problem;
                return;
            }

            FieldProblem = string.Empty;
            Owner.Update(m => m with { People = m.People.Select(x => x.Id == p.Id ? changed : x).ToList() }, structure);
        }

        private static Person? Credential(Person p, string? site = null, string? card = null, string? fob = null)
        {
            Credential c = p.Credential ?? new Credential(null, null, null);
            if (site != null)
            {
                if (site.Trim().Length == 0) c = c with { SiteCode = null };
                else if (int.TryParse(site, out int s) && s >= 0 && s <= 255) c = c with { SiteCode = s };
                else return null;
            }

            if (card != null)
            {
                if (card.Trim().Length == 0) c = c with { CardNumber = null };
                else if (int.TryParse(card, out int n) && n >= 0 && n <= 65535) c = c with { CardNumber = n };
                else return null;
            }

            if (fob != null)
            {
                string f = fob.Trim().ToUpperInvariant();
                if (f.Length > 8 || !f.All(Uri.IsHexDigit)) return null;
                c = c with { Fob = f.Length == 0 ? null : f };
            }

            return p with { Credential = c.SiteCode == null && c.CardNumber == null && c.Fob == null ? null : c };
        }

        private static bool Date(string? text, out DateTime? date)
        {
            date = null;
            if (string.IsNullOrWhiteSpace(text)) return true;
            if (DateTime.TryParseExact(text!.Trim(), new[] { "yyyy-MM-dd", "yyyy-M-d" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d))
            {
                date = d;
                return true;
            }

            return false;
        }

        internal void ChangeAssignment(int index, AccessAssignment changed)
        {
            if (Selected is not Person p) return;
            var list = (p.Access ?? Array.Empty<AccessAssignment>()).ToList();
            if (index < 0 || index >= list.Count) return;
            list[index] = changed;
            Person updated = p with { Access = list };
            Owner.Update(m => m with { People = m.People.Select(x => x.Id == p.Id ? updated : x).ToList() });
        }

        internal void RemoveAssignment(int index)
        {
            if (Selected is not Person p) return;
            var list = (p.Access ?? Array.Empty<AccessAssignment>()).ToList();
            if (index < 0 || index >= list.Count) return;
            list.RemoveAt(index);
            Person updated = p with { Access = list };
            Owner.Update(m => m with { People = m.People.Select(x => x.Id == p.Id ? updated : x).ToList() });
            Select(p.Id);
        }

        /// <summary>Another place, with the level the person has everywhere else (none yet: picked above).</summary>
        private void DoAddAccess()
        {
            if (Selected is not Person p || !Owner.MayConfigure) return;
            var list = (p.Access ?? Array.Empty<AccessAssignment>()).ToList();
            Guid profile = list.Select(a => a.Profile).FirstOrDefault();
            var used = new HashSet<string>(list.Select(a => a.PanelGroup is Guid g ? "g:" + g : "p:" + a.Panel));
            SharedOption? next = Targets.FirstOrDefault(t => t.Value is string k && !used.Contains(k)) ?? Targets.FirstOrDefault();
            Guid? group = next?.Value is string key && key.StartsWith("g:", StringComparison.Ordinal) ? Guid.Parse(key.Substring(2)) : null;
            Guid? panel = next?.Value is string pk && pk.StartsWith("p:", StringComparison.Ordinal) ? Guid.Parse(pk.Substring(2)) : null;
            list.Add(new AccessAssignment(group, panel, profile, null, false));
            Person updated = p with { Access = list };
            Owner.Update(m => m with { People = m.People.Select(x => x.Id == p.Id ? updated : x).ToList() });
            Select(p.Id);
        }

        private void DoAddPerson()
        {
            if (!Owner.MayConfigure) return;
            var used = new HashSet<int>(Owner.Working.People.Select(p => p.UserNumber));
            int number = Enumerable.Range(1000, 1001).Concat(Enumerable.Range(1, 999)).FirstOrDefault(n => !used.Contains(n));
            var person = new Person(Guid.NewGuid(), "New Person", number == 0 ? 2000 : number, false, null, 0, Array.Empty<AccessAssignment>());
            _find = string.Empty;
            Raise(nameof(Find));
            Owner.Update(m => m with { People = m.People.Concat(new[] { person }).ToList() }, structure: true);
            Select(person.Id);
        }

        private void DoRemovePerson()
        {
            if (Selected is not Person p || !Owner.MayConfigure) return;
            int at = _rows.ToList().FindIndex(r => r.Id == p.Id);
            Owner.Update(m => m with { People = m.People.Where(x => x.Id != p.Id).ToList() }, structure: true);
            if (_rows.Count > 0) Select(_rows[Math.Min(Math.Max(0, at), _rows.Count - 1)].Id);
            else Select(null);
        }
    }
}
