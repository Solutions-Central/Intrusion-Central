using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Drivers.Bosch
{
    /// <summary>
    /// Keeps the reads a panel can live without from ever costing the panel's connection for good.
    /// Areas and points are what the plugin is for; outputs, doors, users and the rest are extra. If
    /// the connection is lost three times in a row while the same extra read is under way, that read is
    /// left out from then on, so a panel that cannot answer it still comes online with the rest.
    /// A read the panel plainly refuses costs nothing and is simply asked again next time.
    /// One of these lives as long as the feed, across reconnections.
    /// </summary>
    public sealed class OptionalReads
    {
        private const int FailuresAllowed = 3;

        private readonly object _gate = new object();
        private readonly HashSet<string> _running = new HashSet<string>();
        private readonly Dictionary<string, int> _failures = new Dictionary<string, int>();
        private readonly HashSet<string> _off = new HashSet<string>();

        /// <summary>The reads that are left out, by name.</summary>
        public IReadOnlyList<string> LeftOut
        {
            get
            {
                lock (_gate) return _off.OrderBy(s => s).ToList();
            }
        }

        /// <summary>
        /// Runs one read. Null when the panel refused it or it is being left out. Anything else that
        /// goes wrong is passed on, with the read still marked as under way.
        /// </summary>
        public async Task<T?> ReadAsync<T>(string name, Func<Task<T>> read)
            where T : class
        {
            if (read is null) throw new ArgumentNullException(nameof(read));
            lock (_gate)
            {
                if (_off.Contains(name)) return null;
                _running.Add(name);
            }

            try
            {
                T result = await read().ConfigureAwait(false);
                Finished(name, true);
                return result;
            }
            catch (Mode2RefusedException)
            {
                Finished(name, true);
                return null;
            }
            catch (OperationCanceledException)
            {
                // Stopped on purpose. That says nothing about the read.
                Finished(name, false);
                throw;
            }
        }

        /// <summary>
        /// Called when the connection has ended. Returns the reads that are left out from now on
        /// because the connection ended, again, while they were under way.
        /// </summary>
        public IReadOnlyList<string> ConnectionEnded()
        {
            var dropped = new List<string>();
            lock (_gate)
            {
                foreach (string name in _running)
                {
                    int count = _failures.TryGetValue(name, out int before) ? before + 1 : 1;
                    _failures[name] = count;
                    if (count >= FailuresAllowed && _off.Add(name)) dropped.Add(name);
                }

                _running.Clear();
            }

            return dropped;
        }

        private void Finished(string name, bool worked)
        {
            lock (_gate)
            {
                _running.Remove(name);
                if (worked) _failures.Remove(name);
            }
        }
    }

    /// <summary>
    /// Reads how a panel is set up beyond its areas and points: the devices on its bus, its user
    /// groups and users, its authority levels and its schedules. It takes a while (hundreds of small
    /// questions), so it runs beside the live connection, never in its way. Each part stands alone:
    /// a part the panel will not give is left as not known and the others are still read.
    /// </summary>
    public static class BoschProgrammingReader
    {
        /// <summary>How many positions each kind of device has on the largest panel's bus.</summary>
        private static readonly KeyValuePair<PanelDeviceKind, int>[] DevicePositions =
        {
            new KeyValuePair<PanelDeviceKind, int>(PanelDeviceKind.Keypad, 32),
            new KeyValuePair<PanelDeviceKind, int>(PanelDeviceKind.DoorController, 32),
            new KeyValuePair<PanelDeviceKind, int>(PanelDeviceKind.InputModule, 59),
            new KeyValuePair<PanelDeviceKind, int>(PanelDeviceKind.OutputModule, 59),
            new KeyValuePair<PanelDeviceKind, int>(PanelDeviceKind.PowerSupply, 8),
            new KeyValuePair<PanelDeviceKind, int>(PanelDeviceKind.NetworkModule, 2),
            new KeyValuePair<PanelDeviceKind, int>(PanelDeviceKind.WirelessReceiver, 1),
        };

        private const int MostGroups = 32;
        private const int MostLevels = 15;
        private const int MostSchedules = 255;

        /// <param name="areas">The panel's configured areas. A user's authority is only listed for these.</param>
        /// <param name="keepGoing">Asked between questions. False stops the read where it is.</param>
        public static async Task<PanelProgramming> ReadAsync(Mode2Client client, OptionalReads optional, IReadOnlyList<int> areas, Func<bool> keepGoing)
        {
            if (client is null) throw new ArgumentNullException(nameof(client));
            if (optional is null) throw new ArgumentNullException(nameof(optional));
            if (areas is null) throw new ArgumentNullException(nameof(areas));
            if (keepGoing is null) throw new ArgumentNullException(nameof(keepGoing));

            CancellationToken none = CancellationToken.None;
            void Check()
            {
                if (!keepGoing()) throw new OperationCanceledException();
            }

            string firmware = await optional.ReadAsync("panel firmware", async () =>
                (await client.GetModuleVersionAsync(0, 0, none).ConfigureAwait(false))?.Firmware.ToString() ?? string.Empty).ConfigureAwait(false) ?? string.Empty;

            List<PanelDevice>? devices = await optional.ReadAsync("devices", async () =>
            {
                var list = new List<PanelDevice>();
                foreach (KeyValuePair<PanelDeviceKind, int> kind in DevicePositions)
                {
                    Check();
                    IReadOnlyList<ModuleReading> readings = await client.GetModuleReadingsAsync((byte)kind.Key, Enumerable.Range(1, kind.Value).ToList(), none).ConfigureAwait(false);

                    // A position with nothing on it reads as missing, the same as a device that has gone
                    // quiet. Only what answers is listed; one that stops answering is noticed because it was listed before.
                    foreach (ModuleReading reading in readings.Where(r => !r.Missing))
                    {
                        Check();
                        ModuleVersion? version = await client.GetModuleVersionAsync(reading.Type, reading.Index, none).ConfigureAwait(false);
                        list.Add(new PanelDevice(kind.Key, reading.Index, version == null || version.Firmware.Equals(new Version(0, 0, 0)) ? string.Empty : version.Firmware.ToString(),
                            true, reading.Tampered, reading.InTrouble, reading.HasVoltage ? reading.Millivolts : (int?)null));
                    }
                }

                return list;
            }).ConfigureAwait(false);

            List<PanelUserGroup>? groups = await optional.ReadAsync("user groups", async () =>
            {
                var list = new List<PanelUserGroup>();
                for (int group = 1; group <= MostGroups; group++)
                {
                    Check();
                    string? name = await client.GetUserGroupNameAsync(group, none).ConfigureAwait(false);
                    if (name == null) break;
                    list.Add(new PanelUserGroup(group, name));
                }

                return list;
            }).ConfigureAwait(false);

            List<PanelUser>? users = await optional.ReadAsync("users", async () =>
            {
                // The list of users is only to be had with the longer kind of command. Without it there
                // would be two thousand numbers to try one by one, so the users are then left as not known.
                if (!await client.SupportsLongCommandsAsync(none).ConfigureAwait(false)) throw new Mode2RefusedException(0xC9, 0x07);

                IReadOnlyDictionary<int, string> names = await client.GetUserNamesAsync(none).ConfigureAwait(false);
                var configured = new HashSet<int>(areas);
                var list = new List<PanelUser>();
                foreach (KeyValuePair<int, string> named in names.OrderBy(n => n.Key))
                {
                    Check();

                    // This reply carries the user's passcode. The client wipes it before handing anything back.
                    UserReading? user = await client.GetUserAsync(named.Key, none).ConfigureAwait(false);
                    list.Add(user == null
                        ? new PanelUser(named.Key, named.Value, 0, Array.Empty<KeyValuePair<int, int>>())
                        : new PanelUser(named.Key, named.Value, user.Group, user.Authority.Where(a => configured.Contains(a.Key)).OrderBy(a => a.Key).ToList()));
                }

                return list;
            }).ConfigureAwait(false);

            List<PanelAuthorityLevel>? levels = await optional.ReadAsync("authority levels", async () =>
            {
                var list = new List<PanelAuthorityLevel>();
                for (int level = 1; level <= MostLevels; level++)
                {
                    Check();
                    byte[]? map = await client.GetAuthorityMapAsync(level, none).ConfigureAwait(false);
                    if (map == null) continue;
                    string? name = await client.GetAuthorityNameAsync(level, none).ConfigureAwait(false);
                    list.Add(new PanelAuthorityLevel(level, name ?? string.Empty, AuthorityWords.For(map)));
                }

                return list;
            }).ConfigureAwait(false);

            List<PanelSchedule>? schedules = await optional.ReadAsync("schedules", async () =>
            {
                var list = new List<PanelSchedule>();
                for (int number = 1; number <= MostSchedules; number++)
                {
                    Check();
                    SkedReading? sked = await client.GetSkedAsync(number, none).ConfigureAwait(false);
                    if (sked == null) break;

                    // A panel has room for dozens. Only the ones somebody has set up are worth listing.
                    if (sked.IsSet) list.Add(ToSchedule(sked));
                }

                return list;
            }).ConfigureAwait(false);

            return new PanelProgramming(devices, groups, users, levels, schedules, firmware);
        }

        public static PanelSchedule ToSchedule(SkedReading sked)
        {
            if (sked is null) throw new ArgumentNullException(nameof(sked));

            // Sunday is the highest of the seven day bits, Saturday the lowest.
            var days = new bool[7];
            for (int i = 0; i < 7; i++) days[i] = (sked.Days & (0x40 >> i)) != 0;
            return new PanelSchedule(sked.Number, sked.Enabled, days, sked.Month, sked.Day, sked.Hour, sked.Minute, (sked.Days & 0x80) != 0, sked.Editable);
        }
    }

    /// <summary>
    /// Puts what an authority level allows into a few plain words. The panel has about a hundred
    /// separate permissions; an administrator looking at a level wants to know the handful of things
    /// that matter here, not the hundred.
    /// </summary>
    public static class AuthorityWords
    {
        /// <param name="map">The panel's list of permission bits for one level. The first byte's top bit is permission 1.</param>
        public static IReadOnlyList<string> For(byte[] map)
        {
            if (map is null) throw new ArgumentNullException(nameof(map));

            bool Has(params int[] permissions) => permissions.Any(p => (p - 1) / 8 < map.Length && (map[(p - 1) / 8] & (0x80 >> ((p - 1) % 8))) != 0);

            var words = new List<string>();
            if (Has(1, 8, 9, 10, 11)) words.Add("Arm");
            if (Has(3, 6)) words.Add("Disarm");
            if (Has(2)) words.Add("Arm Over Open Points");
            if (Has(18, 19)) words.Add("Bypass Points");
            if (Has(20, 21)) words.Add("Silence Bells and Reset Sensors");
            if (Has(22)) words.Add("Control Outputs");
            if (Has(68, 69, 70)) words.Add("Control Doors");
            if (Has(30, 31, 32)) words.Add("Change Users");
            if (Has(33, 35)) words.Add("Change Schedules");
            if (Has(24, 25, 26, 44, 45, 46)) words.Add("Run Tests");
            if (Has(38, 41, 80)) words.Add("Program the Panel");
            if (Has(14, 15, 16, 42)) words.Add("View Status and History");
            return words;
        }
    }
}
