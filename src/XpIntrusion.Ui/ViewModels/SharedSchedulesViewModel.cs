using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using System.Windows.Media;
using XpIntrusion.Core.Shared;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>A shared schedule or a holiday calendar in the left list.</summary>
    public sealed class ScheduleListRow : ObservableObject
    {
        private bool _isSelected;

        public ScheduleListRow(Guid id, bool isCalendar, string name, string summary, Action<ScheduleListRow> pick)
        {
            Id = id;
            IsCalendar = isCalendar;
            Name = name;
            Summary = summary;
            Pick = new RelayCommand(() => pick(this));
        }

        public Guid Id { get; }

        public bool IsCalendar { get; }

        public string Name { get; }

        public string Summary { get; }

        public ICommand Pick { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set => Set(ref _isSelected, value);
        }
    }

    /// <summary>One panel a shared schedule runs on: how it stands there, and whether its schedule is set up yet.</summary>
    public sealed class SchedulePanelRow
    {
        public SchedulePanelRow(string panel, string state, Brush brush, ICommand? markSetUp, ICommand? undo)
        {
            Panel = panel;
            State = state;
            StateBrush = brush;
            MarkSetUp = markSetUp;
            Undo = undo;
        }

        public string Panel { get; }

        public string State { get; }

        public Brush StateBrush { get; }

        /// <summary>Set when the panel's schedule is not yet confirmed as set up.</summary>
        public ICommand? MarkSetUp { get; }

        public bool CanMarkSetUp => MarkSetUp != null;

        /// <summary>Set when it was just marked as set up and not applied yet.</summary>
        public ICommand? Undo { get; }

        public bool CanUndo => Undo != null;
    }

    public sealed class DateRow
    {
        public DateRow(string text, ICommand remove)
        {
            Text = text;
            Remove = remove;
        }

        public string Text { get; }

        public ICommand Remove { get; }
    }

    /// <summary>
    /// The Schedules page: schedules shared across panels, which each panel runs from its own schedule, arming and
    /// disarming first, then doors; and the holiday calendars they skip.
    /// </summary>
    public sealed class SharedSchedulesViewModel : ObservableObject
    {
        private static readonly DayOfWeek[] Week = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
        private static readonly SharedAction[] IntrusionKinds = { SharedAction.AllOn, SharedAction.PartOn, SharedAction.Disarm };
        private static readonly SharedAction[] DoorKinds = { SharedAction.UnlockDoors, SharedAction.LockDoors };
        private Guid? _selected;
        private bool _calendar;
        private bool _showPanels, _showMore;
        private IReadOnlyList<ScheduleListRow> _schedules = Array.Empty<ScheduleListRow>();
        private IReadOnlyList<ScheduleListRow> _calendars = Array.Empty<ScheduleListRow>();
        private string _name = string.Empty, _slot = string.Empty, _time = string.Empty, _list = string.Empty, _newDate = string.Empty, _problem = string.Empty;

        internal SharedSchedulesViewModel(SharedViewModel owner)
        {
            Owner = owner;
            AddSchedule = new RelayCommand(DoAddSchedule);
            AddCalendar = new RelayCommand(DoAddCalendar);
            Remove = new RelayCommand(DoRemove);
            AddDate = new RelayCommand(DoAddDate);
            Actions = IntrusionKinds.Concat(DoorKinds).Select(a => new SharedOption(a, SharedText.Action(a))).ToList();
            EveryDay = new RelayCommand(() => SetDays(Week));
            Weekdays = new RelayCommand(() => SetDays(Week.Take(5)));
            Weekends = new RelayCommand(() => SetDays(Week.Skip(5)));
            ToggleShowPanels = new RelayCommand(() =>
            {
                _showPanels = !_showPanels;
                Raise(nameof(ShowPanels));
                Raise(nameof(ShowPanelsLabel));
            });
            ToggleMore = new RelayCommand(() =>
            {
                _showMore = !_showMore;
                Raise(nameof(ShowMore));
                Raise(nameof(MoreLabel));
            });
            MarkAllSetUp = new RelayCommand(() =>
            {
                if (Schedule is SharedSchedule s) MarkSetUp(s, SharedGroups.PanelsOf(s, Owner.Working.Groups).Where(p => !IsPrepared(Owner.Working, s, p)).ToList());
            });
        }

        internal SharedViewModel Owner { get; }

        /// <summary>Every shared schedule, by name.</summary>
        public IReadOnlyList<ScheduleListRow> ScheduleRows { get => _schedules; private set => Set(ref _schedules, value); }

        /// <summary>The schedules that arm or disarm.</summary>
        public IReadOnlyList<ScheduleListRow> ArmingRows => _schedules.Where(r => IsIntrusion(r.Id)).ToList();

        /// <summary>The schedules that lock or unlock doors.</summary>
        public IReadOnlyList<ScheduleListRow> DoorRows => _schedules.Where(r => !IsIntrusion(r.Id)).ToList();

        public bool HasArmingRows => ArmingRows.Count > 0;

        public bool HasDoorRows => DoorRows.Count > 0;

        public IReadOnlyList<ScheduleListRow> CalendarRows { get => _calendars; private set => Set(ref _calendars, value); }

        public SharedSchedule? Schedule => !_calendar && _selected is Guid id ? Owner.Working.Schedules.FirstOrDefault(s => s.Id == id) : null;

        public HolidayCalendar? Calendar => _calendar && _selected is Guid id ? Owner.Working.Calendars.FirstOrDefault(c => c.Id == id) : null;

        public bool HasSchedule => Schedule != null;

        public bool HasCalendar => Calendar != null;

        public bool IsEditable => Owner.MayConfigure;

        public ICommand AddSchedule { get; }

        public ICommand AddCalendar { get; }

        public ICommand Remove { get; }

        public ICommand AddDate { get; }

        public ICommand EveryDay { get; }

        public ICommand Weekdays { get; }

        public ICommand Weekends { get; }

        public ICommand ToggleShowPanels { get; }

        public ICommand ToggleMore { get; }

        public ICommand MarkAllSetUp { get; }

        /// <summary>Every action, intrusion first (kept for callers that pick from one list).</summary>
        public IReadOnlyList<SharedOption> Actions { get; }

        public string Problem
        {
            get => _problem;
            private set
            {
                if (Set(ref _problem, value)) Raise(nameof(HasProblem));
            }
        }

        public bool HasProblem => _problem.Length > 0;

        public string Name
        {
            get => _name;
            set
            {
                _name = value ?? string.Empty;
                if (_name.Trim().Length == 0) { Problem = "A name is needed."; return; }
                Problem = string.Empty;
                if (Schedule != null) ChangeSchedule(s => s with { Name = _name.Trim() });
                else ChangeCalendar(c => c with { Name = _name.Trim() });
            }
        }

        // ---- What happens ----

        public SharedOption? Action
        {
            get => Actions.FirstOrDefault(a => Schedule != null && Equals(a.Value, Schedule.Action));
            set
            {
                // Only a real choice changes it: a list being rebuilt passes null or the same action.
                if (value?.Value is SharedAction a) SetAction(a);
            }
        }

        /// <summary>Arm All On, Arm Part On, Disarm: one of these or one of the door actions is on.</summary>
        public IReadOnlyList<SharedToggle> IntrusionActions { get; private set; } = Array.Empty<SharedToggle>();

        /// <summary>Unlock Doors, Lock Doors.</summary>
        public IReadOnlyList<SharedToggle> DoorActions { get; private set; } = Array.Empty<SharedToggle>();

        // ---- When ----

        public string Time
        {
            get => _time;
            set
            {
                _time = value ?? string.Empty;
                if (!SharedText.TryTime(_time, out TimeSpan at)) { Problem = "A time like 08:00 or 22:00."; return; }
                Problem = string.Empty;
                ChangeSchedule(s => s with { At = at });
            }
        }

        public bool Enabled
        {
            get => Schedule?.Enabled == true;
            set => ChangeSchedule(s => s with { Enabled = value });
        }

        public IReadOnlyList<SharedToggle> Days { get; private set; } = Array.Empty<SharedToggle>();

        /// <summary>The holiday calendars it skips.</summary>
        public IReadOnlyList<SharedToggle> NotOn { get; private set; } = Array.Empty<SharedToggle>();

        public bool HasCalendars => NotOn.Count > 0;

        // ---- Where ----

        public IReadOnlyList<SharedOption> GroupChoices { get; private set; } = Array.Empty<SharedOption>();

        public SharedOption? Group
        {
            get => GroupChoices.FirstOrDefault(g => Equals(g.Value, Schedule?.PanelGroup));
            set
            {
                // Only a real choice changes it: a list being rebuilt passes null or the group already chosen.
                if (value == null || Schedule == null || Equals(Schedule.PanelGroup, value.Value as Guid?)) return;
                ChangeSchedule(s => s with { PanelGroup = value.Value as Guid? }, structure: true);
            }
        }

        /// <summary>The single panels added beside the group, each with a way to take it off.</summary>
        public IReadOnlyList<DateRow> ExtraPanels { get; private set; } = Array.Empty<DateRow>();

        public bool HasExtraPanels => ExtraPanels.Count > 0;

        /// <summary>Panels that can still be added one by one.</summary>
        public IReadOnlyList<SharedOption> AddPanelChoices { get; private set; } = Array.Empty<SharedOption>();

        public SharedOption? PanelToAdd
        {
            get => null;
            set
            {
                if (value?.Value is not Guid id || Schedule == null || Schedule.Panels.Contains(id)) return;
                ChangeSchedule(s => s with { Panels = s.Panels.Concat(new[] { id }).ToList() }, structure: true);
            }
        }

        public string ScopeText => Schedule == null ? string.Empty : SharedGroups.PanelsOf(Schedule, Owner.Working.Groups).Count + " panels";

        /// <summary>How the panels stand, in one line: running, or how many still need their one-time setup.</summary>
        public string SetupLine
        {
            get
            {
                if (Schedule is not SharedSchedule s) return string.Empty;
                var panels = SharedGroups.PanelsOf(s, Owner.Working.Groups);
                if (panels.Count == 0) return "On no panels yet: pick a panel group or add a single panel.";
                int need = panels.Count(p => !IsPrepared(Owner.Working, s, p));
                int running = panels.Count(p => IsPrepared(Owner.Saved, s, p) && Owner.SyncOf(p)?.State == PanelSyncState.InStep);
                if (need > 0)
                {
                    return need + " of " + panels.Count + (panels.Count == 1 ? " panel needs" : " panels need") + " a one-time setup: set schedule " + s.Slot + " to "
                        + SharedText.Action(s.Action) + (IsIntrusion(s.Action) ? ", for the areas it should " + (s.Action == SharedAction.Disarm ? "disarm" : "arm") : string.Empty)
                        + ", at the panel or in RPS. Then mark it as set up here.";
                }

                return "Running on " + running + " of " + panels.Count + (panels.Count == 1 ? " panel." : " panels.")
                    + (running < panels.Count ? " The rest follow once applied, or when they reconnect." : string.Empty);
            }
        }

        public Brush SetupBrush
        {
            get
            {
                if (Schedule is not SharedSchedule s) return SharedViewModel.QuietBrush;
                var panels = SharedGroups.PanelsOf(s, Owner.Working.Groups);
                if (panels.Any(p => !IsPrepared(Owner.Working, s, p))) return SharedViewModel.ProblemBrush;
                return panels.Count > 0 && panels.All(p => IsPrepared(Owner.Saved, s, p) && Owner.SyncOf(p)?.State == PanelSyncState.InStep) ? SharedViewModel.DoneBrush : SharedViewModel.QuietBrush;
            }
        }

        public bool NeedsSetup => Schedule is SharedSchedule s && SharedGroups.PanelsOf(s, Owner.Working.Groups).Any(p => !IsPrepared(Owner.Working, s, p));

        public bool CanMarkAll => NeedsSetup && Owner.MayConfigure;

        public bool ShowPanels => _showPanels;

        public string ShowPanelsLabel => _showPanels ? "Hide the Panels" : "Show Each Panel";

        public IReadOnlyList<SchedulePanelRow> PanelStates { get; private set; } = Array.Empty<SchedulePanelRow>();

        // ---- More options ----

        public bool ShowMore => _showMore;

        public string MoreLabel => _showMore ? "Fewer Options" : "More Options: panel schedule " + (Schedule?.Slot.ToString(CultureInfo.InvariantCulture) ?? string.Empty) + ", picked for you";

        public string Slot
        {
            get => _slot;
            set
            {
                _slot = value ?? string.Empty;
                if (!int.TryParse(_slot, out int n) || n < 1 || n > 64) { Problem = "The panel schedule is 1 to 64."; return; }
                Problem = string.Empty;
                ChangeSchedule(s => s with { Slot = n });
            }
        }

        public string SlotNote => "Each panel runs this from its own schedule " + (Schedule?.Slot.ToString(CultureInfo.InvariantCulture) ?? string.Empty)
            + ", set up once there. XProtect writes its time, days and holidays.";

        /// <summary>What the schedule does, in a sentence.</summary>
        public string Summary
        {
            get
            {
                if (Schedule is not SharedSchedule s) return string.Empty;
                if (!s.Enabled) return "Turned off: it does not run on any panel until it is turned on again.";
                int panels = SharedGroups.PanelsOf(s, Owner.Working.Groups).Count;
                string verb = s.Action switch
                {
                    SharedAction.AllOn => "Arms All On",
                    SharedAction.PartOn => "Arms Part On",
                    SharedAction.Disarm => "Disarms",
                    SharedAction.UnlockDoors => "Unlocks the doors",
                    _ => "Locks the doors",
                };
                string days = SharedText.Days(s.Days);
                days = days == "Every Day" ? "every day" : days == "No Days" ? "on no days" : "on " + days;
                var skips = Owner.Working.Calendars.Where(c => s.Calendars.Contains(c.Id)).Select(c => c.Name).ToList();
                return verb + " at " + SharedText.Time(s.At) + " " + days + " on " + panels + (panels == 1 ? " panel" : " panels")
                    + (skips.Count > 0 ? ", except on " + string.Join(" and ", skips) : string.Empty)
                    + ". It runs in each panel, so it still works when XProtect or the network is down.";
            }
        }

        // ---- A holiday calendar ----

        public string HolidayList
        {
            get => _list;
            set
            {
                _list = value ?? string.Empty;
                if (!int.TryParse(_list, out int n) || n < 1 || n > 8) { Problem = "The holiday list is 1 to 8."; return; }
                Problem = string.Empty;
                ChangeCalendar(c => c with { HolidayList = n });
            }
        }

        public bool EveryYear
        {
            get => Calendar?.EveryYear == true;
            set => ChangeCalendar(c => c with { EveryYear = value });
        }

        public IReadOnlyList<DateRow> Dates { get; private set; } = Array.Empty<DateRow>();

        public string NewDate
        {
            get => _newDate;
            set => Set(ref _newDate, value ?? string.Empty);
        }

        public string CalendarNote => Calendar == null ? string.Empty
            : "Written to holiday list " + Calendar.HolidayList + " on every panel. Schedules that skip this calendar do not run on these days.";

        // ---- Keeping up ----

        internal void Refresh(bool structure)
        {
            ScheduleRows = Owner.Working.Schedules.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(s => Row(s.Id, false, s.Name, SharedText.Summary(s))).ToList();
            CalendarRows = Owner.Working.Calendars.OrderBy(c => c.HolidayList)
                .Select(c => Row(c.Id, true, c.Name, (c.Dates?.Count ?? 0) + " days" + (c.EveryYear ? ", every year" : string.Empty))).ToList();
            Raise(nameof(ArmingRows));
            Raise(nameof(DoorRows));
            Raise(nameof(HasArmingRows));
            Raise(nameof(HasDoorRows));
            if (_selected is Guid id && Schedule == null && Calendar == null) Select(null, false);
            else if (_selected == null && _schedules.Count > 0) Select(ArmingRows.Concat(DoorRows).First().Id, false);
            else if (_selected == null && _calendars.Count > 0) Select(_calendars[0].Id, true);
            else RaiseDetails(fields: structure);
        }

        private ScheduleListRow Row(Guid id, bool calendar, string name, string summary)
        {
            var row = new ScheduleListRow(id, calendar, name, summary, r => Select(r.Id, r.IsCalendar));
            row.IsSelected = id == _selected && calendar == _calendar;
            return row;
        }

        internal void SyncChanged()
        {
            BuildPanelStates();
        }

        public void Select(Guid? id, bool calendar)
        {
            if (_selected != id) _showPanels = false;
            _selected = id;
            _calendar = calendar;
            foreach (ScheduleListRow r in _schedules.Concat(_calendars)) r.IsSelected = r.Id == id && r.IsCalendar == calendar;
            Problem = string.Empty;
            RaiseDetails(fields: true);
        }

        private void RaiseDetails(bool fields)
        {
            SharedSchedule? s = Schedule;
            HolidayCalendar? c = Calendar;
            if (fields)
            {
                _name = s?.Name ?? c?.Name ?? string.Empty;
                _slot = s?.Slot.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                _time = s == null ? string.Empty : SharedText.Time(s.At);
                _list = c?.HolidayList.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                BuildDays();
                NotOn = Owner.Working.Calendars.OrderBy(x => x.HolidayList).Select(x => new SharedToggle(x.Id, x.Name, s?.Calendars?.Contains(x.Id) == true, on => ToggleCalendar(x.Id, on), Owner.MayConfigure)).ToList();
                GroupChoices = new[] { new SharedOption(null, "No Group (Single Panels Only)") }
                    .Concat(Owner.Working.Groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => new SharedOption(g.Id, g.Name + " · group of " + SharedGroups.PanelsOf(g.Id, Owner.Working.Groups).Count))).ToList();
            }

            BuildActions();
            ExtraPanels = (s?.Panels ?? Array.Empty<Guid>()).Select(p => new DateRow(Owner.PanelName(p), new RelayCommand(() =>
                ChangeSchedule(x => x with { Panels = x.Panels.Where(y => y != p).ToList() }, structure: true)))).OrderBy(r => r.Text, StringComparer.CurrentCultureIgnoreCase).ToList();
            var inGroup = s?.PanelGroup is Guid g ? new HashSet<Guid>(SharedGroups.PanelsOf(g, Owner.Working.Groups)) : new HashSet<Guid>();
            AddPanelChoices = Owner.KnownPanels.Where(p => s != null && !s.Panels.Contains(p.Key) && !inGroup.Contains(p.Key)).Select(p => new SharedOption(p.Key, p.Value)).ToList();
            Dates = (c?.Dates ?? Array.Empty<DateTime>()).OrderBy(d => d.Month).ThenBy(d => d.Day).ThenBy(d => d.Year)
                .Select(d => new DateRow(SharedText.Date(d, c!.EveryYear), new RelayCommand(() => ChangeCalendar(x => x with { Dates = x.Dates.Where(y => y != d).ToList() })))).ToList();
            BuildPanelStates();
            Raise(string.Empty);
        }

        /// <summary>The action toggles: exactly one is on. Turning the one that is on off again leaves it on.</summary>
        private void BuildActions()
        {
            SharedSchedule? s = Schedule;
            SharedToggle Toggle(SharedAction a)
            {
                SharedToggle? t = null;
                t = new SharedToggle(a, Label(a), s?.Action == a, on =>
                {
                    if (on) SetAction(a);
                    else t?.SetQuietly(true);
                }, Owner.MayConfigure);
                return t;
            }

            IntrusionActions = IntrusionKinds.Select(Toggle).ToList();
            DoorActions = DoorKinds.Select(Toggle).ToList();
            Raise(nameof(IntrusionActions));
            Raise(nameof(DoorActions));
        }

        private static string Label(SharedAction a) => a switch
        {
            SharedAction.AllOn => "Arm All On",
            SharedAction.PartOn => "Arm Part On",
            _ => SharedText.Action(a),
        };

        private void BuildDays()
        {
            SharedSchedule? s = Schedule;
            Days = Week.Select(d => new SharedToggle(d, SharedText.Day(d), s?.Days?.Contains(d) == true, on => ToggleDay(d, on), Owner.MayConfigure)).ToList();
            Raise(nameof(Days));
        }

        private void SetAction(SharedAction a)
        {
            if (Schedule == null || Schedule.Action == a) return;
            ChangeSchedule(s => s with { Action = a }, structure: true);
            BuildActions();
        }

        private void SetDays(IEnumerable<DayOfWeek> days)
        {
            var list = days.ToList();
            ChangeSchedule(s => s with { Days = Week.Where(list.Contains).ToList() });
            BuildDays();
        }

        private static bool IsIntrusion(SharedAction a) => IntrusionKinds.Contains(a);

        private bool IsIntrusion(Guid schedule) => Owner.Working.Schedules.FirstOrDefault(s => s.Id == schedule) is SharedSchedule s && IsIntrusion(s.Action);

        private static bool IsPrepared(SharedProgramming model, SharedSchedule s, Guid panel) =>
            model.PreparedSlots.Any(p => p.PanelId == panel && p.Slot == s.Slot && p.Action == s.Action);

        /// <summary>Records that these panels' schedule is set up for the action: the panel cannot be asked.</summary>
        private void MarkSetUp(SharedSchedule s, IReadOnlyList<Guid> panels)
        {
            if (panels.Count == 0) return;
            Owner.Update(m => m with
            {
                PreparedSlots = m.PreparedSlots.Where(p => !(panels.Contains(p.PanelId) && p.Slot == s.Slot))
                    .Concat(panels.Select(p => new PreparedSlot(p, s.Slot, s.Action))).ToList(),
            });
            BuildPanelStates();
        }

        private void Unmark(SharedSchedule s, Guid panel)
        {
            Owner.Update(m => m with { PreparedSlots = m.PreparedSlots.Where(p => !(p.PanelId == panel && p.Slot == s.Slot && p.Action == s.Action)).ToList() });
            BuildPanelStates();
        }

        private void BuildPanelStates()
        {
            SharedSchedule? s = Schedule;
            PanelStates = s == null ? Array.Empty<SchedulePanelRow>() : SharedGroups.PanelsOf(s, Owner.Working.Groups)
                .Select(p =>
                {
                    bool prepared = IsPrepared(Owner.Working, s, p);
                    bool applied = IsPrepared(Owner.Saved, s, p);
                    if (!prepared)
                    {
                        return new SchedulePanelRow(Owner.PanelName(p), "Needs its one-time setup: schedule " + s.Slot + " set to " + SharedText.Action(s.Action),
                            SharedViewModel.ProblemBrush, Owner.MayConfigure ? new RelayCommand(() => MarkSetUp(s, new[] { p })) : null, null);
                    }

                    if (!applied)
                    {
                        return new SchedulePanelRow(Owner.PanelName(p), "Marked as set up · sent when applied", SharedViewModel.QuietBrush, null,
                            Owner.MayConfigure ? new RelayCommand(() => Unmark(s, p)) : null);
                    }

                    PanelSync? sync = Owner.SyncOf(p);
                    (string text, Brush brush) = sync?.State switch
                    {
                        PanelSyncState.InStep => ("Running", SharedViewModel.DoneBrush),
                        PanelSyncState.Applying => ("Sending", SharedViewModel.SendingBrush),
                        PanelSyncState.NotReady => ("Not ready · see Review and Apply", SharedViewModel.ProblemBrush),
                        PanelSyncState.Refused => ("The panel refused a change · see Review and Apply", SharedViewModel.ProblemBrush),
                        PanelSyncState.Different => ("Changed at the panel · see Review and Apply", SharedViewModel.ProblemBrush),
                        _ => ("Offline or not read yet · catches up when it reconnects", SharedViewModel.QuietBrush),
                    };
                    return new SchedulePanelRow(Owner.PanelName(p), text, brush, null, null);
                })
                .OrderBy(r => r.CanMarkSetUp ? 0 : 1).ThenBy(r => r.Panel, StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (string n in new[] { nameof(PanelStates), nameof(ScopeText), nameof(SetupLine), nameof(SetupBrush), nameof(NeedsSetup), nameof(CanMarkAll), nameof(Summary) }) Raise(n);
        }

        private void ToggleDay(DayOfWeek day, bool on) =>
            ChangeSchedule(s => s with { Days = Week.Where(d => d == day ? on : s.Days.Contains(d)).ToList() });

        private void ToggleCalendar(Guid id, bool on) =>
            ChangeSchedule(s => s with { Calendars = on ? s.Calendars.Concat(new[] { id }).Distinct().ToList() : s.Calendars.Where(x => x != id).ToList() });

        private void ChangeSchedule(Func<SharedSchedule, SharedSchedule> change, bool structure = false)
        {
            if (Schedule is not SharedSchedule s) return;
            SharedSchedule changed = change(s);
            Owner.Update(m => m with { Schedules = m.Schedules.Select(x => x.Id == s.Id ? changed : x).ToList() }, structure);
        }

        private void ChangeCalendar(Func<HolidayCalendar, HolidayCalendar> change)
        {
            if (Calendar is not HolidayCalendar c) return;
            HolidayCalendar changed = change(c);
            Owner.Update(m => m with { Calendars = m.Calendars.Select(x => x.Id == c.Id ? changed : x).ToList() });
        }

        private void DoAddDate()
        {
            if (Calendar is not HolidayCalendar c) return;
            if (!SharedText.TryDate(_newDate, out DateTime d))
            {
                Problem = "A date like 12-25 (every year) or 2026-12-09.";
                return;
            }

            if (c.EveryYear) d = new DateTime(2000, d.Month, d.Day);
            Problem = string.Empty;
            NewDate = string.Empty;
            ChangeCalendar(x => x with { Dates = x.Dates.Concat(new[] { d }).Distinct().ToList() });
        }

        /// <summary>A new schedule arms All On at 22:00 every day, from the first panel schedule free from 9 up.</summary>
        private void DoAddSchedule()
        {
            if (!Owner.MayConfigure) return;
            var used = new HashSet<int>(Owner.Working.Schedules.Select(s => s.Slot));
            int slot = Enumerable.Range(9, 56).Concat(Enumerable.Range(1, 8)).FirstOrDefault(n => !used.Contains(n));
            var schedule = new SharedSchedule(Guid.NewGuid(), "New Schedule", SharedAction.AllOn, slot == 0 ? 64 : slot, new TimeSpan(22, 0, 0),
                Week.ToList(), Array.Empty<Guid>(), Owner.Working.Groups.Select(g => (Guid?)g.Id).FirstOrDefault(), Array.Empty<Guid>(), true);
            Owner.Update(m => m with { Schedules = m.Schedules.Concat(new[] { schedule }).ToList() }, structure: true);
            Select(schedule.Id, false);
        }

        private void DoAddCalendar()
        {
            if (!Owner.MayConfigure) return;
            var used = new HashSet<int>(Owner.Working.Calendars.Select(c => c.HolidayList));
            int list = Enumerable.Range(1, 8).FirstOrDefault(n => !used.Contains(n));
            if (list == 0)
            {
                Problem = "All 8 holiday lists are in use.";
                return;
            }

            var calendar = new HolidayCalendar(Guid.NewGuid(), "New Holidays", list, Array.Empty<DateTime>(), true);
            Owner.Update(m => m with { Calendars = m.Calendars.Concat(new[] { calendar }).ToList() }, structure: true);
            Select(calendar.Id, true);
        }

        private void DoRemove()
        {
            if (!Owner.MayConfigure) return;
            if (Schedule is SharedSchedule s)
            {
                Owner.Update(m => m with { Schedules = m.Schedules.Where(x => x.Id != s.Id).ToList() }, structure: true);
            }
            else if (Calendar is HolidayCalendar c)
            {
                Owner.Update(m => m with
                {
                    Calendars = m.Calendars.Where(x => x.Id != c.Id).ToList(),
                    Schedules = m.Schedules.Select(x => x.Calendars.Contains(c.Id) ? x with { Calendars = x.Calendars.Where(y => y != c.Id).ToList() } : x).ToList(),
                }, structure: true);
            }

            Select(null, false);
            Refresh(structure: true);
        }
    }
}
