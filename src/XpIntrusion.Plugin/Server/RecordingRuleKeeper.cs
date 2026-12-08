using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using XpIntrusion.Core.Access;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Recording;
using XpIntrusion.Core.Text;
using XpIntrusion.Plugin.Link;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// The Event Server's side of the recording rules made in the Management Client (Rules and Events, Intrusion
    /// Events, Recording Rules):
    ///  - Works out where rules can come from: the rule group XProtect gives each of this plugin's Access Control
    ///    systems (one per integration) and each of their units, read from XProtect's REST API and matched to the
    ///    plugin's own units by XProtect's ids for them. Only the Event Server knows which systems are this plugin's.
    ///  - Reads the plugin's rules, so the plugin's own recording leaves alone what XProtect now records for itself.
    ///  - Keeps the rules for every panel in step when an integration is added or removed: their sources become all
    ///    of the Intrusion systems again. Nothing else in a rule is changed here, and no rule is made or removed.
    /// It reads and changes XProtect as the account the Event Server runs as. All of it runs on a timer thread.
    /// </summary>
    internal sealed class RecordingRuleKeeper : IDisposable
    {
        private static readonly TimeSpan First = TimeSpan.FromSeconds(50);
        private static readonly TimeSpan Every = TimeSpan.FromMinutes(3);

        /// <summary>The units' rule groups are walked again at most this often for the Management Client's page.</summary>
        private static readonly TimeSpan UnitsAtMostEvery = TimeSpan.FromSeconds(60);

        private readonly Func<IReadOnlyList<AccessIntegration>> _integrations;
        private readonly Guid _accessPlugin;
        private readonly Action<string, Exception?> _log;
        private readonly Timer _timer;
        private readonly object _gate = new object();
        private readonly XProtectRest _rest = XProtectRest.ForEventServer();
        private IReadOnlyDictionary<PanelEventKind, IReadOnlyList<string>?> _covered = new Dictionary<PanelEventKind, IReadOnlyList<string>?>();
        private RecordingSources _sources = RecordingSources.None;
        private DateTime _unitsAt = DateTime.MinValue;
        private string _unitsFor = string.Empty;
        private string _lastProblem = string.Empty;
        private bool _closed;

        public RecordingRuleKeeper(Func<IReadOnlyList<AccessIntegration>> integrations, Guid accessPlugin, Action<string, Exception?> log)
        {
            _integrations = integrations ?? throw new ArgumentNullException(nameof(integrations));
            _accessPlugin = accessPlugin;
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _timer = new Timer(_ => Run(), null, First, Every);
        }

        /// <summary>
        /// Whether XProtect records this event for itself, by one of the plugin's rules that is on: the plugin's own
        /// recording then leaves it alone. False until the rules have been read.
        /// </summary>
        public bool RecordedByXProtect(PanelEvent e)
        {
            IReadOnlyDictionary<PanelEventKind, IReadOnlyList<string>?> covered = Volatile.Read(ref _covered);
            return RecordingRulePlan.Covers(covered, e);
        }

        /// <summary>Reads the rules again soon: an integration's units changed.</summary>
        public void Soon()
        {
            if (!_closed) _timer.Change(TimeSpan.FromSeconds(5), Every);
        }

        /// <summary>
        /// For the Management Client's page: the sources as they are now, with every unit's rule group, after reading
        /// the rules again (a save on the page is then reflected here at once).
        /// </summary>
        public (RecordingSources Sources, string Problem) SourcesNow()
        {
            lock (_gate)
            {
                try
                {
                    RecordingSources sources = Sources(fresh: DateTime.UtcNow - _unitsAt >= UnitsAtMostEvery);
                    ReadRules(sources);
                    return (sources, string.Empty);
                }
                catch (Exception ex)
                {
                    _log("The recording rules' sources could not be worked out.", ex);
                    return (RecordingSources.None, "The Event Server could not read XProtect's Access Control systems: " + ex.GetBaseException().Message);
                }
            }
        }

        public void Dispose()
        {
            _closed = true;
            _timer.Dispose();
        }

        private void Run()
        {
            if (_closed || !Monitor.TryEnter(_gate)) return;
            try
            {
                // The units are walked again only when an integration's units changed: telling a rule for every panel from one
                // limited to some parts needs them.
                RecordingSources sources = Sources(fresh: false);
                IReadOnlyList<ExistingRule> rules = ReadRules(sources);
                KeepSystemsInStep(rules, sources);
                _lastProblem = string.Empty;
            }
            catch (Exception ex)
            {
                // Said once until it changes: the plugin goes on recording for itself meanwhile.
                string problem = ex.GetBaseException().Message;
                if (problem != _lastProblem) _log("The recording rules could not be read; the plugin records for itself meanwhile.", ex);
                _lastProblem = problem;
                Volatile.Write(ref _covered, new Dictionary<PanelEventKind, IReadOnlyList<string>?>());
            }
            finally
            {
                Monitor.Exit(_gate);
            }
        }

        private IReadOnlyList<ExistingRule> ReadRules(RecordingSources sources)
        {
            IReadOnlyList<ExistingRule> rules = ExistingRule.ReadAll(_rest.Get("rules"));
            Volatile.Write(ref _covered, RecordingRulePlan.Covered(rules, sources));
            return rules;
        }

        /// <summary>
        /// A rule for every panel names every Intrusion system. When an integration was added or removed since, its
        /// sources are made all of them again, and so are its stop sources where they named the systems too.
        /// </summary>
        private void KeepSystemsInStep(IReadOnlyList<ExistingRule> rules, RecordingSources sources)
        {
            if (!sources.IsKnown) return;
            var systems = new HashSet<string>(sources.Systems, StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<PanelEventKind, ExistingRule> ours in RecordingRulePlan.Ours(rules))
            {
                ExistingRule rule = ours.Value;

                // A rule for every panel names only systems; one limited to some parts names their units, and is left alone.
                bool startsFromSystems = rule.StartSources.Count > 0 && rule.StartSources.All(s => sources.UnitOf(s) == null && s.IndexOf('/') < 0);
                if (!startsFromSystems || systems.SetEquals(rule.StartSources)) continue;

                Json patch = Json.Obj().Set("startEventSources", List(sources.Systems));
                bool stopsFromSystems = rule.StopSources.Count > 0 && rule.StopSources.All(s => sources.UnitOf(s) == null && s.IndexOf('/') < 0);
                if (stopsFromSystems) patch.Set("stopEventSources", List(sources.Systems));
                _rest.Patch("rules/" + rule.Id, patch);
                _log("Recording rule for " + EventCatalog.Of(ours.Key).Name + ": now from all " + sources.Systems.Count + " Intrusion system(s).", null);
            }
        }

        private static Json List(IEnumerable<string> groups)
        {
            Json list = Json.Arr();
            foreach (string group in groups) list.Add(Json.Obj().Set("type", RecordingRules.RuleGroupType).Set("id", group));
            return list;
        }

        /// <summary>
        /// The Intrusion systems' rule groups and every unit's: XProtect's REST API lists each Access Control system with
        /// its rule group, and its units as a tree under it. A system is this plugin's when its units carry the ids XProtect
        /// gives this plugin's units. Walked again when the plugin's units changed, or with <paramref name="fresh"/>.
        /// </summary>
        private RecordingSources Sources(bool fresh)
        {
            IReadOnlyList<AccessIntegration> integrations = _integrations();
            var byXProtectId = new Dictionary<Guid, string>();
            foreach (AccessIntegration integration in integrations)
            {
                foreach (KeyValuePair<string, Guid> unit in integration.UnitIds) byXProtectId[unit.Value] = unit.Key;
            }

            if (byXProtectId.Count == 0) return RecordingSources.None;

            string fingerprint = string.Join(",", byXProtectId.Keys.OrderBy(k => k).Select(k => k.ToString("N")));
            if (!fresh && _sources.IsKnown && _unitsFor == fingerprint) return _sources;

            var systems = new List<string>();
            var units = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Json system in _rest.Get("accessControlSystems")["array"].Items)
            {
                string id = system["id"].Text ?? string.Empty;
                string group = system["ruleGroup"]["id"].Text ?? string.Empty;
                if (id.Length == 0 || group.Length == 0) continue;

                // Its top units: this plugin's panels, if it is one of this plugin's systems.
                IReadOnlyList<Json> top = _rest.Get("accessControlSystems/" + id + "/accessControlUnits")["array"].Items;
                if (!top.Any(u => Guid.TryParse(u["id"].Text, out Guid uid) && byXProtectId.ContainsKey(uid))) continue;
                systems.Add(group);
                Walk(top, byXProtectId, units);
            }

            var found = new RecordingSources(systems, units);
            _sources = found;
            _unitsFor = fingerprint;
            _unitsAt = DateTime.UtcNow;
            return found;
        }

        /// <summary>Each unit's rule group, down the tree; a point has nothing under it, so it is not asked.</summary>
        private void Walk(IReadOnlyList<Json> level, IReadOnlyDictionary<Guid, string> byXProtectId, Dictionary<string, string> units)
        {
            foreach (Json unit in level)
            {
                if (!Guid.TryParse(unit["id"].Text, out Guid id) || !byXProtectId.TryGetValue(id, out string? key)) continue;
                string group = unit["ruleGroup"]["id"].Text ?? string.Empty;
                if (group.Length > 0) units[key] = group;

                bool point = key.StartsWith("a:", StringComparison.Ordinal) && key.Split(':').Length == 4;
                if (point || key.StartsWith("d:", StringComparison.Ordinal) || key.StartsWith("o:", StringComparison.Ordinal) || key.StartsWith("v:", StringComparison.Ordinal)) continue;
                Walk(_rest.Get("accessControlUnits/" + unit["id"].Text + "/accessControlUnits")["array"].Items, byXProtectId, units);
            }
        }
    }
}
