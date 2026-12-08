using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using XpIntrusion.Core.Shared;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>A group in the tree (indented by how deep it is).</summary>
    public sealed class GroupTreeRow : ObservableObject
    {
        private bool _isSelected;

        public GroupTreeRow(PanelGroup group, int depth, int panels, Action<GroupTreeRow> pick)
        {
            Id = group.Id;
            Name = group.Name;
            Indent = new Thickness(14 + depth * 18, 0, 0, 0);
            Panels = panels + (panels == 1 ? " panel" : " panels");
            Pick = new RelayCommand(() => pick(this));
        }

        public Guid Id { get; }

        public string Name { get; }

        public Thickness Indent { get; }

        public string Panels { get; }

        public ICommand Pick { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set => Set(ref _isSelected, value);
        }
    }

    /// <summary>A panel with one thing to do to it (Add or Remove).</summary>
    public sealed class GroupPanelRow
    {
        public GroupPanelRow(string name, string action, ICommand run)
        {
            Name = name;
            Action = action;
            Run = run;
        }

        public string Name { get; }

        public string Action { get; }

        public ICommand Run { get; }
    }

    /// <summary>The Panel Groups page: named sets of panels, groups within groups.</summary>
    public sealed class SharedGroupsViewModel : ObservableObject
    {
        private Guid? _selected;
        private IReadOnlyList<GroupTreeRow> _tree = Array.Empty<GroupTreeRow>();
        private string _name = string.Empty, _find = string.Empty, _problem = string.Empty;

        internal SharedGroupsViewModel(SharedViewModel owner)
        {
            Owner = owner;
            AddGroup = new RelayCommand(DoAdd);
            RemoveGroup = new RelayCommand(DoRemove);
        }

        internal SharedViewModel Owner { get; }

        public IReadOnlyList<GroupTreeRow> Tree { get => _tree; private set => Set(ref _tree, value); }

        public PanelGroup? Selected => _selected is Guid id ? Owner.Working.Groups.FirstOrDefault(g => g.Id == id) : null;

        public bool HasSelected => Selected != null;

        public bool IsEditable => Owner.MayConfigure;

        public ICommand AddGroup { get; }

        public ICommand RemoveGroup { get; }

        public string Name
        {
            get => _name;
            set
            {
                _name = value ?? string.Empty;
                if (_name.Trim().Length == 0) { Problem = "A group needs a name."; return; }
                Problem = string.Empty;
                Change(g => g with { Name = _name.Trim() });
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

        public string Summary
        {
            get
            {
                if (Selected is not PanelGroup g) return string.Empty;
                int all = SharedGroups.PanelsOf(g.Id, Owner.Working.Groups).Count;
                int own = g.Panels?.Count ?? 0;
                return all + (all == 1 ? " panel" : " panels") + (all != own ? " (" + own + " here, the rest in groups inside it)" : string.Empty);
            }
        }

        public string Find
        {
            get => _find;
            set
            {
                if (Set(ref _find, value ?? string.Empty)) RaiseDetails(fields: false);
            }
        }

        /// <summary>Panels in the group itself, each with Remove.</summary>
        public IReadOnlyList<GroupPanelRow> InGroup { get; private set; } = Array.Empty<GroupPanelRow>();

        /// <summary>Panels not in it (Find narrows them), each with Add.</summary>
        public IReadOnlyList<GroupPanelRow> NotInGroup { get; private set; } = Array.Empty<GroupPanelRow>();

        /// <summary>Other groups, on when inside this one; a group that would contain itself cannot be chosen.</summary>
        public IReadOnlyList<SharedToggle> Inside { get; private set; } = Array.Empty<SharedToggle>();

        public bool HasInside => Inside.Count > 0;

        public string UsedBy
        {
            get
            {
                if (Selected is not PanelGroup g) return string.Empty;
                int people = Owner.Working.People.Count(p => (p.Access ?? Array.Empty<AccessAssignment>()).Any(a => a.PanelGroup == g.Id));
                int schedules = Owner.Working.Schedules.Count(s => s.PanelGroup == g.Id);
                return "Used by " + people + (people == 1 ? " person" : " people") + " and " + schedules + (schedules == 1 ? " schedule" : " schedules") + ".";
            }
        }

        internal void Refresh(bool structure)
        {
            var groups = Owner.Working.Groups;
            Tree = SharedGroups.Tree(groups).Select(t =>
            {
                var row = new GroupTreeRow(t.Group, t.Depth, SharedGroups.PanelsOf(t.Group.Id, groups).Count, r => Select(r.Id));
                row.IsSelected = t.Group.Id == _selected;
                return row;
            }).ToList();
            if (_selected is Guid id && Selected == null) Select(null);
            else if (_selected == null && _tree.Count > 0) Select(_tree[0].Id);
            else RaiseDetails(fields: false);
        }

        public void Select(Guid? id)
        {
            _selected = id;
            foreach (GroupTreeRow r in _tree) r.IsSelected = r.Id == id;
            Problem = string.Empty;
            RaiseDetails(fields: true);
        }

        private void RaiseDetails(bool fields)
        {
            PanelGroup? g = Selected;
            if (fields) _name = g?.Name ?? string.Empty;
            var mine = new HashSet<Guid>(g?.Panels ?? Array.Empty<Guid>());
            InGroup = mine.Select(p => new GroupPanelRow(Owner.PanelName(p), "Remove", new RelayCommand(() => Change(x => x with { Panels = x.Panels.Where(y => y != p).ToList() }))))
                .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            NotInGroup = g == null ? Array.Empty<GroupPanelRow>() : Owner.KnownPanels.Where(p => !mine.Contains(p.Key) && (_find.Trim().Length == 0 || p.Value.IndexOf(_find.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0))
                .Select(p => new GroupPanelRow(p.Value, "Add", new RelayCommand(() => Change(x => x with { Panels = x.Panels.Concat(new[] { p.Key }).Distinct().ToList() })))).ToList();
            Inside = g == null ? Array.Empty<SharedToggle>() : Owner.Working.Groups.Where(o => o.Id != g.Id).OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(o =>
                {
                    bool isIn = g.Groups?.Contains(o.Id) == true;
                    bool allowed = isIn || !SharedGroups.WouldCycle(g.Id, o.Id, Owner.Working.Groups);
                    return new SharedToggle(o.Id, o.Name + (allowed ? string.Empty : " (already contains this group)"), isIn,
                        on => Change(x => x with { Groups = on ? x.Groups.Concat(new[] { o.Id }).Distinct().ToList() : x.Groups.Where(y => y != o.Id).ToList() }, structure: true),
                        allowed && Owner.MayConfigure);
                }).ToList();
            Raise(string.Empty);
        }

        private void Change(Func<PanelGroup, PanelGroup> change, bool structure = false)
        {
            if (Selected is not PanelGroup g) return;
            PanelGroup changed = change(g);
            Owner.Update(m => m with { Groups = m.Groups.Select(x => x.Id == g.Id ? changed : x).ToList() }, structure: true);
        }

        private void DoAdd()
        {
            if (!Owner.MayConfigure) return;
            var group = new PanelGroup(Guid.NewGuid(), "New Group", Array.Empty<Guid>(), Array.Empty<Guid>());
            Owner.Update(m => m with { Groups = m.Groups.Concat(new[] { group }).ToList() }, structure: true);
            Select(group.Id);
        }

        private void DoRemove()
        {
            if (Selected is not PanelGroup g || !Owner.MayConfigure) return;
            bool used = Owner.Working.People.Any(p => (p.Access ?? Array.Empty<AccessAssignment>()).Any(a => a.PanelGroup == g.Id)) || Owner.Working.Schedules.Any(s => s.PanelGroup == g.Id);
            if (used)
            {
                Problem = "People or schedules use this group. Change them first.";
                return;
            }

            Owner.Update(m => m with
            {
                Groups = m.Groups.Where(x => x.Id != g.Id).Select(x => x.Groups.Contains(g.Id) ? x with { Groups = x.Groups.Where(y => y != g.Id).ToList() } : x).ToList(),
            }, structure: true);
            Select(_tree.FirstOrDefault()?.Id);
        }
    }
}
