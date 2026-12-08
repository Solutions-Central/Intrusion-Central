using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Shared;
using XpIntrusion.Ui.ViewModels;
using XpIntrusion.Ui.Views;

namespace XpIntrusion.Preview
{
    /// <summary>
    /// The shared (multi-panel) pages in the preview, on a made-up school district (no real people). Options:
    ///   --section People | Schedules | Profiles | Groups | Apply   open that page
    ///   --shared-edit                  make a few changes (a card, a new passcode, a profile choice, a holiday) to see the bar and Review and Apply
    ///   --shared-apply                 with --section Apply: press Apply to Panels
    ///   --shared-many                  214 panels and 3,812 people (prints how long People took to fill)
    ///   --shared-read-only             a role without Configure
    ///   --shared-fresh                 a site just starting shared programming: one panel group, nobody, no profiles, no panel in it yet
    ///                                  (with --section Apply --shared-apply: add a person with no access and apply, as an operator first does)
    ///   --pick-level                   with --shared-fresh --section People: pick the first ready-made level (Arm and Disarm) for the new person
    ///   --show-all                     on Access Profiles, open every panel permission
    ///   --holidays                     on Schedules, show the first holiday calendar
    ///   --passcode                     open Set New Passcode for the person shown
    /// </summary>
    internal static class SharedPreview
    {
        public static void Apply(string[] args, IntrusionShell shell, SiteSnapshot site)
        {
            string? section = Value(args, "--section");
            string? page = section switch
            {
                "People" => SharedViewModel.PeoplePage,
                "Schedules" => SharedViewModel.SchedulesPage,
                "Profiles" or "Access Profiles" => SharedViewModel.ProfilesPage,
                "Groups" or "Panel Groups" => SharedViewModel.GroupsPage,
                "Apply" => SharedViewModel.ApplyPage,
                _ => null,
            };
            bool many = args.Contains("--shared-many");
            bool fresh = args.Contains("--shared-fresh");
            var service = new DemoSharedService(site, many, !args.Contains("--shared-read-only"), fresh);
            ShellViewModel vm = shell.ViewModel;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            vm.Shared.SetPanels(service.PanelNames);
            shell.SetShared(service);
            Pump(shell);
            if (many) Console.WriteLine("Shared: " + service.PanelNames.Count + " panels, " + vm.Shared.Working.People.Count + " people loaded in " + timer.ElapsedMilliseconds + " ms.");
            if (page == null) return;

            Person? jordan = vm.Shared.Working.People.FirstOrDefault(p => p.Name == "Jordan Lee");
            if (jordan != null) vm.Shared.People.Select(jordan.Id);
            AccessProfile? visiting = vm.Shared.Working.Profiles.FirstOrDefault(p => p.PanelLevel == 5);
            if (visiting != null) vm.Shared.Profiles.Select(visiting.Id);
            PanelGroup? elementary = vm.Shared.Working.Groups.FirstOrDefault(g => g.Name == "All Elementary Schools");
            if (elementary != null) vm.Shared.Groups.Select(elementary.Id);
            if (args.Contains("--holidays") && vm.Shared.Working.Calendars.Count > 0) vm.Shared.Schedules.Select(vm.Shared.Working.Calendars.OrderBy(c => c.HolidayList).First().Id, true);
            if (args.Contains("--show-all")) vm.Shared.Profiles.ToggleAll.Execute(null);

            if (args.Contains("--shared-edit")) Edit(vm.Shared, jordan);

            if (fresh && (page == SharedViewModel.ApplyPage || page == SharedViewModel.PeoplePage)) vm.Shared.People.AddPerson.Execute(null);
            if (fresh && args.Contains("--pick-level") && vm.Shared.People.LevelChoices.Count > 0) vm.Shared.People.LevelChoices[0].Pick.Execute(null);

            vm.Go(page == SharedViewModel.ApplyPage ? SharedViewModel.PeoplePage : page);
            if (page == SharedViewModel.ApplyPage) vm.Shared.ReviewAndApply.Execute(null);
            Pump(shell);
            if (args.Contains("--shared-apply") && page == SharedViewModel.ApplyPage)
            {
                vm.Shared.Apply.Apply.Execute(null);
                Pump(shell);
            }

            if (args.Contains("--passcode") && jordan != null) vm.Shared.People.SetPasscode.Execute(null);
            Pump(shell);

            if (args.Contains("--shared-stress")) Stress(shell, vm);
        }

        /// <summary>
        /// Changes the dropdowns the way an operator does, on the pages as shown, so a loop between a list and
        /// its selection (which once took the Smart Client down with a stack overflow) shows up here first.
        /// </summary>
        private static void Stress(IntrusionShell shell, ShellViewModel vm)
        {
            SharedViewModel shared = vm.Shared;
            vm.Go(SharedViewModel.SchedulesPage);
            Pump(shell);
            SharedSchedule? schedule = shared.Working.Schedules.FirstOrDefault();
            if (schedule != null)
            {
                shared.Schedules.Select(schedule.Id, false);
                Pump(shell);
                foreach (SharedOption group in shared.Schedules.GroupChoices.Take(3).ToList())
                {
                    shared.Schedules.Group = group;
                    Pump(shell);
                }

                foreach (SharedOption action in shared.Schedules.Actions.Take(2).ToList())
                {
                    shared.Schedules.Action = action;
                    Pump(shell);
                }

                shared.Schedules.Time = "08:15";
                Pump(shell);
            }

            vm.Go(SharedViewModel.PeoplePage);
            Pump(shell);
            Console.WriteLine("Shared stress: done, " + shared.ChangesText);
        }

        private static void Edit(SharedViewModel shared, Person? jordan)
        {
            if (jordan != null)
            {
                shared.People.Select(jordan.Id);
                shared.People.CardNumber = "10240";
                shared.Passcode.Open(jordan.Id, jordan.Name);
                shared.Passcode.First = "482913";
                shared.Passcode.Second = "482913";
                shared.Passcode.Ok.Execute(null);
            }

            AccessProfile? visiting = shared.Working.Profiles.FirstOrDefault(p => p.PanelLevel == 5);
            if (visiting != null)
            {
                shared.Profiles.Select(visiting.Id);
                shared.Profiles.CodeBypasses = false;
                shared.Profiles.CardWhilePartOn = true;
            }

            HolidayCalendar? holidays = shared.Working.Calendars.FirstOrDefault(c => c.HolidayList == 1);
            if (holidays != null)
            {
                shared.Schedules.Select(holidays.Id, true);
                shared.Schedules.NewDate = "01-19";
                shared.Schedules.AddDate.Execute(null);
            }

            if (jordan != null) shared.People.Select(jordan.Id);
            if (visiting != null) shared.Profiles.Select(visiting.Id);
        }

        private static void Pump(IntrusionShell shell)
        {
            for (int i = 0; i < 3; i++) shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        private static string? Value(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }

    /// <summary>A made-up school district: panels, groups, profiles, people, schedules and holidays (no real people).</summary>
    internal sealed class DemoSharedService : ISharedProgrammingService
    {
        private static readonly string[] Elementary = { "Lincoln", "Garfield", "Roosevelt", "Adams", "Jefferson", "Madison", "Monroe", "Jackson", "Harrison", "Tyler", "Polk" };
        private static readonly string[] HighSchool = { "HS Main", "HS Gym", "HS Arts", "HS Annex", "HS Field House" };
        private static readonly string[] First = { "Alex", "Jordan", "Sam", "Morgan", "Taylor", "Casey", "Riley", "Jamie", "Avery", "Quinn", "Drew", "Reese", "Rowan", "Skyler", "Parker", "Hayden", "Emerson", "Finley", "Kendall", "Logan" };
        private static readonly string[] Last = { "Rivera", "Lee", "Patel", "Diaz", "Nguyen", "Brooks", "Carter", "Ellis", "Foster", "Gray", "Hughes", "Irwin", "James", "Keller", "Lopez", "Moore", "Novak", "Owens", "Price", "Reyes" };
        private readonly object _gate = new object();
        private SharedProgramming _model;
        private readonly Dictionary<Guid, PanelSync> _sync = new Dictionary<Guid, PanelSync>();

        public DemoSharedService(SiteSnapshot site, bool many, bool mayConfigure, bool fresh = false)
        {
            MayConfigure = mayConfigure;
            var names = new Dictionary<Guid, string>();
            Guid Panel(string name)
            {
                var id = Guid.NewGuid();
                names[id] = name;
                return id;
            }

            var elementary = Elementary.Select(n => Panel(n + " Elementary")).ToList();
            var high = HighSchool.Select(Panel).ToList();
            var middle = new[] { Panel("Middle School North"), Panel("Middle School South") }.ToList();
            Guid office = Panel("District Office");
            Guid transport = Panel("Transportation Center");
            foreach (PanelState p in site.Panels) names[p.Id] = p.Name;
            var extra = new List<Guid>();
            if (many) for (int i = names.Count; i < 214; i++) extra.Add(Panel("Building " + (i + 1).ToString("000", System.Globalization.CultureInfo.InvariantCulture)));
            PanelNames = names;

            Guid gElem = Guid.NewGuid(), gHigh = Guid.NewGuid(), gMiddle = Guid.NewGuid(), gDistrict = Guid.NewGuid();
            var groups = new List<PanelGroup>
            {
                new PanelGroup(gDistrict, "District", new[] { office, transport }.Concat(extra).ToList(), new[] { gElem, gMiddle, gHigh }),
                new PanelGroup(gElem, "All Elementary Schools", elementary, Array.Empty<Guid>()),
                new PanelGroup(gHigh, "High School Campus", high, Array.Empty<Guid>()),
                new PanelGroup(gMiddle, "Middle Schools", middle, Array.Empty<Guid>()),
            };

            IReadOnlyList<int> P(params IReadOnlyList<int>[] sets)
            {
                IReadOnlyList<int> a = Array.Empty<int>();
                foreach (var s in sets) a = SharedPermissions.With(a, s, true);
                return a;
            }

            var access = new[] { SharedPermissions.AccessWhileDisarmed };
            var accessArmed = new[] { SharedPermissions.AccessWhileDisarmed, SharedPermissions.AccessWhilePartOn, SharedPermissions.AccessWhileAllOn, SharedPermissions.DisarmWithCard };
            var admin = new AccessProfile(Guid.NewGuid(), "Administrator", 1, P(accessArmed, SharedPermissions.Arm, SharedPermissions.Disarm, SharedPermissions.Bypass, SharedPermissions.SilenceAndReset, SharedPermissions.DoorControl, SharedPermissions.ChangeUsersAndSchedules));
            var home = new AccessProfile(Guid.NewGuid(), "Staff · Home Building", 3, P(accessArmed, SharedPermissions.Arm, SharedPermissions.Disarm, SharedPermissions.SilenceAndReset));
            var visiting = new AccessProfile(Guid.NewGuid(), "Maintenance · Visiting", 5, P(access, SharedPermissions.Bypass, SharedPermissions.SilenceAndReset));
            var custodial = new AccessProfile(Guid.NewGuid(), "Custodial · After Hours", 6, P(accessArmed, SharedPermissions.Arm, SharedPermissions.Disarm));
            var substitute = new AccessProfile(Guid.NewGuid(), "Substitute Teacher", 7, P(access));

            var people = new List<Person>
            {
                new Person(Guid.NewGuid(), "Alex Rivera", 1001, true, new Credential(42, 10001, null), 1, new[] { new AccessAssignment(gDistrict, null, admin.Id, null, false), new AccessAssignment(null, office, admin.Id, null, true) }),
                new Person(Guid.NewGuid(), "Jordan Lee", 1207, true, new Credential(42, 10233, null), 2, new[] { new AccessAssignment(null, elementary[0], home.Id, null, true), new AccessAssignment(gElem, null, visiting.Id, null, false) },
                    new DateTime(2026, 8, 1), new DateTime(2027, 6, 30)),
                new Person(Guid.NewGuid(), "Sam Patel", 1208, true, new Credential(42, 10234, "3A91F2"), 2, new[] { new AccessAssignment(null, high[0], home.Id, null, true), new AccessAssignment(gHigh, null, home.Id, null, false) }),
                new Person(Guid.NewGuid(), "Morgan Diaz", 1209, false, null, 2, new[] { new AccessAssignment(null, elementary[1], home.Id, new[] { 1, 2 }, true) }),
                new Person(Guid.NewGuid(), "Night Custodial Crew", 1300, true, null, 4, new[] { new AccessAssignment(gElem, null, custodial.Id, null, false), new AccessAssignment(gMiddle, null, custodial.Id, null, false) }),
            };
            var all = elementary.Concat(high).Concat(middle).ToList();
            int count = many ? 3812 : 60;
            var rnd = new Random(7);
            for (int i = people.Count; i < count; i++)
            {
                string name = First[rnd.Next(First.Length)] + " " + Last[rnd.Next(Last.Length)] + (i >= 400 ? " " + (char)('A' + (i % 26)) + "." : string.Empty);
                Guid where = all[rnd.Next(all.Count)];
                bool sub = rnd.Next(10) == 0;
                people.Add(new Person(Guid.NewGuid(), name, 1400 + i, rnd.Next(5) > 0, new Credential(42, 11000 + i, null), 2,
                    sub ? new[] { new AccessAssignment(gElem, null, substitute.Id, null, false) } : new[] { new AccessAssignment(null, where, home.Id, null, true) }));
            }

            var holidays = new HolidayCalendar(Guid.NewGuid(), "District Holidays", 1,
                new[] { "01-01", "01-20", "02-17", "05-26", "07-04", "09-01", "10-13", "11-11", "11-26", "11-27", "12-24", "12-25", "12-26", "12-31" }
                    .Select(d => new DateTime(2000, int.Parse(d.Substring(0, 2)), int.Parse(d.Substring(3)))).ToList(), true);
            var summer = new HolidayCalendar(Guid.NewGuid(), "Summer Break", 2,
                Enumerable.Range(0, 64).Select(d => new DateTime(2026, 6, 12).AddDays(d)).ToList(), false);
            var weekdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
            var schedules = new List<SharedSchedule>
            {
                new SharedSchedule(Guid.NewGuid(), "High School Front Doors Unlock", SharedAction.UnlockDoors, 9, new TimeSpan(8, 0, 0), weekdays, new[] { holidays.Id, summer.Id }, gHigh, Array.Empty<Guid>(), true),
                new SharedSchedule(Guid.NewGuid(), "High School Front Doors Lock", SharedAction.LockDoors, 10, new TimeSpan(9, 0, 0), weekdays, new[] { holidays.Id, summer.Id }, gHigh, Array.Empty<Guid>(), true),
                new SharedSchedule(Guid.NewGuid(), "Elementary Night Arm", SharedAction.AllOn, 11, new TimeSpan(22, 0, 0), Enum.GetValues(typeof(DayOfWeek)).Cast<DayOfWeek>().ToList(), Array.Empty<Guid>(), gElem, Array.Empty<Guid>(), true),
            };

            _model = new SharedProgramming(12, groups, new[] { admin, home, visiting, custodial, substitute }, people, new[] { holidays, summer }, schedules);
            if (fresh)
            {
                // Just starting: a panel group made, nothing in it that reaches a panel, so no panel is in shared programming.
                _model = new SharedProgramming(5, new[] { new PanelGroup(gElem, "All Elementary Schools", elementary, Array.Empty<Guid>()) },
                    Array.Empty<AccessProfile>(), Array.Empty<Person>(), Array.Empty<HolidayCalendar>(), Array.Empty<SharedSchedule>());
                return;
            }


            foreach (Guid id in names.Keys) _sync[id] = Sync(id, PanelSyncState.InStep);
            _sync[high[3]] = Sync(high[3], PanelSyncState.NotReady, refusals: new[] { "Schedules 9 and 10 are not set to Unlock Door and Lock Door at this panel yet." });
            _sync[high[4]] = Sync(high[4], PanelSyncState.Waiting, pending: 3);
            _sync[middle[1]] = Sync(middle[1], PanelSyncState.Waiting, pending: 1);
            _sync[elementary[1]] = Sync(elementary[1], PanelSyncState.Refused, refusals: new[] { "Passcode refused for Night Custodial Crew: another user on this panel already has it. Choose a different passcode." });
            _sync[elementary[2]] = Sync(elementary[2], PanelSyncState.Different, differences: new[] { new PanelDifference("d1", elementary[2], "Jordan Lee's level in Area 2", "3", "5 (Maintenance · Visiting)", true) });
            _sync[high[1]] = Sync(high[1], PanelSyncState.Different, differences: new[] { new PanelDifference("d2", high[1], "Holiday list 1 (District Holidays)", "no Nov 27", "Nov 27", true) });
        }

        public IReadOnlyDictionary<Guid, string> PanelNames { get; }

        public bool MayConfigure { get; }

        public event EventHandler? Changed;

        private static PanelSync Sync(Guid id, PanelSyncState state, int pending = 0, IReadOnlyList<PanelDifference>? differences = null, IReadOnlyList<string>? refusals = null) =>
            new PanelSync(id, state, pending, differences ?? Array.Empty<PanelDifference>(), refusals ?? Array.Empty<string>());

        public Task<SharedProgramming> GetAsync(CancellationToken cancellationToken)
        {
            lock (_gate) return Task.FromResult(_model);
        }

        public Task<IReadOnlyList<PanelSync>> GetSyncAsync(CancellationToken cancellationToken)
        {
            lock (_gate) return Task.FromResult<IReadOnlyList<PanelSync>>(_sync.Values.ToList());
        }

        public Task<IReadOnlyList<PanelPlanSummary>> PreviewAsync(SharedProgramming changed, CancellationToken cancellationToken)
        {
            lock (_gate) return Task.FromResult(Plan(_model, changed));
        }

        public async Task<SharedSaveResult> SaveAsync(SharedProgramming changed, IReadOnlyDictionary<Guid, string>? passcodes, CancellationToken cancellationToken)
        {
            if (!MayConfigure) return new SharedSaveResult(_model.Version, "Your role may not change shared programming.", 0);
            List<Guid> affected;
            lock (_gate)
            {
                if (changed.Version != _model.Version) return new SharedSaveResult(_model.Version, "Someone else applied changes meanwhile. Look again.", 0);
                IReadOnlyList<PanelPlanSummary> plan = Plan(_model, changed);
                affected = plan.Where(p => p.Changes.Count > 0).Select(p => p.PanelId).ToList();
                _model = changed with { Version = changed.Version + 1 };
                foreach (Guid p in affected.Where(_sync.ContainsKey).Where(p => _sync[p].State == PanelSyncState.InStep)) _sync[p] = Sync(p, PanelSyncState.Applying, pending: 1);
            }

            await Task.Yield();
            _ = Task.Run(async () =>
            {
                await Task.Delay(1500);
                lock (_gate)
                {
                    foreach (Guid p in affected.Where(p => _sync.ContainsKey(p) && _sync[p].State == PanelSyncState.Applying)) _sync[p] = Sync(p, PanelSyncState.InStep);
                }

                Changed?.Invoke(this, EventArgs.Empty);
            });
            Changed?.Invoke(this, EventArgs.Empty);
            return new SharedSaveResult(_model.Version, null, affected.Count);
        }

        public Task AnswerAsync(string differenceKey, DifferenceAnswer answer, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                foreach (PanelSync s in _sync.Values.ToList())
                {
                    if (s.Differences.Any(d => d.Key == differenceKey))
                    {
                        var rest = s.Differences.Where(d => d.Key != differenceKey).ToList();
                        _sync[s.PanelId] = s with { Differences = rest, State = rest.Count == 0 ? PanelSyncState.InStep : s.State };
                    }
                }
            }

            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        /// <summary>What changing <paramref name="before"/> into <paramref name="after"/> does on each panel, in words.</summary>
        private IReadOnlyList<PanelPlanSummary> Plan(SharedProgramming before, SharedProgramming after)
        {
            var lines = new Dictionary<Guid, List<string>>();
            var warnings = new Dictionary<Guid, List<string>>();
            void Add(IEnumerable<Guid> panels, string line, Dictionary<Guid, List<string>>? to = null)
            {
                to ??= lines;
                foreach (Guid p in panels)
                {
                    if (!to.TryGetValue(p, out var list)) to[p] = list = new List<string>();
                    if (!list.Contains(line)) list.Add(line);
                }
            }

            foreach (Person p in after.People)
            {
                Person? was = before.People.FirstOrDefault(x => x.Id == p.Id);
                if (was == null) Add(SharedGroups.PanelsOf(p, after.Groups), p.Name + " · added as user " + p.UserNumber);
                else if (SharedDiff.Key(was) != SharedDiff.Key(p))
                {
                    var now = SharedGroups.PanelsOf(p, after.Groups);
                    var then = SharedGroups.PanelsOf(was, before.Groups);
                    if (!Equals(was.Credential, p.Credential)) Add(now, p.Name + " · card or fob changed");
                    if (was.Name != p.Name) Add(now, was.Name + " · renamed " + p.Name);
                    if (SharedDiff.Key(was with { Credential = p.Credential, Name = p.Name, HasPasscode = p.HasPasscode }) != SharedDiff.Key(p)) Add(now, p.Name + " · access changed");
                    Add(then.Except(now), p.Name + " · removed");
                }
            }

            foreach (Person p in before.People.Where(b => after.People.All(a => a.Id != b.Id))) Add(SharedGroups.PanelsOf(p, before.Groups), p.Name + " · removed");

            foreach (AccessProfile pr in after.Profiles)
            {
                AccessProfile? was = before.Profiles.FirstOrDefault(x => x.Id == pr.Id);
                if (was != null && SharedDiff.Key(was) == SharedDiff.Key(pr)) continue;
                var panels = after.People.SelectMany(x => x.Access.Where(a => a.Profile == pr.Id)).SelectMany(a => SharedGroups.PanelsOf(a, after.Groups)).Distinct().ToList();
                Add(panels, "Authority level " + pr.PanelLevel + " (" + pr.Name + ") · " + (was == null ? "added" : "permissions changed"));
                Add(panels.Where(p => PanelNames.TryGetValue(p, out string? n) && (n.StartsWith("Garfield", StringComparison.Ordinal) || n.StartsWith("Adams", StringComparison.Ordinal))),
                    "Level " + pr.PanelLevel + " already exists with different permissions on this panel; applying replaces it", warnings);
            }

            foreach (HolidayCalendar c in after.Calendars)
            {
                HolidayCalendar? was = before.Calendars.FirstOrDefault(x => x.Id == c.Id);
                if (was != null && SharedDiff.Key(was) == SharedDiff.Key(c)) continue;
                var added = c.Dates.Except(was?.Dates ?? Array.Empty<DateTime>()).Select(d => SharedText.Date(d, c.EveryYear)).ToList();
                Add(PanelNames.Keys, c.Name + " · holiday list " + c.HolidayList + (added.Count > 0 ? " · add " + string.Join(", ", added) : " · changed"));
            }

            foreach (SharedSchedule s in after.Schedules)
            {
                SharedSchedule? was = before.Schedules.FirstOrDefault(x => x.Id == s.Id);
                if (was != null && SharedDiff.Key(was) == SharedDiff.Key(s)) continue;
                Add(SharedGroups.PanelsOf(s, after.Groups), s.Name + " · schedule " + s.Slot + " · " + SharedText.Summary(s));
            }

            return lines.Keys.Union(warnings.Keys).Select(p => new PanelPlanSummary(p,
                lines.TryGetValue(p, out var l) ? l : new List<string>(),
                warnings.TryGetValue(p, out var w) ? w.Select(x => (PanelNames.TryGetValue(p, out string? n) ? n : "A panel") + ": " + x).ToList() : new List<string>())).ToList();
        }
    }
}
