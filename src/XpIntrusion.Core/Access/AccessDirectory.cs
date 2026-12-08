using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Access
{
    /// <summary>
    /// One of this plugin's XProtect Access integrations, as the Event Server's access control service
    /// lists it: its name, the panels among its units, and the cameras associated with its units in the
    /// Management Client (Access Control, the integration, Associated Cameras).
    /// </summary>
    /// <param name="Panels">The panels whose panel unit ("p:{panel}") is in the integration's configuration.</param>
    /// <param name="Cameras">The cameras associated with each unit, by the unit's id as this plugin gave it ("a:{panel}:1:11").</param>
    /// <param name="Units">
    /// XProtect's own id for each unit, by the unit's id as this plugin gave it. It is the id XProtect's
    /// configuration gives the unit (Kind AccessControlUnit), which alarm definitions name as their sources.
    /// </param>
    public sealed record AccessIntegration(Guid Id, string Name, IReadOnlyList<Guid> Panels, IReadOnlyDictionary<string, IReadOnlyList<Guid>> Cameras,
        IReadOnlyDictionary<string, Guid>? Units = null)
    {
        /// <summary>XProtect's id for each unit, by the plugin's id for it. Empty when none were read.</summary>
        public IReadOnlyDictionary<string, Guid> UnitIds => Units ?? new Dictionary<string, Guid>();
    }

    /// <summary>
    /// Reads what XProtect keeps about this plugin's integrations and works out, from it, what each panel is
    /// called (the integration's name: one name, entered once) and which cameras go with each of its parts
    /// (the ones associated in Access Control). Pure: the Event Server fetches the text, this reads it.
    /// </summary>
    public static class AccessDirectory
    {
        /// <summary>XProtect's kind for a camera. Other things can be associated with a unit; only cameras are shown with events.</summary>
        public static readonly Guid CameraKind = new Guid("5135ba21-f1dc-4321-806a-6ce2017343c0");

        private static readonly string[] Separators = { " - ", " · ", " – ", " — ", ": " };

        /// <summary>
        /// A panel's name from its integration's: the integration's name, less a leading "Intrusion" and
        /// separator, which only tells integrations of different kinds apart in the Management Client:
        /// "Intrusion - Home" and "Home" both name the panel "Home".
        /// </summary>
        public static string PanelName(string? integrationName)
        {
            string name = (integrationName ?? string.Empty).Trim();
            foreach (string separator in Separators)
            {
                string prefix = "Intrusion" + separator;
                if (name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    string rest = name.Substring(prefix.Length).Trim();
                    if (rest.Length > 0) return rest;
                }
            }

            return name;
        }

        /// <summary>The integrations listed (their id and name), from the service's answer for this plugin's systems.</summary>
        /// <exception cref="FormatException">The text is not such a list.</exception>
        public static IReadOnlyList<(Guid Id, string Name)> ReadSystems(string json)
        {
            var systems = new List<(Guid, string)>();
            foreach (Json system in ListIn(Json.Parse(json)))
            {
                if (Guid.TryParse(Field(system, "id").Text, out Guid id) && id != Guid.Empty) systems.Add((id, Field(system, "name").Text ?? string.Empty));
            }

            return systems;
        }

        /// <summary>One integration's panels and associated cameras, from the service's answer for its elements.</summary>
        /// <exception cref="FormatException">The text is not a list of elements.</exception>
        public static AccessIntegration ReadElements(Guid id, string name, string json)
        {
            var panels = new List<Guid>();
            var cameras = new Dictionary<string, IReadOnlyList<Guid>>(StringComparer.Ordinal);
            var units = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (Json element in ListIn(Json.Parse(json)))
            {
                Json data = Field(element, "data");
                string external = Field(data, "externalId").Text ?? string.Empty;
                if (external.Length == 0) continue;

                // A unit's own id in XProtect: the one its configuration, and so alarm definitions, know it by.
                if (string.Equals(Field(element, "type").Text, "AccessControlUnit", StringComparison.Ordinal)
                    && Guid.TryParse(Field(data, "id").Text, out Guid unitId) && unitId != Guid.Empty)
                {
                    units[external] = unitId;
                }

                if (external.StartsWith("p:", StringComparison.Ordinal) && Guid.TryParseExact(external.Substring(2), "N", out Guid panel) && !panels.Contains(panel)) panels.Add(panel);

                var linked = new List<Guid>();
                foreach (Json item in Field(data, "relatedSurveillanceItems").Items)
                {
                    if (!Guid.TryParse(Field(item, "Kind").Text, out Guid kind) || kind != CameraKind) continue;
                    if (Guid.TryParse(Field(item, "ObjectId").Text, out Guid camera) && camera != Guid.Empty && !linked.Contains(camera)) linked.Add(camera);
                }

                if (linked.Count > 0) cameras[external] = linked;
            }

            return new AccessIntegration(id, name ?? string.Empty, panels, cameras, units);
        }

        /// <summary>
        /// What each named panel is called: the panel an integration was made for (its Address) takes the
        /// integration's name. An integration found before its first configuration was read has no units
        /// yet; when exactly one such integration and one such panel are left, they are each other's.
        /// </summary>
        /// <param name="named">The panels that take their integration's name: each integration's first panel.</param>
        public static IReadOnlyDictionary<Guid, string> Names(IReadOnlyList<AccessIntegration> integrations, IReadOnlyCollection<Guid> named)
        {
            if (integrations is null) throw new ArgumentNullException(nameof(integrations));
            if (named is null) throw new ArgumentNullException(nameof(named));

            var names = new Dictionary<Guid, string>();
            foreach (AccessIntegration integration in integrations)
            {
                string name = PanelName(integration.Name);
                if (name.Length == 0) continue;
                foreach (Guid panel in integration.Panels.Where(named.Contains)) names[panel] = name;
            }

            List<Guid> unmatched = named.Where(p => !names.ContainsKey(p)).ToList();
            List<AccessIntegration> empty = integrations.Where(i => i.Panels.Count == 0 && PanelName(i.Name).Length > 0).ToList();
            if (unmatched.Count == 1 && empty.Count == 1) names[unmatched[0]] = PanelName(empty[0].Name);
            return names;
        }

        /// <summary>The panels whose cameras XProtect Access says: every panel found in an integration that was read.</summary>
        public static IReadOnlyCollection<Guid> PanelsIn(IReadOnlyList<AccessIntegration> integrations) =>
            new HashSet<Guid>((integrations ?? throw new ArgumentNullException(nameof(integrations))).SelectMany(i => i.Panels));

        /// <summary>
        /// The cameras that go with each thing, by its settings key (see <see cref="ThingSettings"/>): those
        /// associated with its unit, the first <see cref="ThingSettings.MostCameras"/> of them. Cameras
        /// associated with an integration's server go with its panel when the panel unit has none of its own.
        /// </summary>
        public static IReadOnlyDictionary<string, IReadOnlyList<Guid>> Cameras(IReadOnlyList<AccessIntegration> integrations)
        {
            if (integrations is null) throw new ArgumentNullException(nameof(integrations));

            var cameras = new Dictionary<string, IReadOnlyList<Guid>>(StringComparer.Ordinal);
            var fromServers = new Dictionary<string, IReadOnlyList<Guid>>(StringComparer.Ordinal);
            foreach (AccessIntegration integration in integrations)
            {
                foreach (KeyValuePair<string, IReadOnlyList<Guid>> unit in integration.Cameras)
                {
                    IReadOnlyList<Guid> first = unit.Value.Take(ThingSettings.MostCameras).ToList();
                    if (unit.Key.StartsWith("server:", StringComparison.Ordinal))
                    {
                        if (Guid.TryParseExact(unit.Key.Substring("server:".Length), "N", out Guid panel)) fromServers[ThingSettings.PanelKey(panel)] = first;
                        else if (integration.Panels.Count == 1) fromServers[ThingSettings.PanelKey(integration.Panels[0])] = first;
                        continue;
                    }

                    string? key = ThingSettings.KeyOf(unit.Key);
                    if (key != null) cameras[key] = first;
                }
            }

            foreach (KeyValuePair<string, IReadOnlyList<Guid>> server in fromServers)
            {
                if (!cameras.ContainsKey(server.Key)) cameras[server.Key] = server.Value;
            }

            return cameras;
        }

        /// <summary>The list in an answer: the answer itself, or the first list among its fields (the service wraps it).</summary>
        private static IReadOnlyList<Json> ListIn(Json answer)
        {
            if (answer.Kind == JsonKind.Array) return answer.Items;
            if (answer.Kind != JsonKind.Object) throw new FormatException("The answer is not a list.");
            foreach (KeyValuePair<string, Json> field in answer.Properties)
            {
                if (field.Value.Kind == JsonKind.Array) return field.Value.Items;
            }

            return Array.Empty<Json>();
        }

        /// <summary>A field by name, whichever way its first letter is written ("ObjectId" or "objectId").</summary>
        private static Json Field(Json j, string name)
        {
            Json found = j[name];
            if (found.Exists) return found;
            string other = char.IsUpper(name[0])
                ? char.ToLower(name[0], CultureInfo.InvariantCulture) + name.Substring(1)
                : char.ToUpper(name[0], CultureInfo.InvariantCulture) + name.Substring(1);
            return j[other];
        }
    }
}
