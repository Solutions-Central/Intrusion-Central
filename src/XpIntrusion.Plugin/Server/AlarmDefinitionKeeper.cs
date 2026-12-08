using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using VideoOS.Platform;
using XpIntrusion.Core.Access;
using XpIntrusion.Core.Alarms;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// Makes each panel's XProtect alarm definitions when the panel comes online, and keeps them: one each for the
    /// Access Control categories Alarm, Trouble and Warning (see <see cref="IntrusionAlarms"/>), with the panel's units as
    /// their sources. It never deletes one, and leaves everything an administrator can change as they left it. From then
    /// on XProtect raises those alarms itself, with the unit's cameras and Smart Map place, and the plugin's own alarms
    /// for the same kinds stay off (<see cref="HandedOver"/>). An alarm from these definitions is closed only when the
    /// panel reports its condition over (<see cref="AlarmClosing"/>).
    /// Everything runs on one thread of its own, one thing at a time: neither the panels nor the history wait on it.
    /// </summary>
    internal sealed class AlarmDefinitionKeeper : IDisposable
    {
        private static readonly TimeSpan First = TimeSpan.FromSeconds(45);
        private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

        private readonly PanelHub _hub;
        private readonly Func<IReadOnlyList<AccessIntegration>> _integrations;
        private readonly Guid _accessPlugin;
        private readonly Action<string, Exception?> _log;
        private readonly BlockingCollection<Action> _work = new BlockingCollection<Action>(5000);
        private readonly Thread _thread;
        private readonly Timer _timer;
        private readonly Dictionary<Guid, PanelState> _seen = new Dictionary<Guid, PanelState>();
        private readonly Dictionary<Guid, ConnectionState> _connections = new Dictionary<Guid, ConnectionState>();
        private volatile IReadOnlyList<KeptDefinition> _kept;
        private IReadOnlyList<ExistingDefinition> _existing = Array.Empty<ExistingDefinition>();
        private EventServerAlarmServices? _services;
        private bool _servicesFailed;
        private string _lastProblem = string.Empty;
        private int _syncQueued;
        private volatile bool _closed;

        public AlarmDefinitionKeeper(PanelHub hub, Func<IReadOnlyList<AccessIntegration>> integrations, Guid accessPlugin, Action<string, Exception?> log)
        {
            _hub = hub ?? throw new ArgumentNullException(nameof(hub));
            _integrations = integrations ?? throw new ArgumentNullException(nameof(integrations));
            _accessPlugin = accessPlugin;
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _kept = Load();
            _thread = new Thread(Run) { IsBackground = true, Name = "Intrusion alarm definitions" };
            _thread.Start();
            _timer = new Timer(_ => QueueSync(), null, First, Every);
            _hub.Changed += OnSiteChanged;
        }

        public static string FilePath => Path.Combine(DataFolder.Path, "alarm-definitions.txt");

        /// <summary>
        /// Whether the plugin leaves out its own alarm for this event: the panel has the plugin's definition for its
        /// category (or had it, until an administrator deleted it), and XProtect raises that alarm itself.
        /// </summary>
        public bool HandedOver(PanelEvent e) => AlarmDefinitionPlanner.HandedOver(e, _kept);

        /// <summary>Looks again in a few seconds: a panel came online, or its units changed.</summary>
        public void Soon()
        {
            if (!_closed) _timer.Change(TimeSpan.FromSeconds(10), Every);
        }

        public void Dispose()
        {
            _closed = true;
            _hub.Changed -= OnSiteChanged;
            _timer.Dispose();
            _work.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(5));
            _services?.Dispose();
        }

        /// <summary>The hub calls this while it holds its lock: the snapshot is handed on and looked at on this keeper's own thread.</summary>
        private void OnSiteChanged(object? sender, SiteSnapshot snapshot)
        {
            if (_closed) return;
            if (!_work.TryAdd(() => Look(snapshot))) _log("Alarm definitions: too much waiting; a change of panel state was not looked at for closing alarms.", null);
        }

        private void QueueSync()
        {
            if (_closed || Interlocked.Exchange(ref _syncQueued, 1) == 1) return;
            if (!_work.TryAdd(() =>
            {
                Interlocked.Exchange(ref _syncQueued, 0);
                Sync();
            })) Interlocked.Exchange(ref _syncQueued, 0);
        }

        private void Run()
        {
            foreach (Action work in _work.GetConsumingEnumerable())
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    Problem("Alarm definitions: " + ex.GetType().Name + ".", ex);
                }
            }
        }

        /// <summary>What changed on each panel since it was last looked at: a panel coming online is looked after soon, and alarms the panel reports over are closed.</summary>
        private void Look(SiteSnapshot snapshot)
        {
            foreach (PanelState panel in snapshot.Panels)
            {
                bool cameOnline = panel.Connection == ConnectionState.Online
                    && (!_connections.TryGetValue(panel.Id, out ConnectionState was) || was != ConnectionState.Online);
                _connections[panel.Id] = panel.Connection;
                if (cameOnline) Soon();

                _seen.TryGetValue(panel.Id, out PanelState? before);
                _seen[panel.Id] = panel;
                if (before == null || ReferenceEquals(before, panel)) continue;

                // Only a panel that has definitions of the plugin's has alarms of theirs to close.
                if (!_kept.Any(k => k.PanelId == panel.Id && !k.Removed)) continue;
                IReadOnlyList<AlarmCondition> ended = AlarmClosing.Ended(before, panel);
                if (ended.Count > 0) Close(panel.Id, ended);
            }
        }

        private EventServerAlarmServices? Services()
        {
            if (_services != null || _servicesFailed) return _services;
            try
            {
                _services = new EventServerAlarmServices();
            }
            catch (Exception ex)
            {
                // Without the Event Server's own services, nothing is made: the plugin's own alarms go on as before.
                _servicesFailed = true;
                Problem("Alarm definitions: the Event Server's alarm services could not be reached; the plugin raises its own alarms.", ex);
            }

            return _services;
        }

        /// <summary>Makes what each online panel is missing and keeps the sources of what it has in step with its units.</summary>
        private void Sync()
        {
            EventServerAlarmServices? services = Services();
            if (services == null) return;

            IReadOnlyDictionary<string, Guid> units = _integrations().SelectMany(i => i.UnitIds).GroupBy(u => u.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
            List<PanelState> online = _hub.Current.Panels.Where(p => p.Connection == ConnectionState.Online).ToList();
            if (online.Count == 0 || units.Count == 0) return;

            IReadOnlyList<KeyValuePair<Guid, string>> listed = services.Categories();
            var categories = new Dictionary<EventCategory, Guid>();
            foreach (AlarmDefinitionSpec spec in IntrusionAlarms.Definitions)
            {
                Guid? id = IntrusionAlarms.ResolveCategory(spec.Category, _accessPlugin, listed);
                if (id != null) categories[spec.Category] = id.Value;
            }

            IReadOnlyList<(int Number, string Name, Guid Id)> priorities = services.Priorities();
            _existing = services.Definitions();
            IReadOnlyList<KeptDefinition> kept = _kept;
            ServerId server = EnvironmentManager.Instance.MasterSite.ServerId;

            foreach (PanelState panel in online)
            {
                DefinitionPlan plan = AlarmDefinitionPlanner.Plan(panel.Id, panel.Name, units, kept, _existing, categories.Keys.ToList());
                int created = 0, updated = 0, renamed = 0, failed = 0;
                var done = new List<KeptDefinition>(plan.Kept);
                foreach (DefinitionAction action in plan.Actions)
                {
                    List<FQID> sources = action.Sources.Select(id => new FQID(server, Guid.Empty, id, FolderType.No, Kind.AccessControlUnit)).ToList();
                    bool ok;
                    switch (action.Change)
                    {
                        case DefinitionChange.Create:
                            ok = services.Create(action.DefinitionId, action.Name, AlarmDefinitionPlanner.Description(action.Category), categories[action.Category], Priority(priorities, action.Priority), sources);
                            if (ok) created++;
                            else done.RemoveAll(k => k.PanelId == panel.Id && k.DefinitionId == action.DefinitionId);
                            break;
                        case DefinitionChange.UpdateSources:
                            ok = services.Update(action.DefinitionId, sources, null);
                            if (ok) updated++;
                            break;
                        default:
                            ok = services.Update(action.DefinitionId, null, action.Name);
                            if (ok) renamed++;
                            break;
                    }

                    if (!ok) failed++;
                }

                kept = done;
                if (created + updated + renamed + failed > 0)
                {
                    _log("Panel " + panel.Id.ToString("D") + ": alarm definitions: created " + created + ", sources updated " + updated + ", renamed " + renamed
                        + (failed > 0 ? ", refused " + failed : string.Empty) + ".", null);
                }
            }

            if (!SameKept(kept, _kept))
            {
                _kept = kept;
                Save(kept);
            }

            List<EventCategory> missing = IntrusionAlarms.Definitions.Select(d => d.Category).Where(c => !categories.ContainsKey(c)).ToList();
            if (missing.Count > 0) Problem("Alarm definitions: the Event Server does not list the category " + string.Join(", ", missing) + " yet; none is made for it.", null);
            _existing = services.Definitions();
        }

        /// <summary>Closes the open alarms of the panel's definitions whose condition the panel reports over.</summary>
        private void Close(Guid panelId, IReadOnlyList<AlarmCondition> ended)
        {
            EventServerAlarmServices? services = Services();
            if (services == null) return;

            Dictionary<string, Guid> units = _integrations().SelectMany(i => i.UnitIds).GroupBy(u => u.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
            int closed = 0;
            foreach (IGrouping<EventCategory, AlarmCondition> group in ended.GroupBy(c => IntrusionAlarms.CategoryOf(c.Kind)))
            {
                KeptDefinition? entry = _kept.FirstOrDefault(k => k.PanelId == panelId && k.Category == group.Key && !k.Removed);
                if (entry == null) continue;
                ExistingDefinition? definition = _existing.FirstOrDefault(d => d.Id == entry.DefinitionId);
                if (definition == null)
                {
                    _existing = services.Definitions();
                    definition = _existing.FirstOrDefault(d => d.Id == entry.DefinitionId);
                    if (definition == null) continue;
                }

                IReadOnlyList<OpenAlarm> open = services.OpenAlarms(definition.Name);
                foreach (AlarmCondition condition in group)
                {
                    if (!units.TryGetValue(condition.UnitId, out Guid unit)) continue;
                    foreach (OpenAlarm alarm in open.Where(a => AlarmClosing.Closes(condition, a, definition.Name, unit)))
                    {
                        // Raised by this very definition, as the alarm itself says: never one another definition of the same name raised.
                        if (!services.RaisedBy(alarm.Id, definition.Id)) continue;
                        services.Close(alarm.Id, AlarmClosing.Reason(condition.Kind));
                        closed++;
                    }
                }
            }

            if (closed > 0) _log("Panel " + panelId.ToString("D") + ": closed " + closed + " alarm(s) the panel reports over.", null);
        }

        private static Guid Priority(IReadOnlyList<(int Number, string Name, Guid Id)> priorities, Core.Events.AlarmPriority wanted)
        {
            string name = wanted.ToString();
            (int Number, string Name, Guid Id) byName = priorities.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (byName.Id != Guid.Empty) return byName.Id;
            (int Number, string Name, Guid Id) byNumber = priorities.FirstOrDefault(p => p.Number == (int)wanted);
            return byNumber.Id;
        }

        private static bool SameKept(IReadOnlyList<KeptDefinition> a, IReadOnlyList<KeptDefinition> b) =>
            a.Count == b.Count && !a.Except(b).Any();

        private IReadOnlyList<KeptDefinition> Load()
        {
            try
            {
                return File.Exists(FilePath) ? AlarmDefinitionPlanner.Parse(File.ReadAllText(FilePath)) : Array.Empty<KeptDefinition>();
            }
            catch (Exception ex)
            {
                _log("Could not read " + FilePath + "; definitions are looked for by name.", ex);
                return Array.Empty<KeptDefinition>();
            }
        }

        private void Save(IReadOnlyList<KeptDefinition> kept)
        {
            try
            {
                File.WriteAllText(FilePath, AlarmDefinitionPlanner.ToText(kept));
            }
            catch (Exception ex)
            {
                _log("Could not write " + FilePath + ".", ex);
            }
        }

        /// <summary>A problem is written once, until it changes: the keeper tries every few minutes.</summary>
        private void Problem(string text, Exception? ex)
        {
            string key = text + (ex?.GetType().Name ?? string.Empty);
            if (key == _lastProblem) return;
            _lastProblem = key;
            _log(text, ex);
        }
    }
}
