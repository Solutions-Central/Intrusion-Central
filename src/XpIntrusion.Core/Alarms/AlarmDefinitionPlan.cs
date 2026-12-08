using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Events;

namespace XpIntrusion.Core.Alarms
{
    /// <summary>
    /// A definition the plugin made, or found and took on, for one panel and one category, kept on the Event
    /// Server (alarm-definitions.txt) so it is found again by its id whatever an administrator renames it to.
    /// </summary>
    /// <param name="Removed">
    /// True when an administrator deleted it. It is then not made again, and the plugin's own alarms for its
    /// kinds stay off: deleting it says those alarms are not wanted.
    /// </param>
    public sealed record KeptDefinition(Guid PanelId, EventCategory Category, Guid DefinitionId, bool Removed = false);

    /// <summary>An alarm definition as XProtect has it now: only what the plan looks at.</summary>
    public sealed record ExistingDefinition(Guid Id, string Name, IReadOnlyCollection<Guid> Sources);

    public enum DefinitionChange
    {
        /// <summary>Make it: the panel has none for the category.</summary>
        Create,

        /// <summary>Its sources become the panel's units for the category, as they are now. Nothing else of it changes.</summary>
        UpdateSources,

        /// <summary>The panel was renamed and the definition still has the name the plugin gave it: it takes the new one.</summary>
        Rename,
    }

    /// <param name="DefinitionId">The definition to change, or the id to give a new one.</param>
    /// <param name="Sources">The XProtect Access units it is for: all of them, as they should be after the change.</param>
    public sealed record DefinitionAction(DefinitionChange Change, EventCategory Category, Guid DefinitionId, string Name, AlarmPriority Priority, IReadOnlyList<Guid> Sources);

    public sealed record DefinitionPlan(IReadOnlyList<DefinitionAction> Actions, IReadOnlyList<KeptDefinition> Kept);

    /// <summary>
    /// Which alarm definitions a panel should have and what to do about the ones XProtect has: make what is
    /// missing, keep each one's sources in step with the panel's units, and leave everything an administrator
    /// can change in the Management Client (priority, map, operators, time profile, enabled, name) as they left
    /// it. Nothing is ever deleted. Pure: the Event Server reads XProtect, asks this, and does what it says.
    /// </summary>
    public static class AlarmDefinitionPlanner
    {
        private const string Prefix = "Intrusion: ";

        /// <summary>"Intrusion: Alarm · Home".</summary>
        public static string Name(EventCategory category, string panelName) =>
            Prefix + category + " · " + (string.IsNullOrWhiteSpace(panelName) ? "Panel" : panelName.Trim());

        /// <summary>What the definition says about itself in the Management Client.</summary>
        public static string Description(EventCategory category)
        {
            AlarmDefinitionSpec spec = IntrusionAlarms.Spec(category);
            string kinds = string.Join(", ", spec.Kinds.Select(k => EventCatalog.Of(k).Name));
            return "Made by the Intrusion plugin for this panel: an alarm for each " + kinds + " (Access Control category " + category + "). "
                + "The plugin keeps its sources in step with the panel's points, doors and devices. Its priority, map, operators, time profile, "
                + "name and whether it is enabled are yours to change; it never deletes it. An alarm closes by itself only when the panel "
                + "reports the condition over.";
        }

        /// <summary>
        /// The panel's units a definition for this category is for, from the unit ids XProtect has for the
        /// plugin's units (by the id the plugin gave each: "p:{panel}", "a:{panel}:{area}:{point}", "d:…", "v:…").
        /// </summary>
        public static IReadOnlyList<Guid> SourcesFor(EventCategory category, Guid panelId, IReadOnlyDictionary<string, Guid> units)
        {
            if (units is null) throw new ArgumentNullException(nameof(units));
            string id = panelId.ToString("N");
            bool Point(string key) => key.StartsWith("a:" + id + ":", StringComparison.Ordinal) && key.Split(':').Length == 4;
            bool Panel(string key) => key == "p:" + id;
            bool Door(string key) => key.StartsWith("d:" + id + ":", StringComparison.Ordinal);
            bool Device(string key) => key.StartsWith("v:" + id + ":", StringComparison.Ordinal);

            Func<string, bool> wanted = category == EventCategory.Trouble
                ? key => Panel(key) || Point(key) || Door(key) || Device(key)
                : category == EventCategory.Alarm || category == EventCategory.Warning ? Point : (Func<string, bool>)(_ => false);
            return units.Where(u => wanted(u.Key) && u.Value != Guid.Empty).Select(u => u.Value).Distinct().OrderBy(g => g).ToList();
        }

        /// <param name="units">XProtect's id for each of the plugin's units, by the id the plugin gave it. The panel's are picked out.</param>
        /// <param name="kept">What was kept about the definitions made before, for every panel.</param>
        /// <param name="existing">Every alarm definition XProtect has now.</param>
        /// <param name="resolvable">The categories a definition can be made for now: those the Event Server lists.</param>
        public static DefinitionPlan Plan(Guid panelId, string panelName, IReadOnlyDictionary<string, Guid> units, IReadOnlyList<KeptDefinition> kept,
            IReadOnlyList<ExistingDefinition> existing, IReadOnlyCollection<EventCategory> resolvable)
        {
            if (units is null) throw new ArgumentNullException(nameof(units));
            if (kept is null) throw new ArgumentNullException(nameof(kept));
            if (existing is null) throw new ArgumentNullException(nameof(existing));
            if (resolvable is null) throw new ArgumentNullException(nameof(resolvable));

            var actions = new List<DefinitionAction>();
            var after = kept.Where(k => k.PanelId != panelId).ToList();
            Dictionary<Guid, ExistingDefinition> byId = existing.GroupBy(d => d.Id).ToDictionary(g => g.Key, g => g.First());

            foreach (AlarmDefinitionSpec spec in IntrusionAlarms.Definitions)
            {
                KeptDefinition? entry = kept.FirstOrDefault(k => k.PanelId == panelId && k.Category == spec.Category);
                string name = Name(spec.Category, panelName);
                IReadOnlyList<Guid> sources = SourcesFor(spec.Category, panelId, units);

                if (entry != null && entry.Removed)
                {
                    after.Add(entry);
                    continue;
                }

                ExistingDefinition? found = entry != null && byId.TryGetValue(entry.DefinitionId, out ExistingDefinition? same) ? same : null;
                if (entry != null && found == null)
                {
                    // Made by the plugin, gone from XProtect: an administrator deleted it.
                    after.Add(entry with { Removed = true });
                    continue;
                }

                // Not known yet: one with the very name the plugin gives is taken on (the kept list may have been lost).
                if (found == null) found = existing.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));

                if (found == null)
                {
                    // Made only once the panel's units are known and the Event Server lists the category to trigger it.
                    if (sources.Count == 0 || !resolvable.Contains(spec.Category))
                    {
                        if (entry != null) after.Add(entry);
                        continue;
                    }

                    Guid made = NewId(panelId, spec.Category, existing);
                    actions.Add(new DefinitionAction(DefinitionChange.Create, spec.Category, made, name, spec.Priority, sources));
                    after.Add(new KeptDefinition(panelId, spec.Category, made));
                    continue;
                }

                after.Add(new KeptDefinition(panelId, spec.Category, found.Id));
                if (sources.Count > 0 && !new HashSet<Guid>(found.Sources).SetEquals(sources))
                {
                    actions.Add(new DefinitionAction(DefinitionChange.UpdateSources, spec.Category, found.Id, found.Name, spec.Priority, sources));
                }

                // Renamed with the panel, unless an administrator gave it a name of their own.
                if (!string.Equals(found.Name, name, StringComparison.Ordinal) && found.Name.StartsWith(Prefix + spec.Category + " · ", StringComparison.Ordinal))
                {
                    actions.Add(new DefinitionAction(DefinitionChange.Rename, spec.Category, found.Id, name, spec.Priority, sources));
                }
            }

            return new DefinitionPlan(actions, after);
        }

        /// <summary>
        /// Whether the plugin's own alarm for an event is left out: the event's panel has (or had, until an
        /// administrator deleted it) the plugin's definition for the event's category, which raises the alarm instead.
        /// </summary>
        public static bool HandedOver(PanelEvent e, IReadOnlyList<KeptDefinition> kept)
        {
            if (e is null) throw new ArgumentNullException(nameof(e));
            AlarmDefinitionSpec? spec = IntrusionAlarms.DefinitionFor(e.Kind);
            return spec != null && kept.Any(k => k.PanelId == e.PanelId && k.Category == spec.Category);
        }

        /// <summary>A fresh id, never one XProtect already has.</summary>
        private static Guid NewId(Guid panelId, EventCategory category, IReadOnlyList<ExistingDefinition> existing)
        {
            Guid id;
            do id = Guid.NewGuid();
            while (existing.Any(d => d.Id == id));
            return id;
        }

        /// <summary>The kept list as the file holds it: one "panel category definition [removed]" a line, ids only.</summary>
        public static string ToText(IReadOnlyList<KeptDefinition> kept)
        {
            var lines = new List<string>
            {
                "# Alarm definitions the Intrusion plugin made for each panel. Ids only. Delete a line to have that definition",
                "# looked for again by its name; delete the definition in the Management Client to have it left alone.",
            };
            lines.AddRange(kept.Select(k => k.PanelId.ToString("N") + " " + k.Category + " " + k.DefinitionId.ToString("D") + (k.Removed ? " removed" : string.Empty)));
            return string.Join("\r\n", lines) + "\r\n";
        }

        /// <summary>Reads <see cref="ToText"/>. Lines that cannot be read are passed over.</summary>
        public static IReadOnlyList<KeptDefinition> Parse(string? text)
        {
            var kept = new List<KeptDefinition>();
            foreach (string raw in (text ?? string.Empty).Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                string[] parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3
                    || !Guid.TryParseExact(parts[0], "N", out Guid panel)
                    || !Enum.TryParse(parts[1], out EventCategory category) || IntrusionAlarms.Definitions.All(d => d.Category != category)
                    || !Guid.TryParse(parts[2], out Guid definition)) continue;
                bool removed = parts.Length > 3 && string.Equals(parts[3], "removed", StringComparison.OrdinalIgnoreCase);
                if (kept.Any(k => k.PanelId == panel && k.Category == category)) continue;
                kept.Add(new KeptDefinition(panel, category, definition, removed));
            }

            return kept;
        }
    }
}
