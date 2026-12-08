using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Programming;

namespace XpIntrusion.Core.Shared
{
    /// <summary>
    /// The Event Server's shared programming: keeps it, and keeps every panel in step with it. Each panel is planned
    /// on its own (<see cref="SharedPlanner"/>), written through the same path and gate as the programming pages,
    /// every write read back. Panels that are offline wait and catch up; a change made at a panel to something
    /// managed here is shown as a difference and never overwritten until someone answers it.
    /// </summary>
    public sealed class SharedEngine : IDisposable
    {
        public const string Background = "XProtect (Shared Programming)";
        private const string NotConnected = "The panel is not connected.";

        private readonly SharedStore _store;
        private readonly Func<IReadOnlyList<IPanelProgramming>> _panels;
        private readonly Func<string, string?> _openPasscode;
        private readonly PanelWriteGates _gates;
        private readonly Action<string>? _audit;
        private readonly Action<string, Exception?> _log;
        private readonly Func<DateTime> _today;
        private readonly SemaphoreSlim _parallel;
        private readonly TimeSpan _reread;
        private readonly object _gate = new object();
        private readonly ConcurrentDictionary<Guid, PanelSync> _sync = new ConcurrentDictionary<Guid, PanelSync>();
        private readonly ConcurrentDictionary<Guid, DateTimeOffset?> _seen = new ConcurrentDictionary<Guid, DateTimeOffset?>();
        private readonly ConcurrentDictionary<Guid, DateTime> _readAt = new ConcurrentDictionary<Guid, DateTime>();
        private readonly ConcurrentDictionary<Guid, byte> _busy = new ConcurrentDictionary<Guid, byte>();
        private readonly Dictionary<Guid, PanelMemory> _memory;
        private Dictionary<Guid, KeptPasscode> _passcodes;
        private SharedProgramming _current;
        private Timer? _timer;
        private int _ticking;
        private Task _pending = Task.CompletedTask;

        /// <param name="panels">Every panel the Event Server has, connected or not.</param>
        /// <param name="openPasscode">Opens a passcode the client sealed for this server's key; null when it cannot.</param>
        /// <param name="audit">One line per change written or refused, with who caused it. Never holds a passcode.</param>
        /// <param name="reread">How often each managed panel is read again, to see changes made at the panel.</param>
        public SharedEngine(SharedStore store, Func<IReadOnlyList<IPanelProgramming>> panels, Func<string, string?> openPasscode, PanelWriteGates? gates = null,
            Action<string>? audit = null, Action<string, Exception?>? log = null, Func<DateTime>? today = null, int parallelism = 8, TimeSpan? reread = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _panels = panels ?? throw new ArgumentNullException(nameof(panels));
            _openPasscode = openPasscode ?? throw new ArgumentNullException(nameof(openPasscode));
            _gates = gates ?? new PanelWriteGates();
            _audit = audit;
            _log = log ?? ((t, e) => { });
            _today = today ?? (() => DateTime.Now.Date);
            _parallel = new SemaphoreSlim(Math.Max(1, parallelism));
            _reread = reread ?? TimeSpan.FromHours(1);
            _current = Safe(() => _store.Load(), SharedProgramming.Empty, "shared programming");
            _memory = Safe(() => _store.LoadMemory(), new Dictionary<Guid, PanelMemory>(), "what was written to each panel");
            _passcodes = Safe(() => _store.LoadPasscodes(), new Dictionary<Guid, KeptPasscode>(), "kept passcodes");
        }

        /// <summary>The shared programming or a panel's state changed.</summary>
        public event EventHandler? Changed;

        public SharedProgramming Current
        {
            get
            {
                lock (_gate) return _current;
            }
        }

        /// <summary>Everything started so far, for tests to wait on.</summary>
        public Task Pending
        {
            get
            {
                lock (_gate) return _pending;
            }
        }

        /// <summary>Checks the panels every <paramref name="tick"/>: offline ones that came back, ones read again, ones due to be read again.</summary>
        public void Start(TimeSpan tick)
        {
            _timer ??= new Timer(_ => Tick(), null, TimeSpan.FromSeconds(5), tick);
        }

        public void Dispose()
        {
            _timer?.Dispose();
            _timer = null;
        }

        public IReadOnlyList<PanelSync> Sync() => _sync.Values.OrderBy(s => s.PanelId).ToList();

        /// <summary>
        /// Keeps <paramref name="changed"/> if it is based on the version kept now and passes the checks, then brings
        /// the panels it affects in step, in the background. <paramref name="sealedPasscodes"/> are new passcodes
        /// (person id → sealed for this server's key).
        /// </summary>
        public SharedSaveResult Save(SharedProgramming changed, IReadOnlyDictionary<Guid, string>? sealedPasscodes, string user)
        {
            if (changed is null) throw new ArgumentNullException(nameof(changed));
            SharedProgramming saved;
            int affected;
            lock (_gate)
            {
                if (changed.Version != _current.Version) return new SharedSaveResult(_current.Version, "Someone else saved changes since you opened this; look again.", 0);

                // Passcodes: the new ones checked (opened here only), and people marked without one lose theirs.
                var kept = new Dictionary<Guid, KeptPasscode>(_passcodes);
                foreach (Guid gone in kept.Keys.Where(id => !changed.People.Any(p => p.Id == id && p.HasPasscode)).ToList())
                {
                    if (sealedPasscodes == null || !sealedPasscodes.ContainsKey(gone)) kept.Remove(gone);
                }

                if (sealedPasscodes != null)
                {
                    foreach (KeyValuePair<Guid, string> p in sealedPasscodes)
                    {
                        Person? person = changed.People.FirstOrDefault(x => x.Id == p.Key);
                        if (person == null) return new SharedSaveResult(_current.Version, "A passcode was sent for someone who is not in the list.", 0);
                        string? plain = Open(p.Value);
                        if (plain == null) return new SharedSaveResult(_current.Version, "The passcode for " + person.Name + " did not arrive in a form this Event Server can open. Nothing was saved.", 0);
                        if (plain.Length < 3 || plain.Length > 6 || !plain.All(char.IsDigit)) return new SharedSaveResult(_current.Version, person.Name + "'s passcode must be 3 to 6 digits.", 0);
                        kept[p.Key] = new KeptPasscode(p.Value, Guid.NewGuid().ToString("N"));
                    }
                }

                var people = changed.People.Select(p => p with { HasPasscode = kept.ContainsKey(p.Id) }).ToList();
                SharedProgramming next = changed with { Version = _current.Version + 1, People = people };
                string? problem = SharedValidation.Problem(next) ?? SamePasscode(next, kept);
                if (problem != null) return new SharedSaveResult(_current.Version, problem, 0);

                try
                {
                    _store.SavePasscodes(kept);
                    _store.Save(next);
                }
                catch (Exception ex)
                {
                    _log("Saving shared programming failed.", ex);
                    return new SharedSaveResult(_current.Version, "The Event Server could not save it: " + ex.Message, 0);
                }

                _passcodes = kept;
                _current = next;
                saved = next;
                affected = _panels().Count(p => p.Sheet != null && Plan(saved, p, p.Sheet).HasWork);
            }

            _audit?.Invoke("shared\t" + user + "\tSaved\tShared programming version " + saved.Version + ": " + saved.People.Count + " people, " + saved.Profiles.Count + " profiles, "
                + saved.Groups.Count + " panel groups, " + saved.Calendars.Count + " holiday calendars, " + saved.Schedules.Count + " schedules"
                + (sealedPasscodes?.Count > 0 ? ", " + sealedPasscodes.Count + " new passcode(s)" : string.Empty));
            ForgetOutside(saved);
            Raise();
            Run(ApplyAsync(null, user, false));
            return new SharedSaveResult(saved.Version, null, affected);
        }

        /// <summary>What saving <paramref name="changed"/> would do on each panel (as last read), without doing it.</summary>
        public IReadOnlyList<PanelPlanSummary> Preview(SharedProgramming changed)
        {
            if (changed is null) throw new ArgumentNullException(nameof(changed));
            var result = new List<PanelPlanSummary>();
            foreach (IPanelProgramming panel in _panels())
            {
                if (panel.Sheet == null)
                {
                    if (Relevant(changed, panel.PanelId)) result.Add(new PanelPlanSummary(panel.PanelId, Array.Empty<string>(), new[] { "Not read yet: it is brought in step once it is connected and read." }));
                    continue;
                }

                PanelPlan plan = Plan(changed, panel, panel.Sheet);
                if (plan.Changes.Count > 0 || plan.Warnings.Count > 0) result.Add(plan.Summary());
            }

            return result;
        }

        /// <summary>Answers a difference. Returns null when done, else why not, in plain words.</summary>
        public async Task<string?> AnswerAsync(string key, DifferenceAnswer answer, string user)
        {
            string[] parts = (key ?? string.Empty).Split('|');
            if (parts.Length != 2 || !Guid.TryParse(parts[0], out Guid panelId) || ManagedKeys.Parse(parts[1]) is not (ProgrammingTable table, int row)) return "That difference is not known.";
            string item = parts[1];
            IPanelProgramming? panel = _panels().FirstOrDefault(p => p.PanelId == panelId);
            if (panel?.Sheet == null) return "The panel is not connected.";

            string what = item;
            if (answer == DifferenceAnswer.PutBack)
            {
                lock (_gate)
                {
                    PanelMemory memory = MemoryOf(panelId);
                    memory.Accepted.Remove(item);
                    memory.PutBack.Add(item);
                    SaveMemory();
                }

                what = "Put back";
            }
            else
            {
                ProgrammingRow? now = panel.Sheet.Rows(table).FirstOrDefault(r => r.Number == row);
                bool mapped = false;
                lock (_gate)
                {
                    // A user's levels changed at the panel to levels that are access profiles: kept as that person's access on this panel.
                    if (table == ProgrammingTable.Users && now != null && MapLevels(panelId, row, now, panel.Limits, out SharedProgramming? next))
                    {
                        try
                        {
                            _store.Save(next!);
                            _current = next!;
                            mapped = true;
                        }
                        catch (Exception ex)
                        {
                            _log("Saving shared programming failed.", ex);
                        }
                    }

                    if (!mapped)
                    {
                        PanelPlan plan = Plan(_current, panel, panel.Sheet);
                        DesiredItem? desired = DesiredOf(_current, panel, item);
                        PanelMemory memory = MemoryOf(panelId);
                        memory.PutBack.Remove(item);
                        if (desired != null) memory.Accepted[item] = desired.Stamp;
                        if (now != null) memory.Items[item] = SharedPlanner.NormalCells(now, table).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
                    }

                    SaveMemory();
                }

                what = mapped ? "Kept the panel's (as access on this panel)" : "Kept the panel's";
            }

            _audit?.Invoke(panelId.ToString("D") + "\t" + user + "\t" + what + "\tshared: " + item);
            Raise();
            await ApplyAsync(new[] { panelId }, user, false).ConfigureAwait(false);
            return null;
        }

        /// <summary>Brings panels in step: all of them, or <paramref name="only"/> these. Panels already busy are left to finish.</summary>
        public Task ApplyAsync(IEnumerable<Guid>? only, string user, bool reread)
        {
            HashSet<Guid>? filter = only == null ? null : new HashSet<Guid>(only);
            SharedProgramming shared = Current;
            var work = _panels().Where(p => filter == null || filter.Contains(p.PanelId)).Where(p => Relevant(shared, p.PanelId)).ToList();
            Task all = Task.WhenAll(work.Select(p => OnePanelAsync(p, user, reread)));
            Run(all);
            return all;
        }

        private async Task OnePanelAsync(IPanelProgramming panel, string user, bool reread)
        {
            if (!_busy.TryAdd(panel.PanelId, 0)) return;
            await _parallel.WaitAsync().ConfigureAwait(false);
            try
            {
                PanelSync state = await ApplyPanelAsync(panel, user, reread).ConfigureAwait(false);
                _sync[panel.PanelId] = state;
            }
            catch (Exception ex)
            {
                _log("Bringing a panel in step with the shared programming failed.", ex);
                _sync[panel.PanelId] = new PanelSync(panel.PanelId, PanelSyncState.Waiting, 0, Array.Empty<PanelDifference>(), new[] { "It could not be brought in step: " + ex.Message });
            }
            finally
            {
                _parallel.Release();
                _busy.TryRemove(panel.PanelId, out _);
            }

            Raise();
        }

        private async Task<PanelSync> ApplyPanelAsync(IPanelProgramming panel, string user, bool reread)
        {
            Guid id = panel.PanelId;
            SemaphoreSlim gate = _gates.For(id);
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                ProgrammingSheet sheet;
                try
                {
                    sheet = reread || panel.Sheet == null ? await panel.ReadSheetAsync(CancellationToken.None).ConfigureAwait(false) : panel.Sheet;
                    if (reread || !_readAt.ContainsKey(id)) _readAt[id] = DateTime.UtcNow;
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    _seen.TryRemove(id, out _);
                    return Waiting(id, "Not connected: it catches up when it is. " + ex.Message);
                }

                _seen[id] = sheet.ReadAt;
                SharedProgramming shared = Current;
                PanelMemory memory;
                lock (_gate) memory = MemoryOf(id).Copy();
                PanelPlan plan = SharedPlanner.Plan(shared, sheet, panel.Limits, memory, _today(), Stamp);

                var refusals = new List<string>();
                bool offline = false;
                if (plan.HasWork)
                {
                    var edits = new List<ProgrammingEdit>(plan.Edits);
                    var passcodeOf = new Dictionary<int, string>();
                    foreach (KeyValuePair<int, Guid> p in plan.Passcodes)
                    {
                        KeptPasscode? kept;
                        lock (_gate) _passcodes.TryGetValue(p.Value, out kept);
                        string? plain = kept == null ? null : Open(kept.Sealed);
                        if (plain == null)
                        {
                            refusals.Add("User " + p.Key + ": the kept passcode could not be opened on this Event Server; enter it again.");
                            continue;
                        }

                        edits.Add(new ProgrammingEdit(ProgrammingTable.Users, p.Key, "passcode", null, plain));
                        passcodeOf[p.Key] = kept!.Stamp;
                    }

                    ProgrammingChangeReply reply = await ProgrammingChanges.ApplyAsync(new ProgrammingChangeRequest("shared-" + Guid.NewGuid().ToString("N"), id, edits), panel, null, CancellationToken.None)
                        .ConfigureAwait(false);
                    ProgrammingTableInfo Info(ProgrammingTable t) => ProgrammingSchema.Table(t, panel.Limits);
                    foreach (ProgrammingEditResult r in reply.Results)
                    {
                        _audit?.Invoke(id.ToString("D") + "\t" + user + "\t" + (r.Done ? "Done" : "Refused") + "\tshared: "
                            + r.Edit.ForLog(r.Edit.Column == null ? null : Info(r.Edit.Table).Column(r.Edit.Column)) + (r.Done ? string.Empty : "\t" + r.Refusal));
                        if (r.Done)
                        {
                            if (r.Edit.Column == "passcode" && passcodeOf.TryGetValue(r.Edit.Row, out string? stamp)) memory.Passcodes[r.Edit.Row] = stamp;
                            continue;
                        }

                        if (r.Refusal != null && r.Refusal.StartsWith(NotConnected, StringComparison.Ordinal)) offline = true;
                        string label = r.Edit.Table == ProgrammingTable.Users || r.Edit.Table == ProgrammingTable.Cards ? "User " + r.Edit.Row : Info(r.Edit.Table).RowLabel + " " + r.Edit.Row;
                        string line = label + (r.Edit.Column == null ? string.Empty : " · " + (Info(r.Edit.Table).Column(r.Edit.Column)?.Label ?? r.Edit.Column)) + ": " + r.Refusal;
                        if (!refusals.Contains(line)) refusals.Add(line);
                    }
                }

                // What the panel holds now decides what is remembered as written.
                ProgrammingSheet after = panel.Sheet ?? sheet;
                foreach (DesiredItem item in plan.Desired.Values)
                {
                    ProgrammingRow? row = after.Rows(item.Table).FirstOrDefault(r => r.Number == item.Row);
                    if (row != null && SharedPlanner.Normal(row, item) == item.Stamp)
                    {
                        memory.Items[item.Key] = new Dictionary<string, string>(item.Cells.ToDictionary(c => c.Key, c => c.Value), StringComparer.Ordinal);
                        memory.PutBack.Remove(item.Key);
                        memory.Accepted.Remove(item.Key);
                    }
                    else if (row != null && !memory.Manages(item.Key) && (item.Table == ProgrammingTable.Users || item.Table == ProgrammingTable.Cards)
                        && plan.Edits.Any(e => e.Table == ProgrammingTable.Users && e.Row == item.Row && e.IsAddRow))
                    {
                        // Added by us but not all of it taken: still ours, so it is not mistaken for someone else's next time.
                        memory.Items[item.Key] = SharedPlanner.NormalCells(row, item.Table).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
                    }
                }

                foreach (string key in plan.Released)
                {
                    (ProgrammingTable table, int number) = ManagedKeys.Parse(key) ?? (ProgrammingTable.Areas, 0);
                    bool gone = table != ProgrammingTable.Users || !after.Rows(ProgrammingTable.Users).Any(r => r.Number == number);
                    if (!gone) continue;
                    memory.Items.Remove(key);
                    memory.Accepted.Remove(key);
                    memory.PutBack.Remove(key);
                    if (table == ProgrammingTable.Users) memory.Passcodes.Remove(number);
                }

                lock (_gate)
                {
                    _memory[id] = memory;
                    SaveMemory();
                }

                // The panel's own record of the result: differences, refusals and what could not be written.
                var notes = refusals.Concat(plan.Warnings).ToList();
                PanelSyncState state = offline ? PanelSyncState.Waiting
                    : refusals.Count > 0 ? PanelSyncState.Refused
                    : plan.Differences.Count > 0 ? PanelSyncState.Different
                    : plan.NotReady || plan.Warnings.Count > 0 ? PanelSyncState.NotReady
                    : PanelSyncState.InStep;
                if (plan.HasWork) _seen[id] = panel.Sheet?.ReadAt;
                return new PanelSync(id, state, offline ? plan.Edits.Count : 0, plan.Differences, notes);
            }
            finally
            {
                gate.Release();
            }
        }

        private void Tick()
        {
            if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
            try
            {
                SharedProgramming shared = Current;
                if (ForgetOutside(shared)) Raise();
                var due = new List<Guid>();
                var reread = new List<Guid>();
                foreach (IPanelProgramming panel in _panels())
                {
                    Guid id = panel.PanelId;
                    if (!Relevant(shared, id) || _busy.ContainsKey(id)) continue;
                    _sync.TryGetValue(id, out PanelSync? state);
                    bool read = !_readAt.TryGetValue(id, out DateTime at) || DateTime.UtcNow - at > _reread;
                    bool newSheet = panel.Sheet != null && (!_seen.TryGetValue(id, out DateTimeOffset? seen) || seen != panel.Sheet.ReadAt);
                    if (read) reread.Add(id);
                    else if (state == null || state.State == PanelSyncState.Waiting || newSheet) due.Add(id);
                }

                if (reread.Count > 0) Run(ApplyAsync(reread, Background, true));
                if (due.Count > 0) Run(ApplyAsync(due, Background, false));
            }
            catch (Exception ex)
            {
                _log("Checking the panels for shared programming failed.", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _ticking, 0);
            }
        }

        private PanelPlan Plan(SharedProgramming shared, IPanelProgramming panel, ProgrammingSheet sheet)
        {
            PanelMemory memory;
            lock (_gate) memory = MemoryOf(panel.PanelId).Copy();
            return SharedPlanner.Plan(shared, sheet, panel.Limits, memory, _today(), Stamp);
        }

        private DesiredItem? DesiredOf(SharedProgramming shared, IPanelProgramming panel, string key)
        {
            PanelMemory memory = MemoryOf(panel.PanelId).Copy();
            memory.PutBack.Add(key);
            PanelPlan plan = SharedPlanner.Plan(shared, panel.Sheet!, panel.Limits, memory, _today(), Stamp);
            return plan.Desired.TryGetValue(key, out DesiredItem? item) ? item : null;
        }

        /// <summary>A user's levels at the panel, when every one is an access profile's level, as that person's own access on this panel.</summary>
        private bool MapLevels(Guid panelId, int userRow, ProgrammingRow now, ProgrammingSchema.Limits limits, out SharedProgramming? next)
        {
            next = null;
            Person? person = _current.People.FirstOrDefault(p => p.UserNumber == userRow);
            if (person == null) return false;
            IReadOnlyDictionary<int, int> levels = ProgrammingCells.ToAreaLevels(now.Cell("levels"), limits.Areas);
            if (levels.Count == 0) return false;
            var byLevel = levels.GroupBy(l => l.Value).ToList();
            var added = new List<AccessAssignment>();
            foreach (var g in byLevel)
            {
                AccessProfile? profile = _current.Profiles.FirstOrDefault(p => p.PanelLevel == g.Key);
                if (profile == null) return false;
                added.Add(new AccessAssignment(null, panelId, profile.Id, g.Select(x => x.Key).OrderBy(a => a).ToList(), true));
            }

            // Only the levels may differ; a changed name or group is kept for this panel instead.
            var desired = SharedPlanner.LevelsOn(person, panelId, SharedPlanner.GroupsOf(_current, panelId), levels.Keys.Concat(Enumerable.Range(1, limits.Areas)).Distinct().ToList(),
                _current.Profiles.ToDictionary(p => p.Id));
            if (desired.Keys.Except(levels.Keys).Any()) return false;

            var access = person.Access.Where(a => a.Panel != panelId).Concat(added).ToList();
            var people = _current.People.Select(p => p.Id == person.Id ? p with { Access = access } : p).ToList();
            next = _current with { Version = _current.Version + 1, People = people };
            return SharedValidation.Problem(next) == null;
        }

        /// <summary>
        /// Forgets how a panel stood once it is out of shared programming (nothing shared is meant for it and
        /// nothing written to it is kept any more) or is gone. Otherwise the header chip would go on showing it
        /// as it last stood, "1 not ready" say, after its schedule was taken away. A panel being written to is
        /// left until it is done; the next check forgets it then. Returns true when one was forgotten.
        /// </summary>
        private bool ForgetOutside(SharedProgramming shared)
        {
            var panels = new HashSet<Guid>(_panels().Select(p => p.PanelId));
            bool forgot = false;
            foreach (Guid id in _sync.Keys.ToList())
            {
                if (_busy.ContainsKey(id) || panels.Contains(id) && Relevant(shared, id)) continue;
                forgot |= _sync.TryRemove(id, out _);
                _seen.TryRemove(id, out _);
                _readAt.TryRemove(id, out _);
            }

            return forgot;
        }

        private bool Relevant(SharedProgramming shared, Guid panelId)
        {
            lock (_gate)
            {
                if (_memory.TryGetValue(panelId, out PanelMemory? memory) && memory.Items.Count > 0) return true;
            }

            if (shared.Calendars.Count > 0) return true;
            IReadOnlyCollection<Guid> groups = SharedPlanner.GroupsOf(shared, panelId);
            return shared.People.Any(p => p.Access.Any(a => a.Panel == panelId || (a.PanelGroup is Guid g && groups.Contains(g))))
                || shared.Schedules.Any(s => s.Panels.Contains(panelId) || (s.PanelGroup is Guid g && groups.Contains(g)));
        }

        private string? SamePasscode(SharedProgramming next, IReadOnlyDictionary<Guid, KeptPasscode> kept)
        {
            // Two people with the same passcode would be refused by every panel they share: said now instead.
            var seen = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Person person in next.People)
            {
                if (!kept.TryGetValue(person.Id, out KeptPasscode? k)) continue;
                string? plain = Open(k.Sealed);
                if (plain == null) continue;
                if (seen.TryGetValue(plain, out string? other)) return person.Name + " and " + other + " have the same passcode; each person needs their own.";
                seen[plain] = person.Name;
            }

            return null;
        }

        private string? Stamp(Guid person)
        {
            lock (_gate) return _passcodes.TryGetValue(person, out KeptPasscode? k) ? k.Stamp : null;
        }

        private string? Open(string sealedText)
        {
            try
            {
                return _openPasscode(sealedText);
            }
            catch (Exception)
            {
                // Never logged with details: they could be about the secret.
                return null;
            }
        }

        private PanelMemory MemoryOf(Guid panelId)
        {
            if (!_memory.TryGetValue(panelId, out PanelMemory? memory))
            {
                memory = new PanelMemory();
                _memory[panelId] = memory;
            }

            return memory;
        }

        private void SaveMemory()
        {
            try
            {
                _store.SaveMemory(_memory);
            }
            catch (Exception ex)
            {
                _log("Saving what was written to each panel failed.", ex);
            }
        }

        private static PanelSync Waiting(Guid id, string why) => new PanelSync(id, PanelSyncState.Waiting, 0, Array.Empty<PanelDifference>(), new[] { why });

        private void Raise()
        {
            try
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                _log("A listener to shared programming failed.", ex);
            }
        }

        private void Run(Task task)
        {
            lock (_gate) _pending = Task.WhenAll(_pending, task.ContinueWith(t => { }, TaskScheduler.Default));
        }

        private T Safe<T>(Func<T> read, T fallback, string what)
        {
            try
            {
                return read();
            }
            catch (Exception ex)
            {
                _log("Could not read " + what + "; starting without it.", ex);
                return fallback;
            }
        }
    }
}
