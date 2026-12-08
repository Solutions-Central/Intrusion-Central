using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Programming;

namespace XpIntrusion.Drivers.Bosch
{
    /// <summary>
    /// A Bosch B/G panel's programming as the Workspace's tables (see <see cref="ProgrammingSchema"/>): read
    /// whole, and written a row at a time with the row read back afterwards. Only what the automation
    /// protocol documents is read or written; point profiles, a point's area and the like are read only.
    /// XProtect's own columns (device type, cameras) are left out here: the Event Server adds them.
    /// </summary>
    public static class BoschProgrammingSheet
    {
        private const int MostGroups = 32, MostLevels = 15, MostSchedules = 255, MostWindows = 32, MostHolidayLists = 8, MostCustomFunctions = 32;

        public static ProgrammingSchema.Limits LimitsFor(PanelModel model, int areas) => new ProgrammingSchema.Limits(
            Math.Max(1, Math.Min(32, areas)), MostGroups, MostLevels,
            model == PanelModel.B9512G ? 63 : model == PanelModel.B8512G ? 31 : 20, MostHolidayLists);

        /// <summary>Reads every table. A table the panel will not give is left out; the rest is still read.</summary>
        public static async Task<ProgrammingSheet> ReadAsync(Mode2Client client, PanelLayout layout, Guid panelId, ProgrammingSchema.Limits limits, DateTimeOffset now, CancellationToken ct)
        {
            if (client is null) throw new ArgumentNullException(nameof(client));
            if (layout is null) throw new ArgumentNullException(nameof(layout));

            var tables = new Dictionary<ProgrammingTable, IReadOnlyList<ProgrammingRow>>();
            async Task Table(ProgrammingTable table, Func<Task<List<ProgrammingRow>>> read)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    tables[table] = await read().ConfigureAwait(false);
                }
                catch (Mode2RefusedException)
                {
                    // This panel will not give this table: it is left out, and shown as not known.
                }
            }

            await Table(ProgrammingTable.Areas, async () =>
            {
                IReadOnlyDictionary<int, string> names = await client.GetAreaNamesAsync(ct).ConfigureAwait(false);
                return layout.Areas.Select(a => AreaRow(a, Name(names, a))).ToList();
            }).ConfigureAwait(false);

            await Table(ProgrammingTable.Points, async () =>
            {
                List<int> points = layout.PointsByArea.Values.SelectMany(p => p).Distinct().OrderBy(p => p).ToList();
                IReadOnlyDictionary<int, string> names = await client.GetPointNamesAsync(ct).ConfigureAwait(false);
                IReadOnlyList<PointReading> readings = points.Count == 0 ? Array.Empty<PointReading>() : await client.GetPointReadingsAsync(points, ct).ConfigureAwait(false);
                return points.Select(p => PointRow(p, Name(names, p), readings.FirstOrDefault(r => r.Number == p))).ToList();
            }).ConfigureAwait(false);

            if (layout.Doors != null)
            {
                await Table(ProgrammingTable.Doors, async () =>
                {
                    var rows = new List<ProgrammingRow>();
                    foreach (int door in layout.Doors.Keys.OrderBy(d => d)) rows.Add(NameRow(door, await client.GetDoorNameAsync(door, ct).ConfigureAwait(false)));
                    return rows;
                }).ConfigureAwait(false);
            }

            if (layout.Outputs != null)
            {
                await Table(ProgrammingTable.Outputs, async () =>
                {
                    IReadOnlyDictionary<int, string> names = layout.Outputs.Count == 0 ? new Dictionary<int, string>() : await client.GetOutputNamesAsync(ct).ConfigureAwait(false);
                    var rows = new List<ProgrammingRow>();
                    foreach (int output in layout.Outputs.Keys.OrderBy(o => o))
                    {
                        rows.Add(OutputRow(output, Name(names, output), await client.GetOutputProfileNumberAsync(output, ct).ConfigureAwait(false)));
                    }

                    return rows;
                }).ConfigureAwait(false);
            }

            await Table(ProgrammingTable.OutputProfiles, async () =>
            {
                var rows = new List<ProgrammingRow>();
                for (int profile = 1; profile <= limits.OutputProfiles; profile++)
                {
                    try
                    {
                        rows.Add(NameRow(profile, await client.GetOutputProfileNameAsync(profile, ct).ConfigureAwait(false)));
                    }
                    catch (Mode2RefusedException ex) when (ex.Code == 0x05 && rows.Count > 0)
                    {
                        break;
                    }
                }

                return rows;
            }).ConfigureAwait(false);

            await Table(ProgrammingTable.CustomFunctions, async () =>
            {
                var rows = new List<ProgrammingRow>();
                for (int row = 1; row <= MostCustomFunctions; row++)
                {
                    try
                    {
                        rows.Add(NameRow(row, await client.GetCustomFunctionNameAsync(ProgrammingSchema.FirstCustomFunction + row - 1, ct).ConfigureAwait(false)));
                    }
                    catch (Mode2RefusedException ex) when (ex.Code == 0x05 && rows.Count > 0)
                    {
                        break;
                    }
                }

                return rows;
            }).ConfigureAwait(false);

            // Users and their cards: the list of users is only to be had with the longer kind of command.
            if (await client.SupportsLongCommandsAsync(ct).ConfigureAwait(false))
            {
                IReadOnlyDictionary<int, string>? names = null;
                try
                {
                    names = await client.GetUserNamesAsync(ct).ConfigureAwait(false);
                }
                catch (Mode2RefusedException)
                {
                }

                if (names != null)
                {
                    var users = new List<ProgrammingRow>();
                    var cards = new List<ProgrammingRow>();
                    foreach (int number in names.Keys.OrderBy(n => n))
                    {
                        ct.ThrowIfCancellationRequested();
                        UserReading? user = await client.GetUserAsync(number, ct).ConfigureAwait(false);
                        if (user == null) continue;
                        users.Add(UserRow(user, layout.Areas));
                        UserInfoReading? info = await TryAsync(() => client.GetUserInfoAsync(number, ct)).ConfigureAwait(false);
                        if (info != null) cards.Add(CardRow(info));
                    }

                    tables[ProgrammingTable.Users] = users;
                    if (cards.Count > 0 || users.Count == 0) tables[ProgrammingTable.Cards] = cards;
                }
            }

            await Table(ProgrammingTable.UserGroups, async () =>
            {
                var rows = new List<ProgrammingRow>();
                for (int group = 1; group <= MostGroups; group++)
                {
                    string? name = await client.GetUserGroupNameAsync(group, ct).ConfigureAwait(false);
                    if (name == null) break;
                    rows.Add(NameRow(group, name));
                }

                return rows;
            }).ConfigureAwait(false);

            await Table(ProgrammingTable.AuthorityLevels, async () =>
            {
                var rows = new List<ProgrammingRow>();
                for (int level = 1; level <= MostLevels; level++)
                {
                    byte[]? map = await client.GetAuthorityMapAsync(level, ct).ConfigureAwait(false);
                    if (map == null) continue;
                    string? name = level == 15 ? string.Empty : await client.GetAuthorityNameAsync(level, ct).ConfigureAwait(false);
                    rows.Add(LevelRow(level, name ?? string.Empty, map));
                }

                return rows;
            }).ConfigureAwait(false);

            await Table(ProgrammingTable.Schedules, async () =>
            {
                var rows = new List<ProgrammingRow>();
                for (int number = 1; number <= MostSchedules; number++)
                {
                    SkedReading? sked = await client.GetSkedAsync(number, ct).ConfigureAwait(false);
                    if (sked == null) break;
                    rows.Add(SkedRow(sked));
                }

                return rows;
            }).ConfigureAwait(false);

            await Table(ProgrammingTable.UserGroupWindows, async () =>
            {
                var rows = new List<ProgrammingRow>();
                for (int number = 1; number <= MostWindows; number++)
                {
                    WindowReading? w = await client.GetUserGroupWindowAsync(number, ct).ConfigureAwait(false);
                    if (w == null) break;
                    rows.Add(WindowRow(w));
                }

                return rows;
            }).ConfigureAwait(false);

            await Table(ProgrammingTable.OpenCloseWindows, async () =>
            {
                var rows = new List<ProgrammingRow>();
                for (int number = 1; number <= MostWindows; number++)
                {
                    OpenCloseReading? w = await client.GetOpenCloseWindowAsync(number, ct).ConfigureAwait(false);
                    if (w == null) break;
                    rows.Add(OpenCloseRow(w));
                }

                return rows;
            }).ConfigureAwait(false);

            await Table(ProgrammingTable.Holidays, async () =>
            {
                var rows = new List<ProgrammingRow>();
                for (int list = 1; list <= MostHolidayLists; list++)
                {
                    byte[]? mask = await client.GetHolidaysAsync(list, ct).ConfigureAwait(false);
                    if (mask == null) break;
                    rows.Add(HolidayRow(list, mask));
                }

                return rows;
            }).ConfigureAwait(false);

            return new ProgrammingSheet(panelId, now, tables);
        }

        /// <summary>
        /// Writes one row and reads it back. A refusal is put in plain words; a lost connection is thrown,
        /// because then it is not known whether the panel took it.
        /// </summary>
        /// <param name="current">The row as it stands (null for one being added), for what the write must keep as it was.</param>
        public static async Task<RowWriteResult> WriteRowAsync(Mode2Client client, PanelLayout layout, ProgrammingSchema.Limits limits, RowWrite write, CancellationToken ct)
        {
            if (client is null) throw new ArgumentNullException(nameof(client));
            if (write is null) throw new ArgumentNullException(nameof(write));
            int n = write.Row;
            bool Changed(string key) => write.Changed.Contains(key);
            try
            {
                switch (write.Table)
                {
                    case ProgrammingTable.Areas:
                        await client.SetAreaNameAsync(n, write.Cell("name"), ct).ConfigureAwait(false);
                        layout.Rename(write.Table, n, write.Cell("name"));
                        return Ok(AreaRow(n, await client.GetNumberedNameAsync(0x29, n, ct).ConfigureAwait(false) ?? string.Empty));

                    case ProgrammingTable.Points:
                        await client.SetPointNameAsync(n, write.Cell("name"), ct).ConfigureAwait(false);
                        layout.Rename(write.Table, n, write.Cell("name"));
                        IReadOnlyList<PointReading> point = await client.GetPointReadingsAsync(new[] { n }, ct).ConfigureAwait(false);
                        return Ok(PointRow(n, await client.GetNumberedNameAsync(0x3C, n, ct).ConfigureAwait(false) ?? string.Empty, point.FirstOrDefault(p => p.Number == n)));

                    case ProgrammingTable.Doors:
                        await client.SetDoorNameAsync(n, write.Cell("name"), ct).ConfigureAwait(false);
                        layout.Rename(write.Table, n, write.Cell("name"));
                        return Ok(NameRow(n, await client.GetDoorNameAsync(n, ct).ConfigureAwait(false)));

                    case ProgrammingTable.Outputs:
                        if (Changed("name")) await client.SetOutputNameAsync(n, write.Cell("name"), ct).ConfigureAwait(false);
                        if (Changed("profile")) await client.SetOutputProfileNumberAsync(n, ProgrammingCells.ToNumber(write.Cell("profile")) ?? 0, ct).ConfigureAwait(false);
                        if (Changed("name")) layout.Rename(write.Table, n, write.Cell("name"));
                        IReadOnlyDictionary<int, string> outputNames = await client.GetOutputNamesAsync(ct).ConfigureAwait(false);
                        return Ok(OutputRow(n, Name(outputNames, n), await client.GetOutputProfileNumberAsync(n, ct).ConfigureAwait(false)));

                    case ProgrammingTable.OutputProfiles:
                        await client.SetOutputProfileNameAsync(n, write.Cell("name"), ct).ConfigureAwait(false);
                        return Ok(NameRow(n, await client.GetOutputProfileNameAsync(n, ct).ConfigureAwait(false)));

                    case ProgrammingTable.CustomFunctions:
                        int function = ProgrammingSchema.FirstCustomFunction + n - 1;
                        await client.SetCustomFunctionNameAsync(function, write.Cell("name"), ct).ConfigureAwait(false);
                        return Ok(NameRow(n, await client.GetCustomFunctionNameAsync(function, ct).ConfigureAwait(false)));

                    case ProgrammingTable.UserGroups:
                        await client.SetUserGroupNameAsync(n, write.Cell("name"), ct).ConfigureAwait(false);
                        return Ok(NameRow(n, await client.GetUserGroupNameAsync(n, ct).ConfigureAwait(false) ?? string.Empty));

                    case ProgrammingTable.AuthorityLevels:
                        if (n == 15) return RowWriteResult.Refused("Level 15 is the installer's: the panel does not let it be changed.");
                        byte[] was = await client.GetAuthorityMapAsync(n, ct).ConfigureAwait(false) ?? new byte[14];
                        if (Changed("allows")) await client.SetAuthorityMapAsync(n, Map(write.Cell("allows"), was), ct).ConfigureAwait(false);
                        if (Changed("name")) await client.SetAuthorityNameAsync(n, write.Cell("name"), ct).ConfigureAwait(false);
                        byte[] map = await client.GetAuthorityMapAsync(n, ct).ConfigureAwait(false) ?? new byte[14];
                        return Ok(LevelRow(n, await client.GetAuthorityNameAsync(n, ct).ConfigureAwait(false) ?? string.Empty, map));

                    case ProgrammingTable.Schedules:
                        await client.SetSkedAsync(Sked(n, write), ct).ConfigureAwait(false);
                        SkedReading? sked = await client.GetSkedAsync(n, ct).ConfigureAwait(false);
                        return sked == null ? RowWriteResult.Refused("The panel has no schedule " + n + ".") : Ok(SkedRow(sked));

                    case ProgrammingTable.UserGroupWindows:
                        await client.SetUserGroupWindowAsync(Window(n, write), ct).ConfigureAwait(false);
                        WindowReading? window = await client.GetUserGroupWindowAsync(n, ct).ConfigureAwait(false);
                        return window == null ? RowWriteResult.Refused("The panel has no user group window " + n + ".") : Ok(WindowRow(window));

                    case ProgrammingTable.OpenCloseWindows:
                        await client.SetOpenCloseWindowAsync(OpenClose(n, write), ct).ConfigureAwait(false);
                        OpenCloseReading? oc = await client.GetOpenCloseWindowAsync(n, ct).ConfigureAwait(false);
                        return oc == null ? RowWriteResult.Refused("The panel has no open/close window " + n + ".") : Ok(OpenCloseRow(oc));

                    case ProgrammingTable.Holidays:
                        await client.SetHolidaysAsync(n, HolidayMask(write.Cell("dates")), ct).ConfigureAwait(false);
                        byte[]? holidays = await client.GetHolidaysAsync(n, ct).ConfigureAwait(false);
                        return holidays == null ? RowWriteResult.Refused("The panel has no holiday list " + n + ".") : Ok(HolidayRow(n, holidays));

                    case ProgrammingTable.Users:
                        return await WriteUserAsync(client, layout, limits, write, ct).ConfigureAwait(false);

                    case ProgrammingTable.Cards:
                        return await WriteCardsAsync(client, write, ct).ConfigureAwait(false);

                    default:
                        return RowWriteResult.Refused("This table cannot be changed here.");
                }
            }
            catch (Mode2RefusedException ex)
            {
                return RowWriteResult.Refused(Explain(write, ex));
            }
        }

        private static async Task<RowWriteResult> WriteUserAsync(Mode2Client client, PanelLayout layout, ProgrammingSchema.Limits limits, RowWrite write, CancellationToken ct)
        {
            int n = write.Row;
            if (write.Kind == RowWriteKind.Remove)
            {
                await client.DeleteUserAsync(n, ct).ConfigureAwait(false);
                return (await client.GetUserAsync(n, ct).ConfigureAwait(false)) == null ? new RowWriteResult(null, null) : RowWriteResult.Refused("The panel still has this user.");
            }

            int group = ProgrammingCells.ToNumber(write.Cell("group")) ?? 0;
            IReadOnlyDictionary<int, int> wanted = ProgrammingCells.ToAreaLevels(write.Cell("levels"), limits.Areas);
            byte[] passcode;
            IReadOnlyList<byte>? levels;
            if (write.Kind == RowWriteKind.Add)
            {
                passcode = Mode2Client.PackPasscode(write.Passcode);
                levels = Enumerable.Range(1, limits.Areas).Select(a => wanted.TryGetValue(a, out int l) ? (byte)l : (byte)0).ToList();
            }
            else
            {
                // A user is rewritten whole: what is not being changed is sent back as the panel holds it, the passcode too.
                (UserReading User, byte[] Passcode)? current = await client.GetUserForChangeAsync(n, ct).ConfigureAwait(false);
                if (current == null) return RowWriteResult.Refused("The panel has no user " + n + ".");
                byte[] kept = current.Value.Passcode;
                try
                {
                    passcode = write.Passcode != null ? Mode2Client.PackPasscode(write.Passcode) : (byte[])kept.Clone();
                }
                finally
                {
                    Array.Clear(kept, 0, kept.Length);
                }

                // User 0's levels cannot be sent at all; other areas than the configured ones keep what they have.
                var configured = new HashSet<int>(layout.Areas);
                IReadOnlyList<byte> had = current.Value.User.Levels;
                levels = n == 0 ? null : Enumerable.Range(1, Math.Max(limits.Areas, had.Count))
                    .Select(a => configured.Contains(a) ? (byte)(wanted.TryGetValue(a, out int l) ? l : 0) : At(had, a))
                    .ToList();
            }

            await client.WriteUserAsync(write.Kind == RowWriteKind.Add, n, group, passcode, write.Cell("name"), levels, ct).ConfigureAwait(false);
            UserReading? after = await client.GetUserAsync(n, ct).ConfigureAwait(false);
            return after == null ? RowWriteResult.Refused("The panel did not keep the user.") : Ok(UserRow(after, layout.Areas));
        }

        private static byte At(IReadOnlyList<byte> levels, int area) => area - 1 < levels.Count ? levels[area - 1] : (byte)0;

        private static async Task<RowWriteResult> WriteCardsAsync(Mode2Client client, RowWrite write, CancellationToken ct)
        {
            UserInfoReading? info = await client.GetUserInfoAsync(write.Row, ct).ConfigureAwait(false);
            if (info == null) return RowWriteResult.Refused("The panel has no user " + write.Row + ".");

            byte[] card = info.CardData;
            if (write.Changed.Contains("siteCode") || write.Changed.Contains("cardNumber"))
            {
                if (info.CardType != 0) return RowWriteResult.Refused("Only 26-bit cards can be changed here; this panel uses another card format. Change it in RPS.");
                int? site = ProgrammingCells.ToNumber(write.Cell("siteCode"));
                int? number = ProgrammingCells.ToNumber(write.Cell("cardNumber"));
                card = site == null || number == null
                    ? new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }
                    : new byte[] { 0x00, 0x00, (byte)number.Value, (byte)(number.Value >> 8), (byte)site.Value };
            }

            uint rfid = info.Rfid;
            if (write.Changed.Contains("fob"))
            {
                string fob = write.Cell("fob");
                rfid = fob.Length == 0 ? 0xFFFFFFFF : Convert.ToUInt32(fob, 16);
            }

            await client.SetUserInfoAsync(info with { CardData = card, Rfid = rfid }, ct).ConfigureAwait(false);
            UserInfoReading? after = await client.GetUserInfoAsync(write.Row, ct).ConfigureAwait(false);
            return after == null ? RowWriteResult.Refused("The panel did not keep the user.") : Ok(CardRow(after));
        }

        /// <summary>What a refusal means for this row, in plain words.</summary>
        internal static string Explain(RowWrite write, Mode2RefusedException refusal)
        {
            switch (refusal.Code)
            {
                case 0x50: return "The panel already has a user with that passcode. Choose another.";
                case 0xE3: return "Another user already has that wireless fob.";
                case 0xE4: return "Another user already has that card.";
                case 0xE1: return "That is not a wireless fob ID the panel accepts.";
                case 0xE2: return "The panel has as many wireless devices as it can take.";
                case 0xE5: return "The panel does not accept that card number for its card format.";
                case 0xE0: return "The panel has no wireless device with that ID.";
                case 0xE9: return "The panel does not accept that month.";
                case 0xEA: return "The panel does not accept that day.";
                case 0xEB: return "The panel does not accept that hour.";
                case 0xEC: return "The panel does not accept that minute.";
                case 0xE8: return "A window's start and end must differ to turn it on.";
                case 0x06: return "The panel's automation user is not allowed to change this. That is set on the panel.";
                case 0x05:
                    if (write.Table == ProgrammingTable.OpenCloseWindows || write.Table == ProgrammingTable.UserGroupWindows)
                        return "The panel does not accept these times: they must run from early to late and not cross midnight, and not-on-holidays needs a holiday list.";
                    if (write.Table == ProgrammingTable.Users && write.Row == 0) return "The panel does not let user 0's authority be changed over the automation connection.";
                    return "The panel does not accept this value for " + write.Table + " " + write.Row + ".";
                case 0x03:
                case 0x07:
                case 0x0E:
                    return "This panel does not let that be changed over the automation connection.";
                default:
                    return refusal.Message;
            }
        }

        // ---- Rows from readings ----------------------------------------------------------------------

        private static RowWriteResult Ok(ProgrammingRow row) => new RowWriteResult(row, null);

        private static string Name(IReadOnlyDictionary<int, string> names, int number) => names.TryGetValue(number, out string? name) ? name : string.Empty;

        private static ProgrammingRow Row(int number, params (string Key, string Value)[] cells) =>
            new ProgrammingRow(number, cells.ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal));

        internal static ProgrammingRow NameRow(int number, string name) => Row(number, ("name", name ?? string.Empty));

        internal static ProgrammingRow AreaRow(int number, string name) => NameRow(number, name);

        internal static ProgrammingRow PointRow(int number, string name, PointReading? reading) => Row(number,
            ("name", name ?? string.Empty),
            ("area", reading != null && reading.Area > 0 ? ProgrammingCells.Number(reading.Area) : string.Empty),
            ("profile", reading != null ? ProgrammingCells.Number(reading.ProfileCode) : string.Empty),
            ("bypassable", reading != null ? ProgrammingCells.Bool(reading.Bypassable) : string.Empty));

        internal static ProgrammingRow OutputRow(int number, string name, int profile) => Row(number, ("name", name ?? string.Empty), ("profile", ProgrammingCells.Number(profile)));

        internal static ProgrammingRow UserRow(UserReading user, IReadOnlyList<int> areas)
        {
            var configured = new HashSet<int>(areas);
            return Row(user.Number,
                ("name", user.Name),
                ("group", ProgrammingCells.Number(user.Group)),
                ("levels", ProgrammingCells.AreaLevels(user.Authority.Where(a => configured.Contains(a.Key)))));
        }

        internal static ProgrammingRow CardRow(UserInfoReading info)
        {
            (int Site, int Number)? card = info.Card26;
            return Row(info.Number,
                ("cardType", CardType(info.CardType)),
                ("siteCode", card != null ? ProgrammingCells.Number(card.Value.Site) : string.Empty),
                ("cardNumber", card != null ? ProgrammingCells.Number(card.Value.Number) : string.Empty),
                ("fob", info.HasFob ? info.Rfid.ToString("X8") : string.Empty));
        }

        private static string CardType(byte code)
        {
            switch (code)
            {
                case 0: return "26";
                case 3: return "37";
                case 5: return "35";
                case 6: return "32";
                case 9: return "37s";
                default: return string.Empty;
            }
        }

        internal static ProgrammingRow LevelRow(int level, string name, byte[] map)
        {
            var allows = ProgrammingSchema.AuthorityPermissions.Where(p => Has(map, int.Parse(p.Value, System.Globalization.CultureInfo.InvariantCulture))).Select(p => p.Value);
            return Row(level, ("name", name ?? string.Empty), ("allows", string.Join(",", allows)));
        }

        private static bool Has(byte[] map, int permission) => (permission - 1) / 8 < map.Length && (map[(permission - 1) / 8] & (0x80 >> ((permission - 1) % 8))) != 0;

        /// <summary>The permission bits for the chosen permissions; bits this version does not offer keep what the panel has.</summary>
        internal static byte[] Map(string allows, byte[] was)
        {
            var map = new byte[14];
            for (int i = 0; i < map.Length && i < was.Length; i++) map[i] = was[i];
            var offered = new HashSet<int>(ProgrammingSchema.AuthorityPermissions.Select(p => int.Parse(p.Value, System.Globalization.CultureInfo.InvariantCulture)));
            var chosen = new HashSet<int>(ProgrammingCells.ToNumbers(allows));
            foreach (int p in offered)
            {
                int at = (p - 1) / 8;
                if (at >= map.Length) continue;
                byte bit = (byte)(0x80 >> ((p - 1) % 8));
                map[at] = chosen.Contains(p) ? (byte)(map[at] | bit) : (byte)(map[at] & ~bit);
            }

            return map;
        }

        internal static ProgrammingRow SkedRow(SkedReading s) => Row(s.Number,
            ("enabled", ProgrammingCells.Bool(s.Enabled)),
            ("function", string.Empty),
            ("areas", string.Empty),
            ("days", DaysOf(s.Days)),
            ("date", ProgrammingCells.MonthDay(s.Month, s.Day)),
            ("time", ProgrammingCells.Time(s.Hour, s.Minute)),
            ("holidays", ListsOf(s.Holidays)),
            ("skipHolidays", ProgrammingCells.Bool((s.Days & 0x80) != 0)),
            ("keypadEditable", ProgrammingCells.Bool(s.Editable)));

        private static SkedReading Sked(int n, RowWrite w)
        {
            ProgrammingSchema.TryTime(w.Cell("time"), out int hour, out int minute);
            ProgrammingSchema.TryMonthDay(w.Cell("date"), out int month, out int day);
            return new SkedReading(n, ProgrammingCells.IsTrue(w.Cell("enabled")), (byte)(DayMask(w.Cell("days")) | (ProgrammingCells.IsTrue(w.Cell("skipHolidays")) ? 0x80 : 0)),
                ListMask(w.Cell("holidays")), month, day, hour, minute, ProgrammingCells.IsTrue(w.Cell("keypadEditable")));
        }

        internal static ProgrammingRow WindowRow(WindowReading w) => Row(w.Number,
            ("enabled", ProgrammingCells.Bool(w.Enabled)),
            ("group", ProgrammingCells.Number(w.Group)),
            ("days", DaysOf(w.Days)),
            ("start", ProgrammingCells.Time(w.StartHour, w.StartMinute)),
            ("end", ProgrammingCells.Time(w.EndHour, w.EndMinute)),
            ("holidays", ListsOf(w.Holidays)),
            ("skipHolidays", ProgrammingCells.Bool((w.Days & 0x80) != 0)));

        private static WindowReading Window(int n, RowWrite w)
        {
            bool on = ProgrammingCells.IsTrue(w.Cell("enabled"));
            ProgrammingSchema.TryTime(w.Cell("start"), out int sh, out int sm);
            ProgrammingSchema.TryTime(w.Cell("end"), out int eh, out int em);
            if (!on) sh = sm = eh = em = 0;
            return new WindowReading(n, on, Math.Max(1, ProgrammingCells.ToNumber(w.Cell("group")) ?? 1),
                (byte)(DayMask(w.Cell("days")) | (ProgrammingCells.IsTrue(w.Cell("skipHolidays")) ? 0x80 : 0)), sh, sm, eh, em, ListMask(w.Cell("holidays")));
        }

        private static readonly string[] OpenCloseTimes = { "openEarly", "openStart", "openStop", "closeEarly", "closeStart", "closeStop" };

        internal static ProgrammingRow OpenCloseRow(OpenCloseReading w)
        {
            var cells = new List<(string, string)>
            {
                ("enabled", ProgrammingCells.Bool(w.Enabled)),
                ("areas", ProgrammingCells.Numbers(w.Areas)),
                ("days", DaysOf(w.Days)),
                ("holidays", ListsOf(w.Holidays)),
                ("skipHolidays", ProgrammingCells.Bool((w.Days & 0x80) != 0)),
            };
            for (int i = 0; i < OpenCloseTimes.Length; i++) cells.Add((OpenCloseTimes[i], i < w.Times.Count ? ProgrammingCells.Time(w.Times[i].Hour, w.Times[i].Minute) : "00:00"));
            return Row(w.Number, cells.ToArray());
        }

        private static OpenCloseReading OpenClose(int n, RowWrite w)
        {
            bool on = ProgrammingCells.IsTrue(w.Cell("enabled"));
            var times = OpenCloseTimes.Select(k => ProgrammingSchema.TryTime(w.Cell(k), out int h, out int m) && on ? (h, m) : (0, 0)).ToList();
            return new OpenCloseReading(n, on, (byte)(DayMask(w.Cell("days")) | (ProgrammingCells.IsTrue(w.Cell("skipHolidays")) ? 0x80 : 0)), ListMask(w.Cell("holidays")),
                times, ProgrammingCells.ToNumbers(w.Cell("areas")));
        }

        internal static ProgrammingRow HolidayRow(int list, byte[] mask)
        {
            var dates = new List<(int, int)>();
            for (int day = 0; day < 366; day++)
            {
                if (day / 8 < mask.Length && (mask[day / 8] & (0x80 >> (day % 8))) != 0)
                {
                    DateTime date = LeapYearStart.AddDays(day);
                    dates.Add((date.Month, date.Day));
                }
            }

            return Row(list, ("dates", ProgrammingCells.Dates(dates)));
        }

        /// <summary>The panel counts the days of a leap year, so 29 February always has its own bit.</summary>
        private static readonly DateTime LeapYearStart = new DateTime(2024, 1, 1);

        internal static byte[] HolidayMask(string dates)
        {
            var mask = new byte[46];
            foreach ((int month, int day) in ProgrammingCells.ToDates(dates))
            {
                int index = (new DateTime(2024, month, day) - LeapYearStart).Days;
                mask[index / 8] |= (byte)(0x80 >> (index % 8));
            }

            return mask;
        }

        // Days of the week: 0x40 Sunday, 0x20 Monday ... 0x01 Saturday (0x80 is "not on holidays").
        private static readonly (DayOfWeek Day, byte Bit)[] DayBits =
        {
            (DayOfWeek.Sunday, 0x40), (DayOfWeek.Monday, 0x20), (DayOfWeek.Tuesday, 0x10), (DayOfWeek.Wednesday, 0x08),
            (DayOfWeek.Thursday, 0x04), (DayOfWeek.Friday, 0x02), (DayOfWeek.Saturday, 0x01),
        };

        internal static string DaysOf(byte mask) => ProgrammingCells.Days(DayBits.Where(d => (mask & d.Bit) != 0).Select(d => d.Day));

        internal static byte DayMask(string days)
        {
            var set = new HashSet<DayOfWeek>(ProgrammingCells.ToDays(days));
            return (byte)DayBits.Where(d => set.Contains(d.Day)).Aggregate(0, (m, d) => m | d.Bit);
        }

        // Holiday lists: 0x80 list 1 down to 0x01 list 8.
        internal static string ListsOf(byte mask) => ProgrammingCells.Numbers(Enumerable.Range(1, 8).Where(l => (mask & (0x80 >> (l - 1))) != 0));

        internal static byte ListMask(string lists) => (byte)ProgrammingCells.ToNumbers(lists).Where(l => l >= 1 && l <= 8).Aggregate(0, (m, l) => m | (0x80 >> (l - 1)));

        private static async Task<T?> TryAsync<T>(Func<Task<T?>> read) where T : class
        {
            try
            {
                return await read().ConfigureAwait(false);
            }
            catch (Mode2RefusedException)
            {
                return null;
            }
        }
    }
}
