using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Access;
using XpIntrusion.Core.Alarms;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Recording
{
    /// <summary>When a recording rule stops recording.</summary>
    public enum RecordingStop
    {
        /// <summary>When the same thing says the condition is over: Point Restored, Point Unbypassed, Door Locked.</summary>
        WhenItRestores = 0,

        /// <summary>When an area is disarmed.</summary>
        WhenAreaDisarmed,

        /// <summary>After a set time, XProtect's own timer.</summary>
        AfterTime,

        /// <summary>The rule was changed under Rules to stop some other way. Shown as it is; set again only when chosen on the page.</summary>
        Other,
    }

    /// <summary>
    /// What one recording rule should do: record on one kind of event, everywhere (every Intrusion panel) or only
    /// on the parts chosen, stopping as chosen.
    /// </summary>
    /// <param name="BeforeSeconds">How much is kept from before the event (XProtect's pre-buffer).</param>
    /// <param name="AfterSeconds">How long recording goes on after the stop event; for <see cref="RecordingStop.AfterTime"/>, how long it records.</param>
    /// <param name="AppliesTo">
    /// The parts it is limited to, by this plugin's unit ids ("p:{panel}", "a:{panel}:{area}", "a:{panel}:{area}:{point}",
    /// "d:{panel}:{door}"). Empty: every Intrusion panel, including ones added later.
    /// </param>
    public sealed record RecordingChoice(PanelEventKind Kind, bool On, RecordingStop Stop, int BeforeSeconds, int AfterSeconds, IReadOnlyList<string> AppliesTo)
    {
        public bool AllPanels => AppliesTo.Count == 0;

        public bool SameAs(RecordingChoice? other) =>
            other != null && other.Kind == Kind && other.On == On && other.Stop == Stop && other.BeforeSeconds == BeforeSeconds && other.AfterSeconds == AfterSeconds
            && new HashSet<string>(AppliesTo, StringComparer.Ordinal).SetEquals(other.AppliesTo);
    }

    /// <summary>
    /// The XProtect rules the plugin keeps for recording (Management Client: Rules and Events, Intrusion Events,
    /// Recording Rules): one per kind of event, for every Intrusion panel, made the way an administrator would
    /// make it under Rules ("Perform an action on an event", the Access Control event, from the Access Control
    /// systems; start recording on the devices from metadata, which are the cameras associated with the point;
    /// stop on the restoring event or after a time). The user decided on 2026-12-08: one rule per event, not
    /// per point; Point Alarm and Point Faulted on by default, the others off.
    /// </summary>
    public static class RecordingRules
    {
        /// <summary>The kinds of event the page offers, in the order it lists them.</summary>
        public static IReadOnlyList<PanelEventKind> Kinds { get; } = new[]
        {
            PanelEventKind.PointAlarm,
            PanelEventKind.PointFaulted,
            PanelEventKind.PointTrouble,
            PanelEventKind.PointBypassed,
            PanelEventKind.DoorCycled,
            PanelEventKind.DoorUnlocked,
            PanelEventKind.AreaAllOn,
            PanelEventKind.AreaPartOn,
            PanelEventKind.AreaDisarmed,
        };

        public const string NamePrefix = "Intrusion: Record on ";

        /// <summary>XProtect's event group for an Access Control event, as a rule names it.</summary>
        public const string AccessControlEventGroup = "AccessControlEvent";

        /// <summary>The source type a rule names an Access Control system or unit by.</summary>
        public const string RuleGroupType = "accessControlRuleGroups";

        /// <summary>XProtect's camera id that means "the cameras associated with what the event came from".</summary>
        public static readonly Guid EventCameras = new Guid("11111111-1111-1111-1111-111111111111");

        /// <summary>The seconds the page offers for before and after.</summary>
        public static IReadOnlyList<int> SecondsChoices { get; } = new[] { 0, 3, 5, 10, 15, 30, 60, 120, 300, 600 };

        public static bool Offered(PanelEventKind kind) => Kinds.Contains(kind);

        /// <summary>"Intrusion: Record on Point Alarm".</summary>
        public static string Name(PanelEventKind kind) => NamePrefix + EventCatalog.Of(kind).Name;

        /// <summary>The words in a rule's description that say which of the plugin's rules it is, whatever it was renamed to.</summary>
        public static string Marker(PanelEventKind kind) => "[intrusion-recording:" + kind + "]";

        public static string Description(PanelEventKind kind) =>
            "Made by the Intrusion plugin and kept from the Management Client (Rules and Events, Intrusion Events, Recording Rules). "
            + "Records the cameras associated with the point, area or door on " + EventCatalog.Of(kind).Name + ". " + Marker(kind);

        /// <summary>The kind of event a rule of the plugin's records on, from its description's marker, or else its exact name.</summary>
        public static PanelEventKind? KindOf(string? name, string? description)
        {
            string text = description ?? string.Empty;
            int at = text.IndexOf("[intrusion-recording:", StringComparison.Ordinal);
            if (at >= 0)
            {
                int end = text.IndexOf(']', at);
                string value = end > at ? text.Substring(at + 21, end - at - 21) : string.Empty;
                if (Enum.TryParse(value, out PanelEventKind marked) && Offered(marked)) return marked;
            }

            foreach (PanelEventKind kind in Kinds)
            {
                if (string.Equals(name, Name(kind), StringComparison.Ordinal)) return kind;
            }

            return null;
        }

        /// <summary>How the page proposes a rule nobody has made yet.</summary>
        public static RecordingChoice Default(PanelEventKind kind)
        {
            switch (kind)
            {
                case PanelEventKind.PointAlarm: return new RecordingChoice(kind, true, RecordingStop.WhenAreaDisarmed, 5, 5, Array.Empty<string>());
                case PanelEventKind.PointFaulted: return new RecordingChoice(kind, true, RecordingStop.WhenItRestores, 5, 5, Array.Empty<string>());
                default: return new RecordingChoice(kind, false, RecordingStop.AfterTime, 5, 30, Array.Empty<string>());
            }
        }

        /// <summary>The ways a rule for this kind can stop.</summary>
        public static IReadOnlyList<RecordingStop> Stops(PanelEventKind kind)
        {
            var stops = new List<RecordingStop>();
            if (RestoreOf(kind) != null) stops.Add(RecordingStop.WhenItRestores);
            if (IsPointEvent(kind)) stops.Add(RecordingStop.WhenAreaDisarmed);
            stops.Add(RecordingStop.AfterTime);
            return stops;
        }

        /// <summary>The event that says the condition is over, on the same point or door; null where there is none to wait for.</summary>
        public static PanelEventKind? RestoreOf(PanelEventKind kind)
        {
            switch (kind)
            {
                case PanelEventKind.PointAlarm:
                case PanelEventKind.PointFaulted:
                case PanelEventKind.PointTrouble:
                    return PanelEventKind.PointRestored;
                case PanelEventKind.PointBypassed:
                    return PanelEventKind.PointUnbypassed;
                case PanelEventKind.DoorUnlocked:
                    return PanelEventKind.DoorLocked;
                default:
                    return null;
            }
        }

        /// <summary>The event a stop waits for, or null for a timer.</summary>
        public static PanelEventKind? StopEvent(PanelEventKind kind, RecordingStop stop) =>
            stop == RecordingStop.WhenItRestores ? RestoreOf(kind)
            : stop == RecordingStop.WhenAreaDisarmed ? PanelEventKind.AreaDisarmed
            : (PanelEventKind?)null;

        public static bool IsPointEvent(PanelEventKind kind) =>
            kind == PanelEventKind.PointAlarm || kind == PanelEventKind.PointFaulted || kind == PanelEventKind.PointTrouble || kind == PanelEventKind.PointBypassed;

        /// <summary>
        /// XProtect's id for an Access Control event type the plugin declares: name-based on the plugin's own id and
        /// the event type's id ("event.PointAlarm"), as XProtect Access makes it. Checked against the ids XProtect lists.
        /// </summary>
        public static Guid EventTypeId(Guid accessPlugin, PanelEventKind kind) => NameBasedGuid.Create(accessPlugin, AccessModel.EventTypeId(kind));

        /// <summary>XProtect's id for an access control unit: name-based on its system's id and the plugin's id for the unit.</summary>
        public static Guid UnitId(Guid accessSystem, string unitKey) => NameBasedGuid.Create(accessSystem, unitKey);

        public static string EventText(PanelEventKind kind) => EventCatalog.Of(kind).Name;

        /// <summary>"When It Restores", "When the Area Is Disarmed", "After a Set Time".</summary>
        public static string StopText(RecordingStop stop)
        {
            switch (stop)
            {
                case RecordingStop.WhenItRestores: return "When It Restores";
                case RecordingStop.WhenAreaDisarmed: return "When the Area Is Disarmed";
                case RecordingStop.AfterTime: return "After a Set Time";
                default: return "As Set Under Rules";
            }
        }

        /// <summary>"When It Restores" says what restores it for doors and bypasses.</summary>
        public static string StopText(PanelEventKind kind, RecordingStop stop) =>
            stop == RecordingStop.WhenItRestores && kind == PanelEventKind.PointBypassed ? "When It Is Unbypassed"
            : stop == RecordingStop.WhenItRestores && kind == PanelEventKind.DoorUnlocked ? "When It Locks"
            : StopText(stop);

        /// <summary>"5 Seconds", "1 Minute", "2 Minutes".</summary>
        public static string SecondsText(int seconds)
        {
            if (seconds >= 60 && seconds % 60 == 0)
            {
                int minutes = seconds / 60;
                return minutes.ToString(CultureInfo.InvariantCulture) + (minutes == 1 ? " Minute" : " Minutes");
            }

            return seconds.ToString(CultureInfo.InvariantCulture) + (seconds == 1 ? " Second" : " Seconds");
        }
    }

    /// <summary>One XProtect rule as the REST API lists it, with what a recording rule cares about.</summary>
    public sealed class ExistingRule
    {
        public string Id { get; private set; } = string.Empty;

        public string Name { get; private set; } = string.Empty;

        public string Description { get; private set; } = string.Empty;

        public bool Enabled { get; private set; }

        public string StartEventGroup { get; private set; } = string.Empty;

        public string StartEventType { get; private set; } = string.Empty;

        public IReadOnlyList<string> StartSources { get; private set; } = Array.Empty<string>();

        public string StopRuleType { get; private set; } = string.Empty;

        public string StopEventGroup { get; private set; } = string.Empty;

        public string StopEventType { get; private set; } = string.Empty;

        public IReadOnlyList<string> StopSources { get; private set; } = Array.Empty<string>();

        public int TimerSeconds { get; private set; }

        /// <summary>XProtect's start delay: negative for a pre-buffer.</summary>
        public int StartDelay { get; private set; }

        public int StopDelay { get; private set; }

        public string StartActions { get; private set; } = string.Empty;

        /// <summary>The kind of the plugin's recording rule this is, or null for any other rule.</summary>
        public PanelEventKind? Kind => RecordingRules.KindOf(Name, Description);

        /// <summary>Every rule in a REST answer ({"array":[…]}), or the one rule of {"data":{…}}.</summary>
        public static IReadOnlyList<ExistingRule> ReadAll(Json answer)
        {
            if (answer is null) throw new ArgumentNullException(nameof(answer));
            IEnumerable<Json> items = answer["array"].Items.Count > 0 ? answer["array"].Items : answer["data"].Exists ? new[] { answer["data"] } : Array.Empty<Json>();
            return items.Select(Read).Where(r => r.Id.Length > 0).ToList();
        }

        public static ExistingRule Read(Json rule)
        {
            if (rule is null) throw new ArgumentNullException(nameof(rule));
            return new ExistingRule
            {
                Id = rule["id"].Text ?? string.Empty,
                Name = rule["name"].Text ?? rule["displayName"].Text ?? string.Empty,
                Description = rule["description"].Text ?? string.Empty,
                Enabled = rule["enabled"].Bool ?? false,
                StartEventGroup = rule["startEventGroup"].Text ?? string.Empty,
                StartEventType = rule["startEventType"].Text ?? string.Empty,
                StartSources = Sources(rule["startEventSources"]),
                StopRuleType = rule["stopRuleType"].Text ?? string.Empty,
                StopEventGroup = rule["stopEventGroup"].Text ?? string.Empty,
                StopEventType = rule["stopEventType"].Text ?? string.Empty,
                StopSources = Sources(rule["stopEventSources"]),
                TimerSeconds = rule["timerTime"].Int ?? 0,
                StartDelay = rule["start.StartRecording.Delay"].Int ?? 0,
                StopDelay = rule["stop.StopRecording.Delay"].Int ?? 0,
                StartActions = rule["startActions"].Text ?? string.Empty,
            };
        }

        /// <summary>The rule groups a rule names as sources, lower case; other kinds of source are kept by type and id.</summary>
        private static IReadOnlyList<string> Sources(Json list) =>
            list.Items.Select(s => (s["type"].Text ?? string.Empty) == RecordingRules.RuleGroupType ? (s["id"].Text ?? string.Empty).ToLowerInvariant() : (s["type"].Text ?? "?") + "/" + (s["id"].Text ?? string.Empty))
                .Where(s => s.Length > 0).ToList();
    }

    /// <summary>
    /// Where rules can come from, as XProtect names it: the rule group of every Intrusion Access Control system
    /// (one per integration, each covering everything in it), and each unit's own rule group by the plugin's id for
    /// the unit. Worked out by the Event Server from XProtect's REST API and its own access control service.
    /// </summary>
    public sealed class RecordingSources
    {
        public RecordingSources(IReadOnlyList<string> systems, IReadOnlyDictionary<string, string> units)
        {
            Systems = (systems ?? Array.Empty<string>()).Select(s => s.ToLowerInvariant()).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> unit in units ?? new Dictionary<string, string>()) map[unit.Key] = unit.Value.ToLowerInvariant();
            Units = map;
        }

        public static RecordingSources None { get; } = new RecordingSources(Array.Empty<string>(), new Dictionary<string, string>());

        /// <summary>The rule group of each Intrusion Access Control system: a rule for every panel names all of them.</summary>
        public IReadOnlyList<string> Systems { get; }

        /// <summary>Each unit's rule group, by the plugin's id for the unit.</summary>
        public IReadOnlyDictionary<string, string> Units { get; }

        public bool IsKnown => Systems.Count > 0;

        /// <summary>The plugin's unit id for a rule group, or null when it is not one of this plugin's units.</summary>
        public string? UnitOf(string ruleGroup)
        {
            foreach (KeyValuePair<string, string> unit in Units)
            {
                if (string.Equals(unit.Value, ruleGroup, StringComparison.OrdinalIgnoreCase)) return unit.Key;
            }

            return null;
        }

        /// <summary>
        /// The units an event's unit lies within, itself first: a point is in its area and its panel, an area and a
        /// door in their panel.
        /// </summary>
        public static IReadOnlyList<string> Within(string unitKey)
        {
            var within = new List<string> { unitKey };
            string[] parts = unitKey.Split(':');
            if (parts.Length < 2) return within;
            if (parts[0] == "a" && parts.Length == 4) within.Add("a:" + parts[1] + ":" + parts[2]);
            if (parts[0] != "p") within.Add("p:" + parts[1]);
            return within;
        }
    }

    /// <summary>A change to XProtect's rules that saving the page makes.</summary>
    public sealed class RuleChange
    {
        private RuleChange(PanelEventKind kind, string ruleId, Json body)
        {
            Kind = kind;
            RuleId = ruleId;
            Body = body;
        }

        public PanelEventKind Kind { get; }

        /// <summary>The rule changed, or empty for a rule to make.</summary>
        public string RuleId { get; }

        public bool IsCreate => RuleId.Length == 0;

        /// <summary>The whole rule to make, or only the fields to change.</summary>
        public Json Body { get; }

        /// <summary>A change that only turns the rule off, which the page reports as such.</summary>
        public bool TurnsOff { get; private set; }

        internal static RuleChange Create(PanelEventKind kind, Json body) => new RuleChange(kind, string.Empty, body);

        internal static RuleChange Patch(PanelEventKind kind, string id, Json body, bool off) => new RuleChange(kind, id, body) { TurnsOff = off };
    }

    /// <summary>
    /// Works out what the page shows (what each of the plugin's rules says now), what saving changes, and which
    /// kinds of event XProtect records for itself, so the plugin's own recording leaves them alone.
    /// </summary>
    public static class RecordingRulePlan
    {
        /// <summary>The plugin's rule for each kind: the one its description marks, else the one with its exact name; the first of several.</summary>
        public static IReadOnlyDictionary<PanelEventKind, ExistingRule> Ours(IEnumerable<ExistingRule> rules)
        {
            var ours = new Dictionary<PanelEventKind, ExistingRule>();
            foreach (ExistingRule rule in (rules ?? Array.Empty<ExistingRule>()).OrderBy(r => r.Description.Contains("[intrusion-recording:") ? 0 : 1))
            {
                PanelEventKind? kind = rule.Kind;
                if (kind != null && !ours.ContainsKey(kind.Value)) ours[kind.Value] = rule;
            }

            return ours;
        }

        /// <summary>What a rule of the plugin's says now, in the page's terms.</summary>
        public static RecordingChoice Read(PanelEventKind kind, ExistingRule rule, RecordingSources sources, Guid accessPlugin)
        {
            if (rule is null) throw new ArgumentNullException(nameof(rule));
            sources ??= RecordingSources.None;
            RecordingStop stop = RecordingStop.Other;
            int after = rule.StopDelay;
            if (string.Equals(rule.StopRuleType, "Timer", StringComparison.OrdinalIgnoreCase))
            {
                stop = RecordingStop.AfterTime;
                after = rule.TimerSeconds;
            }
            else if (string.Equals(rule.StopRuleType, "Event", StringComparison.OrdinalIgnoreCase))
            {
                foreach (RecordingStop candidate in new[] { RecordingStop.WhenItRestores, RecordingStop.WhenAreaDisarmed })
                {
                    PanelEventKind? ends = RecordingRules.StopEvent(kind, candidate);
                    if (ends != null && SameId(rule.StopEventType, RecordingRules.EventTypeId(accessPlugin, ends.Value))) stop = candidate;
                }
            }

            // Every Intrusion system among its sources: every panel. Otherwise the parts it names, and any XProtect does not
            // list now kept as they are ("g:" and the rule group), so a limited rule is never shown as one for every panel.
            var named = new HashSet<string>(rule.StartSources, StringComparer.OrdinalIgnoreCase);
            bool all = sources.Systems.Count > 0 && sources.Systems.All(named.Contains);
            IReadOnlyList<string> applies = all ? Array.Empty<string>()
                : rule.StartSources.Select(g => sources.UnitOf(g) ?? AppliesTo.UnlistedPrefix + g.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();
            return new RecordingChoice(kind, rule.Enabled, stop, Math.Max(0, -rule.StartDelay), Math.Max(0, after), applies);
        }

        /// <summary>The page's rows: each kind as its rule says it now, or as proposed when there is none.</summary>
        public static IReadOnlyList<RecordingChoice> Rows(IEnumerable<ExistingRule> rules, RecordingSources sources, Guid accessPlugin)
        {
            IReadOnlyDictionary<PanelEventKind, ExistingRule> ours = Ours(rules);
            return RecordingRules.Kinds.Select(k => ours.TryGetValue(k, out ExistingRule? rule) ? Read(k, rule, sources, accessPlugin) : RecordingRules.Default(k)).ToList();
        }

        /// <summary>
        /// What saving the page changes in XProtect: rules to make (those turned on that do not exist), and, for the
        /// plugin's rules that do, only the fields the page sets that differ (on or off, when it starts and stops,
        /// before and after, where from). Its name, its cameras, its time profile and anything else an administrator
        /// changed under Rules are left as they are. A rule turned off is only turned off.
        /// </summary>
        /// <exception cref="InvalidOperationException">Rules cannot be made: XProtect has not shown the Intrusion systems, or a chosen part.</exception>
        public static IReadOnlyList<RuleChange> Changes(IEnumerable<RecordingChoice> wanted, IEnumerable<ExistingRule> rules, RecordingSources sources, Guid accessPlugin)
        {
            sources ??= RecordingSources.None;
            IReadOnlyDictionary<PanelEventKind, ExistingRule> ours = Ours(rules);
            var changes = new List<RuleChange>();
            foreach (RecordingChoice want in wanted ?? Array.Empty<RecordingChoice>())
            {
                if (!RecordingRules.Offered(want.Kind)) continue;
                ours.TryGetValue(want.Kind, out ExistingRule? rule);
                if (rule == null)
                {
                    if (want.On) changes.Add(RuleChange.Create(want.Kind, Whole(want, sources, accessPlugin)));
                    continue;
                }

                if (!want.On)
                {
                    if (rule.Enabled) changes.Add(RuleChange.Patch(want.Kind, rule.Id, Json.Obj().Set("enabled", false), off: true));
                    continue;
                }

                Json patch = Differences(want, rule, sources, accessPlugin);
                if (patch.Properties.Count > 0) changes.Add(RuleChange.Patch(want.Kind, rule.Id, patch, off: false));
            }

            return changes;
        }

        /// <summary>
        /// The kinds XProtect records for itself, from the plugin's rules that are on, with where: every panel, or the
        /// parts named. The plugin's own recording leaves an event alone when <see cref="Covers"/> says so.
        /// </summary>
        public static IReadOnlyDictionary<PanelEventKind, IReadOnlyList<string>?> Covered(IEnumerable<ExistingRule> rules, RecordingSources sources)
        {
            sources ??= RecordingSources.None;
            var covered = new Dictionary<PanelEventKind, IReadOnlyList<string>?>();
            foreach (KeyValuePair<PanelEventKind, ExistingRule> rule in Ours(rules))
            {
                if (!rule.Value.Enabled || !rule.Value.StartActions.Contains("StartRecording")) continue;
                var named = new HashSet<string>(rule.Value.StartSources, StringComparer.OrdinalIgnoreCase);
                bool all = sources.Systems.Count > 0 && sources.Systems.All(named.Contains);

                // Null: every panel. Otherwise the plugin's units it names.
                covered[rule.Key] = all ? null : rule.Value.StartSources.Select(sources.UnitOf).Where(u => u != null).Select(u => u!).ToList();
            }

            return covered;
        }

        /// <summary>Whether XProtect records this event for itself, by the rules <see cref="Covered"/> found.</summary>
        public static bool Covers(IReadOnlyDictionary<PanelEventKind, IReadOnlyList<string>?> covered, PanelEvent e)
        {
            if (covered is null || e is null || !covered.TryGetValue(e.Kind, out IReadOnlyList<string>? units)) return false;
            if (units == null) return true;
            var named = new HashSet<string>(units, StringComparer.Ordinal);
            return RecordingSources.Within(AccessModel.UnitKey(e)).Any(named.Contains);
        }

        /// <summary>The rule groups a rule starts from: every Intrusion system, or the chosen parts'.</summary>
        public static IReadOnlyList<string> StartSources(RecordingChoice want, RecordingSources sources)
        {
            if (want.AllPanels)
            {
                if (!sources.IsKnown) throw new InvalidOperationException("XProtect has not shown the Intrusion Access Control systems yet, so the rules cannot name them.");
                return sources.Systems;
            }

            return Groups(want.AppliesTo, sources);
        }

        /// <summary>
        /// The rule groups a rule stops from: the same as it starts from, as rules made under Rules do, except that a
        /// stop on an area being disarmed listens to the areas of the points chosen.
        /// </summary>
        public static IReadOnlyList<string> StopSources(RecordingChoice want, RecordingSources sources)
        {
            if (want.AllPanels || want.Stop != RecordingStop.WhenAreaDisarmed) return StartSources(want, sources);
            var areas = new List<string>();
            foreach (string unit in want.AppliesTo)
            {
                // A part XProtect does not list now: its area is not known, so the stop listens to the part itself.
                if (unit.StartsWith(AppliesTo.UnlistedPrefix, StringComparison.Ordinal))
                {
                    if (!areas.Contains(unit)) areas.Add(unit);
                    continue;
                }

                string[] parts = unit.Split(':');
                string area = parts[0] == "a" && parts.Length == 4 ? "a:" + parts[1] + ":" + parts[2]
                    : parts[0] == "a" ? unit
                    : "p:" + (parts.Length > 1 ? parts[1] : string.Empty);
                if (!areas.Contains(area)) areas.Add(area);
            }

            return Groups(areas, sources);
        }

        private static IReadOnlyList<string> Groups(IEnumerable<string> units, RecordingSources sources)
        {
            var groups = new List<string>();
            foreach (string unit in units)
            {
                if (unit.StartsWith(AppliesTo.UnlistedPrefix, StringComparison.Ordinal))
                {
                    string kept = unit.Substring(AppliesTo.UnlistedPrefix.Length);
                    if (!groups.Contains(kept)) groups.Add(kept);
                    continue;
                }

                if (!sources.Units.TryGetValue(unit, out string? group)) throw new InvalidOperationException("XProtect does not know one of the chosen parts yet (" + unit.Split(':')[0] + "). Refresh the integration's configuration, then try again.");
                if (!groups.Contains(group)) groups.Add(group);
            }

            if (groups.Count == 0) throw new InvalidOperationException("No part is chosen.");
            return groups;
        }

        /// <summary>A whole rule, shaped as XProtect's own rules made under Rules are.</summary>
        public static Json Whole(RecordingChoice want, RecordingSources sources, Guid accessPlugin)
        {
            Json rule = Json.Obj()
                .Set("name", RecordingRules.Name(want.Kind))
                .Set("description", RecordingRules.Description(want.Kind))
                .Set("enabled", true)
                .Set("startRuleType", "Event")
                .Set("startEventGroup", RecordingRules.AccessControlEventGroup)
                .Set("startEventType", RecordingRules.EventTypeId(accessPlugin, want.Kind).ToString("D"))
                .Set("startEventSources", SourceList(StartSources(want, sources)));
            SetStop(rule, want, sources, accessPlugin);
            rule.Set("always", false)
                .Set("withinTimeProfile", false)
                .Set("withinTimeProfile.TimeProfile", string.Empty)
                .Set("outsideTimeProfile", false)
                .Set("outsideTimeProfile.TimeProfile", string.Empty)
                .Set("timeOfDayBetween", false)
                .Set("timeOfDayBetween.StartTime", "08:00:00")
                .Set("timeOfDayBetween.EndTime", "08:00:00")
                .Set("daysOfWeek", false)
                .Set("daysOfWeek.Days", string.Empty)
                .Set("withinWindow", false)
                .Set("withinWindow.Window", string.Empty)
                .Set("failoverActive", false)
                .Set("failoverInactive", false)
                .Set("startActions", "StartRecording")
                .Set("start.StartRecording.Delay", (long)-Math.Max(0, want.BeforeSeconds))
                .Set("start.StartRecording.DeviceIds", Json.Arr().Add(Json.Obj().Set("type", "cameras").Set("id", RecordingRules.EventCameras.ToString("D"))))
                .Set("stopActions", "StopRecording")
                .Set("stop.StopRecording.Delay", (long)(want.Stop == RecordingStop.AfterTime ? 0 : Math.Max(0, want.AfterSeconds)));
            return rule;
        }

        private static void SetStop(Json rule, RecordingChoice want, RecordingSources sources, Guid accessPlugin)
        {
            PanelEventKind? ends = RecordingRules.StopEvent(want.Kind, want.Stop);
            if (want.Stop == RecordingStop.AfterTime || ends == null)
            {
                rule.Set("stopRuleType", "Timer").Set("timerTime", (long)Math.Max(1, want.AfterSeconds));
                return;
            }

            rule.Set("stopRuleType", "Event")
                .Set("stopEventGroup", RecordingRules.AccessControlEventGroup)
                .Set("stopEventType", RecordingRules.EventTypeId(accessPlugin, ends.Value).ToString("D"))
                .Set("stopEventSources", SourceList(StopSources(want, sources)));
        }

        /// <summary>Only the fields the page sets that differ from what the rule says now.</summary>
        private static Json Differences(RecordingChoice want, ExistingRule rule, RecordingSources sources, Guid accessPlugin)
        {
            Json patch = Json.Obj();
            if (!rule.Enabled) patch.Set("enabled", true);
            Guid startType = RecordingRules.EventTypeId(accessPlugin, want.Kind);
            if (rule.StartEventGroup != RecordingRules.AccessControlEventGroup || !SameId(rule.StartEventType, startType))
            {
                patch.Set("startEventGroup", RecordingRules.AccessControlEventGroup).Set("startEventType", startType.ToString("D"));
            }

            IReadOnlyList<string> start = StartSources(want, sources);
            if (!SameSet(start, rule.StartSources)) patch.Set("startEventSources", SourceList(start));
            if (-rule.StartDelay != Math.Max(0, want.BeforeSeconds)) patch.Set("start.StartRecording.Delay", (long)-Math.Max(0, want.BeforeSeconds));

            if (want.Stop != RecordingStop.Other)
            {
                RecordingChoice now = Read(want.Kind, rule, sources, accessPlugin);
                if (want.Stop == RecordingStop.AfterTime)
                {
                    if (now.Stop != RecordingStop.AfterTime || rule.TimerSeconds != Math.Max(1, want.AfterSeconds)) patch.Set("stopRuleType", "Timer").Set("timerTime", (long)Math.Max(1, want.AfterSeconds));
                    if (rule.StopDelay != 0) patch.Set("stop.StopRecording.Delay", 0L);
                }
                else
                {
                    PanelEventKind ends = RecordingRules.StopEvent(want.Kind, want.Stop)!.Value;
                    IReadOnlyList<string> stopFrom = StopSources(want, sources);
                    if (now.Stop != want.Stop)
                    {
                        patch.Set("stopRuleType", "Event")
                            .Set("stopEventGroup", RecordingRules.AccessControlEventGroup)
                            .Set("stopEventType", RecordingRules.EventTypeId(accessPlugin, ends).ToString("D"));
                    }

                    if (now.Stop != want.Stop || !SameSet(stopFrom, rule.StopSources)) patch.Set("stopEventSources", SourceList(stopFrom));
                    if (rule.StopDelay != Math.Max(0, want.AfterSeconds)) patch.Set("stop.StopRecording.Delay", (long)Math.Max(0, want.AfterSeconds));
                }
            }

            return patch;
        }

        private static Json SourceList(IEnumerable<string> groups)
        {
            Json list = Json.Arr();
            foreach (string group in groups) list.Add(Json.Obj().Set("type", RecordingRules.RuleGroupType).Set("id", group));
            return list;
        }

        private static bool SameSet(IEnumerable<string> a, IEnumerable<string> b) =>
            new HashSet<string>(a.Select(x => x.ToLowerInvariant()), StringComparer.Ordinal).SetEquals(b.Select(x => x.ToLowerInvariant()));

        private static bool SameId(string? text, Guid id) => Guid.TryParse(text, out Guid parsed) && parsed == id;
    }
}
