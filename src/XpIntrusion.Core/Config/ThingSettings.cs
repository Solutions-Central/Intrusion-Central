using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Core.Config
{
    /// <summary>What a setting is about: a panel, one of its areas, points, doors, outputs, or a keypad or module.</summary>
    public enum ThingKind
    {
        Panel,
        Area,
        Point,
        Door,
        Output,
        Device,
    }

    /// <summary>
    /// What an administrator chose for one thing: up to two cameras that go with it, and for a point the
    /// kind of device it is and whether its Faulted and Restored events are kept. The panel says none of it.
    /// </summary>
    /// <param name="DeviceType">For a point only: what it is. Null leaves it to a guess from the point's name.</param>
    /// <param name="FaultEvents">
    /// For a point only: whether its Faulted and Restored events are kept (true) or dropped (false). Null
    /// leaves it to the default for its kind of device: off for a motion detector, on for everything else
    /// (see <see cref="Events.FaultedEvents"/>). Chosen in the Management Client, under Rules and Events.
    /// </param>
    public sealed record ThingSetting(IReadOnlyList<Guid> Cameras, PointKind? DeviceType = null, bool? FaultEvents = null)
    {
        public static ThingSetting None { get; } = new ThingSetting(Array.Empty<Guid>());

        /// <summary>Nothing chosen: kept nowhere.</summary>
        public bool IsEmpty => Cameras.Count == 0 && DeviceType == null && FaultEvents == null;

        public bool SameAs(ThingSetting other) => other != null && DeviceType == other.DeviceType && FaultEvents == other.FaultEvents && Cameras.SequenceEqual(other.Cameras);
    }

    /// <summary>
    /// Every thing's settings, as the Event Server keeps them and sends them to clients. Immutable: a
    /// change makes a new set with a higher version.
    ///
    /// Things are named by the Workspace's row keys ("p:{panel}", "a:{panel}:{area}",
    /// "a:{panel}:{area}:{point}", "d:{panel}:{door}", "o:{panel}:{output}", "v:{panel}:{device}"). A
    /// point is kept by its panel and number only ("pt:{panel}:{point}"): points are numbered across
    /// the whole panel, and one moved to another area in the panel's programming keeps its settings.
    /// </summary>
    public sealed class ThingSettings
    {
        public const int MostCameras = 2;

        private readonly Dictionary<string, ThingSetting> _things;

        private ThingSettings(long version, Dictionary<string, ThingSetting> things)
        {
            Version = version;
            _things = things;
        }

        public static ThingSettings Empty { get; } = new ThingSettings(0, new Dictionary<string, ThingSetting>(StringComparer.Ordinal));

        /// <summary>Counts up with every change, so a client can tell whether what it has is current.</summary>
        public long Version { get; }

        /// <summary>Every thing that has something chosen, by its kept key.</summary>
        public IReadOnlyDictionary<string, ThingSetting> Things => _things;

        public int Count => _things.Count;

        /// <summary>
        /// The key a thing is kept under, from its Workspace row key (or a kept key, which comes back as
        /// it is). Null for anything that is not one thing: a heading, or text that is not a key.
        /// </summary>
        public static string? KeyOf(string? rowKey) => Parse(rowKey) is { } p ? p.Key : null;

        /// <summary>What kind of thing a row key or kept key names, or null when it names none.</summary>
        public static ThingKind? KindOf(string? rowKey) => Parse(rowKey)?.Kind;

        public static string PanelKey(Guid panel) => "p:" + panel.ToString("N");

        public static string AreaKey(Guid panel, int area) => "a:" + panel.ToString("N") + ":" + Number(area);

        public static string PointKey(Guid panel, int point) => "pt:" + panel.ToString("N") + ":" + Number(point);

        public static string DoorKey(Guid panel, int door) => "d:" + panel.ToString("N") + ":" + Number(door);

        public static string OutputKey(Guid panel, int output) => "o:" + panel.ToString("N") + ":" + Number(output);

        public static string DeviceKey(Guid panel, int device) => "v:" + panel.ToString("N") + ":" + Number(device);

        /// <summary>What was chosen for a thing; nothing chosen when it is not kept or not a key.</summary>
        public ThingSetting Get(string? rowKey)
        {
            string? key = KeyOf(rowKey);
            return key != null && _things.TryGetValue(key, out ThingSetting? found) ? found : ThingSetting.None;
        }

        /// <summary>
        /// The set with one thing's settings replaced, and the next version. A setting with nothing in
        /// it removes the thing.
        /// </summary>
        /// <exception cref="ArgumentException">The key is not one thing, or the setting is not one it can have.</exception>
        public ThingSettings With(string rowKey, ThingSetting setting)
        {
            if (setting is null) throw new ArgumentNullException(nameof(setting));
            string why = Problem(rowKey, setting);
            if (why.Length > 0) throw new ArgumentException(why, nameof(setting));

            string key = KeyOf(rowKey)!;
            var things = new Dictionary<string, ThingSetting>(_things, StringComparer.Ordinal);
            ThingSetting clean = Clean(setting);
            if (clean.IsEmpty) things.Remove(key);
            else things[key] = clean;
            return new ThingSettings(Version + 1, things);
        }

        /// <summary>The panel a row key or kept key belongs to, or null when it names no thing.</summary>
        public static Guid? PanelOf(string? rowKey)
        {
            if (KeyOf(rowKey) is not { } key) return null;
            string[] parts = key.Split(':');
            return Guid.TryParseExact(parts[1], "N", out Guid panel) ? panel : null;
        }

        /// <summary>
        /// The set with the cameras of every thing of the given panels as XProtect Access associates them
        /// (a thing it gives none has none), device types kept. The same set when nothing changes.
        /// </summary>
        /// <param name="panels">The panels XProtect Access speaks for. Things of other panels keep what they have.</param>
        /// <param name="linked">The cameras for each thing, by its row key or kept key.</param>
        public ThingSettings WithLinkedCameras(IReadOnlyCollection<Guid> panels, IReadOnlyDictionary<string, IReadOnlyList<Guid>> linked)
        {
            if (panels is null) throw new ArgumentNullException(nameof(panels));
            if (linked is null) throw new ArgumentNullException(nameof(linked));

            var wanted = new Dictionary<string, IReadOnlyList<Guid>>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, IReadOnlyList<Guid>> thing in linked)
            {
                string? key = KeyOf(thing.Key);
                if (key != null && PanelOf(key) is Guid panel && panels.Contains(panel)) wanted[key] = thing.Value.Where(c => c != Guid.Empty).Distinct().Take(MostCameras).ToList();
            }

            var things = new Dictionary<string, ThingSetting>(_things, StringComparer.Ordinal);
            bool changed = false;
            foreach (string key in _things.Keys.Where(k => PanelOf(k) is Guid p && panels.Contains(p)).Concat(wanted.Keys).Distinct().ToList())
            {
                ThingSetting was = _things.TryGetValue(key, out ThingSetting? found) ? found : ThingSetting.None;
                ThingSetting now = was with { Cameras = wanted.TryGetValue(key, out IReadOnlyList<Guid>? cameras) ? cameras : Array.Empty<Guid>() };
                if (now.SameAs(was)) continue;
                changed = true;
                if (now.IsEmpty) things.Remove(key);
                else things[key] = now;
            }

            return changed ? new ThingSettings(Version + 1, things) : this;
        }

        /// <summary>Why a setting cannot be kept for a thing, in words for an operator, or empty when it can.</summary>
        public static string Problem(string? rowKey, ThingSetting? setting)
        {
            if (setting == null) return "Nothing was chosen.";
            ThingKind? kind = KindOf(rowKey);
            if (kind == null) return "Settings can only be kept for a panel, an area, a point, a door, an output or a keypad.";
            if (setting.DeviceType != null && kind != ThingKind.Point) return "Only a point has a device type.";
            if (setting.FaultEvents != null && kind != ThingKind.Point) return "Only a point has Faulted and Restored events to switch on or off.";
            List<Guid> cameras = setting.Cameras.Where(c => c != Guid.Empty).Distinct().ToList();
            if (cameras.Count > MostCameras) return "At most " + MostCameras + " cameras go with one thing.";
            return string.Empty;
        }

        /// <summary>
        /// The cameras that go with something, the most specific choice first: a point's own, else its
        /// area's, else its panel's. A door, an output and a keypad belong to the panel, not to an area:
        /// their own, else the panel's. Empty when nothing on the way has any.
        /// </summary>
        /// <param name="area">The area, for an area or a point. Zero when not known or not about one.</param>
        /// <param name="number">The point, door, output or keypad. Zero for a panel or an area.</param>
        public IReadOnlyList<Guid> CamerasFor(Guid panel, ThingKind kind, int area, int number)
        {
            IEnumerable<string> keys = kind switch
            {
                ThingKind.Point => area > 0 ? new[] { PointKey(panel, number), AreaKey(panel, area), PanelKey(panel) } : new[] { PointKey(panel, number), PanelKey(panel) },
                ThingKind.Area => new[] { AreaKey(panel, area), PanelKey(panel) },
                ThingKind.Door => new[] { DoorKey(panel, number), PanelKey(panel) },
                ThingKind.Output => new[] { OutputKey(panel, number), PanelKey(panel) },
                ThingKind.Device => new[] { DeviceKey(panel, number), PanelKey(panel) },
                _ => new[] { PanelKey(panel) },
            };

            foreach (string key in keys)
            {
                if (_things.TryGetValue(key, out ThingSetting? found) && found.Cameras.Count > 0) return found.Cameras;
            }

            return Array.Empty<Guid>();
        }

        /// <summary>The device types chosen for a panel's points, by point number, or null when none are.</summary>
        public IReadOnlyDictionary<int, PointKind>? KindsFor(Guid panel)
        {
            string prefix = "pt:" + panel.ToString("N") + ":";
            Dictionary<int, PointKind>? kinds = null;
            foreach (KeyValuePair<string, ThingSetting> thing in _things)
            {
                if (thing.Value.DeviceType == null || !thing.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (!int.TryParse(thing.Key.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int number)) continue;
                (kinds ??= new Dictionary<int, PointKind>())[number] = thing.Value.DeviceType.Value;
            }

            return kinds;
        }

        /// <summary>Starts a set from what was kept before, at a given version. Things that cannot be kept are left out.</summary>
        public static ThingSettings From(long version, IEnumerable<KeyValuePair<string, ThingSetting>> things)
        {
            var kept = new Dictionary<string, ThingSetting>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, ThingSetting> thing in things ?? Array.Empty<KeyValuePair<string, ThingSetting>>())
            {
                string? key = KeyOf(thing.Key);
                if (key == null || thing.Value == null || Problem(thing.Key, thing.Value).Length > 0) continue;
                ThingSetting clean = Clean(thing.Value);
                if (!clean.IsEmpty) kept[key] = clean;
            }

            return new ThingSettings(version, kept);
        }

        /// <summary>The same things at another version.</summary>
        public ThingSettings AtVersion(long version) => new ThingSettings(version, new Dictionary<string, ThingSetting>(_things, StringComparer.Ordinal));

        public string ToJson()
        {
            Json things = Json.Arr();
            foreach (KeyValuePair<string, ThingSetting> thing in _things.OrderBy(t => t.Key, StringComparer.Ordinal))
            {
                Json cameras = Json.Arr();
                foreach (Guid camera in thing.Value.Cameras) cameras.Add(Json.Str(camera.ToString("D")));
                Json t = Json.Obj().Set("key", thing.Key).Set("cameras", cameras);
                if (thing.Value.DeviceType != null) t.Set("deviceType", thing.Value.DeviceType.Value.ToString());
                if (thing.Value.FaultEvents != null) t.Set("faultEvents", thing.Value.FaultEvents.Value ? "on" : "off");
                things.Add(t);
            }

            return Json.Obj().Set("version", Version.ToString(CultureInfo.InvariantCulture)).Set("things", things).ToString();
        }

        /// <exception cref="FormatException">The text is not a set of settings.</exception>
        public static ThingSettings FromJson(string text)
        {
            Json j = Json.Parse(text);
            if (j.Kind != JsonKind.Object) throw new FormatException("The settings are not an object.");
            long version = long.TryParse(j["version"].TextOrScalar, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : 0;

            var things = new List<KeyValuePair<string, ThingSetting>>();
            foreach (Json thing in j["things"].Items)
            {
                var cameras = new List<Guid>();
                foreach (Json camera in thing["cameras"].Items)
                {
                    if (Guid.TryParse(camera.Text, out Guid id) && id != Guid.Empty) cameras.Add(id);
                }

                PointKind? kind = PointKinds.TryParse(thing["deviceType"].Text, out PointKind k) ? k : (PointKind?)null;
                things.Add(new KeyValuePair<string, ThingSetting>(thing["key"].Text ?? string.Empty, new ThingSetting(cameras, kind, OnOff(thing["faultEvents"].Text))));
            }

            return From(version, things);
        }

        private static ThingSetting Clean(ThingSetting setting) =>
            new ThingSetting(setting.Cameras.Where(c => c != Guid.Empty).Distinct().Take(MostCameras).ToList(), setting.DeviceType, setting.FaultEvents);

        /// <summary>"on" or "off" as kept; anything else (nothing, or a word this version does not know) leaves it to the default.</summary>
        public static bool? OnOff(string? text) => text == "on" ? true : text == "off" ? false : (bool?)null;

        private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

        private sealed class Parsed
        {
            public Parsed(ThingKind kind, string key)
            {
                Kind = kind;
                Key = key;
            }

            public ThingKind Kind { get; }

            public string Key { get; }
        }

        private static Parsed? Parse(string? rowKey)
        {
            if (string.IsNullOrEmpty(rowKey)) return null;
            string[] parts = rowKey!.Split(':');
            if (parts.Length < 2 || !Guid.TryParseExact(parts[1], "N", out Guid panel)) return null;

            int At(int index) => parts.Length > index && int.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0 ? n : 0;

            switch (parts[0])
            {
                case "p":
                    return parts.Length == 2 ? new Parsed(ThingKind.Panel, PanelKey(panel)) : null;
                case "a":
                    if (parts.Length == 3 && At(2) > 0) return new Parsed(ThingKind.Area, AreaKey(panel, At(2)));
                    if (parts.Length == 4 && At(3) > 0) return new Parsed(ThingKind.Point, PointKey(panel, At(3)));
                    return null;
                case "pt":
                    return parts.Length == 3 && At(2) > 0 ? new Parsed(ThingKind.Point, PointKey(panel, At(2))) : null;
                case "d":
                    return parts.Length == 3 && At(2) > 0 ? new Parsed(ThingKind.Door, DoorKey(panel, At(2))) : null;
                case "o":
                    return parts.Length == 3 && At(2) > 0 ? new Parsed(ThingKind.Output, OutputKey(panel, At(2))) : null;
                case "v":
                    return parts.Length == 3 && At(2) > 0 ? new Parsed(ThingKind.Device, DeviceKey(panel, At(2))) : null;
                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// The settings as the Event Server keeps them: one file, settings.json, in the folder given. Written
    /// whole each time through a file beside it, so a crash mid-write leaves the old file as it was.
    /// </summary>
    public sealed class SettingsStore
    {
        public const string FileName = "settings.json";

        private readonly string _folder;

        public SettingsStore(string folder)
        {
            _folder = folder ?? throw new ArgumentNullException(nameof(folder));
        }

        public string FilePath => Path.Combine(_folder, FileName);

        /// <summary>Whether settings have been kept here before. When not, older settings can be brought in once.</summary>
        public bool Exists => File.Exists(FilePath);

        /// <summary>What is kept, or nothing when nothing is.</summary>
        /// <exception cref="IOException">The file is there but cannot be read.</exception>
        /// <exception cref="FormatException">The file is there but is not settings.</exception>
        public ThingSettings Load() => Exists ? ThingSettings.FromJson(File.ReadAllText(FilePath)) : ThingSettings.Empty;

        public void Save(ThingSettings settings)
        {
            if (settings is null) throw new ArgumentNullException(nameof(settings));
            Directory.CreateDirectory(_folder);
            string temp = FilePath + ".new";
            File.WriteAllText(temp, settings.ToJson());
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
            else File.Move(temp, FilePath);
        }
    }
}
