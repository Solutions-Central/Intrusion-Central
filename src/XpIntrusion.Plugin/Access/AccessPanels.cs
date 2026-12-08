using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using VideoOS.Platform;
using XpIntrusion.Core.Config;
using XpIntrusion.Core.Feed;
using XpIntrusion.Drivers.Bosch;
using XpIntrusion.Plugin.Server;

namespace XpIntrusion.Plugin.Access
{
    /// <summary>
    /// The panels set up as XProtect Access integrations, one integration each: the administrator names the
    /// integration and enters the panel's address, port and automation passcode in the Management Client's
    /// Access Control wizard. The panel is called what its integration is called (one name, entered once),
    /// less a leading "Intrusion - " (see Core.Access.AccessDirectory.PanelName).
    /// </summary>
    internal static class AccessPanels
    {
        /// <summary>
        /// The panel name integrations made before 2026-12-04 were asked for. No longer asked: XProtect keeps
        /// the value, and it names the panel only until its integration's name has been read.
        /// </summary>
        public const string NameKey = "PanelName";
        public const string AddressKey = "Address";
        public const string PortKey = "Port";
        public const string PasscodeKey = "AutomationPasscode";

        /// <summary>
        /// Many panels in one integration, for sites with hundreds: one "Name=address[:port]" an entry,
        /// separated by ";" or new lines. They share the integration's automation passcode.
        /// </summary>
        public const string PanelsKey = "Panels";

        private static readonly object Gate = new object();
        private static readonly Dictionary<object, List<PanelSource>> Registered = new Dictionary<object, List<PanelSource>>();
        private static readonly Dictionary<object, List<(string Host, int Port, Guid Id)>> Addresses = new Dictionary<object, List<(string, int, Guid)>>();
        private static readonly Dictionary<object, Dictionary<string, string>> Values = new Dictionary<object, Dictionary<string, string>>();

        /// <summary>Each integration's first panel: the one called what the integration is called.</summary>
        private static readonly Dictionary<object, Guid> Named = new Dictionary<object, Guid>();

        /// <summary>The panels that take their integration's name (each integration's first panel).</summary>
        public static IReadOnlyCollection<Guid> NamedPanels
        {
            get
            {
                lock (Gate) return Named.Values.ToList();
            }
        }

        /// <summary>
        /// Names a panel as its integration is called in XProtect. The panel is renamed at once (its connection
        /// is kept), and the name is remembered for the next start. True when the name changed.
        /// </summary>
        public static bool Rename(Guid panel, string name)
        {
            name = (name ?? string.Empty).Trim();
            if (name.Length == 0) return false;

            bool changed;
            lock (Gate)
            {
                changed = PanelNames.Set(panel, name);
                if (changed)
                {
                    foreach (object owner in Named.Where(n => n.Value == panel).Select(n => n.Key).ToList()) Build(owner);
                }
            }

            if (changed) Changed?.Invoke(null, EventArgs.Empty);
            return changed;
        }

        /// <summary>The panel set up at this address and port, if any: for telling a panel found on the network from one XProtect already has.</summary>
        public static Guid? At(string host, int port)
        {
            lock (Gate)
            {
                foreach (var list in Addresses.Values)
                {
                    foreach (var a in list)
                    {
                        if (a.Port == port && string.Equals(a.Host, (host ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)) return a.Id;
                    }
                }
            }

            return null;
        }

        /// <summary>Raised when a panel is added, changed or removed. May be raised on any thread.</summary>
        public static event EventHandler? Changed;

        public static IReadOnlyList<PanelSource> All
        {
            get
            {
                lock (Gate)
                {
                    return Registered.Values.SelectMany(v => v).ToList();
                }
            }
        }

        /// <summary>
        /// Takes an integration's settings: one panel (Address), or many (Panels). Returns the panels' ids,
        /// or null when the integration has neither and so stands for every panel at once (as one made
        /// before panels were set up here does).
        /// </summary>
        public static IReadOnlyList<Guid>? Set(object owner, IEnumerable<KeyValuePair<string, string>> properties)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> p in properties) values[p.Key] = p.Value ?? string.Empty;

            IReadOnlyList<Guid>? ids;
            lock (Gate)
            {
                Values[owner] = values;
                ids = Build(owner);
            }

            if (ids == null)
            {
                Remove(owner);
                return null;
            }

            Changed?.Invoke(null, EventArgs.Empty);
            return ids;
        }

        /// <summary>The panels of one integration from its settings, under Gate. Null when it has none.</summary>
        private static IReadOnlyList<Guid>? Build(object owner)
        {
            if (!Values.TryGetValue(owner, out Dictionary<string, string>? values)) return null;
            string passcode = values.TryGetValue(PasscodeKey, out string? code) ? code : string.Empty;

            var entries = new List<PanelListEntry>();
            Guid? first = null;
            string host = (values.TryGetValue(AddressKey, out string? a) ? a : string.Empty).Trim();
            if (host.Length > 0)
            {
                string portText = values.TryGetValue(PortKey, out string? p2) && !string.IsNullOrWhiteSpace(p2) ? p2.Trim() : BoschPanelProperties.DefaultPort.ToString(CultureInfo.InvariantCulture);
                int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int port);
                Guid id = PanelIds.For(host, port);
                first = id;

                // What its integration is called, as last read from XProtect; before that is known, the name an
                // older integration was given, else the address.
                string name = PanelNames.Of(id) ?? (values.TryGetValue(NameKey, out string? n) && !string.IsNullOrWhiteSpace(n) ? n.Trim() : host);
                entries.Add(new PanelListEntry(name, host, port));
            }

            (List<PanelListEntry>? listed, string _) = PanelList.Parse(values.TryGetValue(PanelsKey, out string? list) ? list : null);
            if (listed != null) entries.AddRange(listed.Where(e => entries.All(x => !string.Equals(x.Host, e.Host, StringComparison.OrdinalIgnoreCase) || x.Port != e.Port)));

            if (entries.Count == 0)
            {
                Registered.Remove(owner);
                Addresses.Remove(owner);
                Named.Remove(owner);
                return null;
            }

            var sources = new List<PanelSource>();
            var addresses = new List<(string, int, Guid)>();
            foreach (PanelListEntry entry in entries)
            {
                Guid id = PanelIds.For(entry.Host, entry.Port);
                addresses.Add((entry.Host.Trim(), entry.Port, id));
                var settings = new Dictionary<string, string>
                {
                    [BoschPanelProperties.Address] = entry.Host,
                    [BoschPanelProperties.Port] = entry.Port.ToString(CultureInfo.InvariantCulture),
                    [BoschPanelProperties.Passcode] = passcode,
                };

                // The passcode comes as XProtect keeps it for the integration, already readable here.
                sources.Add(BoschPanelProperties.Read(id, entry.Name, settings, stored => stored, (s, code2) => new BoschSiteFeed(s, () => code2)
                {
                    Log = text => PluginLog.Info("Panel", "Panel " + s.Id.ToString("D") + ": " + text),
                }));
            }

            Registered[owner] = sources;
            Addresses[owner] = addresses;
            if (first != null) Named[owner] = first.Value;
            else Named.Remove(owner);
            return sources.Select(s => s.Id).ToList();
        }

        public static void Remove(object owner)
        {
            bool removed;
            lock (Gate)
            {
                removed = Registered.Remove(owner);
                Addresses.Remove(owner);
                Values.Remove(owner);
                Named.Remove(owner);
            }

            if (removed) Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Gives each panel the same id for as long as its address stays the same, so its history, its
    /// items' settings and its place on maps carry over. A panel already set up under Intrusion Panels
    /// keeps the id it has there. Kept in %ProgramData%\XpIntrusion\panel-ids.txt, one "address:port=id" a line.
    /// </summary>
    internal static class PanelIds
    {
        private static readonly object Gate = new object();

        private static string FilePath => Path.Combine(DataFolder.Path, "panel-ids.txt");

        public static Guid For(string host, int port)
        {
            string key = host.Trim().ToLowerInvariant() + ":" + port.ToString(CultureInfo.InvariantCulture);
            lock (Gate)
            {
                Dictionary<string, Guid> known = Read();
                if (known.TryGetValue(key, out Guid id)) return id;

                id = Guid.NewGuid();
                known[key] = id;
                try
                {
                    File.WriteAllLines(FilePath, known.Select(k => k.Key + "=" + k.Value.ToString("D")));
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(PanelIds), ex);
                }

                return id;
            }
        }

        private static Dictionary<string, Guid> Read()
        {
            var known = new Dictionary<string, Guid>(StringComparer.Ordinal);
            try
            {
                if (!File.Exists(FilePath)) return known;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int eq = line.LastIndexOf('=');
                    if (eq > 0 && Guid.TryParse(line.Substring(eq + 1), out Guid id)) known[line.Substring(0, eq)] = id;
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(PanelIds), ex);
            }

            return known;
        }
    }

    /// <summary>
    /// What each panel's integration was last called, kept in %ProgramData%\XpIntrusion\panel-names.txt
    /// ("id=name" a line), so a panel has its name from the start, before XProtect is asked again.
    /// </summary>
    internal static class PanelNames
    {
        private static readonly object Gate = new object();
        private static Dictionary<Guid, string>? _names;

        private static string FilePath => Path.Combine(DataFolder.Path, "panel-names.txt");

        public static string? Of(Guid panel)
        {
            lock (Gate)
            {
                return Names().TryGetValue(panel, out string? name) ? name : null;
            }
        }

        /// <summary>True when the name is new or different.</summary>
        public static bool Set(Guid panel, string name)
        {
            lock (Gate)
            {
                Dictionary<Guid, string> names = Names();
                if (names.TryGetValue(panel, out string? was) && was == name) return false;
                names[panel] = name;
                try
                {
                    // One line each; a name never holds a line break, which XProtect does not allow in names either.
                    File.WriteAllLines(FilePath, names.Select(n => n.Key.ToString("D") + "=" + n.Value.Replace("\r", " ").Replace("\n", " ")));
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(PanelNames), ex);
                }

                return true;
            }
        }

        private static Dictionary<Guid, string> Names()
        {
            if (_names != null) return _names;
            _names = new Dictionary<Guid, string>();
            try
            {
                if (File.Exists(FilePath))
                {
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0 && Guid.TryParse(line.Substring(0, eq), out Guid id) && line.Length > eq + 1) _names[id] = line.Substring(eq + 1).Trim();
                    }
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(PanelNames), ex);
            }

            return _names;
        }
    }
}
