using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XpIntrusion.Drivers.Bosch
{
    /// <summary>A user's cards and wireless fob, as the panel keeps them beside the user.</summary>
    /// <param name="CardType">The panel's card format code (0 = 26-bit). The panel's global setting decides it.</param>
    /// <param name="CardData">Five bytes of card data, laid out as the card type says; all 0xFF for no card.</param>
    /// <param name="Rfid">The wireless fob's id; 0 or 0xFFFFFFFF for none.</param>
    public sealed record UserInfoReading(int Number, byte Language, byte Supervision, uint Rfid, byte CardType, byte[] CardData, byte RemoteAccess)
    {
        public bool HasFob => Rfid != 0 && Rfid != 0xFFFFFFFF;

        /// <summary>A 26-bit card's site code and number; null for no card or another format.</summary>
        public (int Site, int Number)? Card26 =>
            CardType != 0 || CardData.Length < 5 || CardData.All(b => b == 0xFF) || CardData.All(b => b == 0) ? null : (CardData[4], CardData[2] | (CardData[3] << 8));
    }

    /// <summary>A user group's time window: when the group's users may use their passcodes and cards.</summary>
    /// <param name="Days">0x40 Sunday down to 0x01 Saturday; 0x80 means not on the holidays in <paramref name="Holidays"/>.</param>
    /// <param name="Holidays">Holiday lists, 0x80 = list 1 down to 0x01 = list 8.</param>
    public sealed record WindowReading(int Number, bool Enabled, int Group, byte Days, int StartHour, int StartMinute, int EndHour, int EndMinute, byte Holidays);

    /// <summary>An open/close window for a set of areas. Times in order: open early, open start, open stop, close early, close start, close stop.</summary>
    public sealed record OpenCloseReading(int Number, bool Enabled, byte Days, byte Holidays, IReadOnlyList<(int Hour, int Minute)> Times, IReadOnlyList<int> Areas);

    /// <summary>The panel's programming commands of the automation protocol. Everything here that sets something changes the panel.</summary>
    public sealed partial class Mode2Client
    {
        private const byte Primary = 0x00;

        // ---- Names -----------------------------------------------------------------------------

        /// <summary>One area's or point's name (0x29 / 0x3C, asking from the number before it). Empty when it has none.</summary>
        public async Task<string?> GetNumberedNameAsync(byte command, int number, CancellationToken ct)
        {
            int from = number - 1;
            byte[] d = await RequestAsync(command, new[] { (byte)(from >> 8), (byte)from, (byte)0x00, (byte)0x01 }, ct).ConfigureAwait(false);
            foreach (KeyValuePair<int, string> pair in Mode2Frame.ReadNumberedTexts(d))
            {
                if (pair.Key == number) return pair.Value;
                if (pair.Key > number) break;
            }

            return string.Empty;
        }

        public Task SetAreaNameAsync(int area, string name, CancellationToken ct) => RequestAsync(0x2A, Join(Word(area), new[] { Primary }, Text(name, 32)), ct);

        public Task SetPointNameAsync(int point, string name, CancellationToken ct) => RequestAsync(0x3D, Join(Word(point), new[] { Primary }, Text(name, 32)), ct);

        public Task SetDoorNameAsync(int door, string name, CancellationToken ct)
        {
            if (door < 1 || door > 255) throw new ArgumentOutOfRangeException(nameof(door));
            return RequestAsync(0x2F, Join(new[] { (byte)door, Primary }, Text(name, 32)), ct);
        }

        /// <summary>The short form for outputs up to 255, the longer one (a zero first) above that.</summary>
        public Task SetOutputNameAsync(int output, string name, CancellationToken ct) =>
            RequestAsync(0x34, output <= 255 ? Join(new[] { (byte)output, Primary }, Text(name, 32)) : Join(new byte[] { 0x00 }, Word(output), new[] { Primary }, Text(name, 32)), ct);

        public async Task<string> GetOutputProfileNameAsync(int profile, CancellationToken ct) =>
            Mode2Frame.ReadText(await RequestAsync(0x86, new[] { (byte)0x01, (byte)profile, Primary }, ct).ConfigureAwait(false), 0);

        public Task SetOutputProfileNameAsync(int profile, string name, CancellationToken ct) => RequestAsync(0x87, Join(new[] { (byte)0x01, (byte)profile, Primary }, Text(name, 32)), ct);

        /// <summary>The output profile an output follows, 0 for none.</summary>
        public async Task<int> GetOutputProfileNumberAsync(int output, CancellationToken ct)
        {
            byte[] d = await RequestAsync(0x88, Join(new byte[] { 0x01 }, Word(output)), ct).ConfigureAwait(false);
            return d.Length > 0 ? d[0] : 0;
        }

        public Task SetOutputProfileNumberAsync(int output, int profile, CancellationToken ct) => RequestAsync(0x89, Join(new byte[] { 0x01 }, Word(output), new[] { (byte)profile }), ct);

        /// <param name="function">The panel's number for it, 128 to 159.</param>
        public async Task<string> GetCustomFunctionNameAsync(int function, CancellationToken ct) =>
            Mode2Frame.ReadText(await RequestAsync(0x6D, new[] { (byte)0x01, (byte)function, Primary }, ct).ConfigureAwait(false), 0);

        public Task SetCustomFunctionNameAsync(int function, string name, CancellationToken ct) => RequestAsync(0x6C, Join(new[] { (byte)0x01, (byte)function, Primary }, Text(name, 18)), ct);

        public Task SetUserGroupNameAsync(int group, string name, CancellationToken ct) => RequestAsync(0xD6, Join(new[] { (byte)0x01, (byte)group, Primary }, Text(name, 32)), ct);

        /// <summary>Levels 1 to 14 only: 15 is the installer's and has no name.</summary>
        public Task SetAuthorityNameAsync(int level, string name, CancellationToken ct) => RequestAsync(0x8B, Join(new byte[] { 0x01 }, Word(level), new[] { Primary }, Text(name, 32)), ct);

        public Task SetAuthorityMapAsync(int level, byte[] map, CancellationToken ct)
        {
            if (map is null || map.Length != 14) throw new ArgumentException("The permission map is 14 bytes.", nameof(map));
            return RequestAsync(0xCD, Join(new[] { (byte)0x01, (byte)level }, map), ct);
        }

        // ---- Users -------------------------------------------------------------------------------

        /// <summary>
        /// A user with the passcode as the panel holds it (packed digits), for writing the user back unchanged.
        /// The caller wipes <c>passcode</c> as soon as it has been used. Null when there is no such user.
        /// </summary>
        public async Task<(UserReading User, byte[] Passcode)?> GetUserForChangeAsync(int user, CancellationToken ct)
        {
            byte[] d;
            try
            {
                d = await RequestAsync(0x40, Word(user), ct).ConfigureAwait(false);
            }
            catch (Mode2RefusedException)
            {
                return null;
            }

            const int passcodeAt = 3, passcodeLength = 4, nameAt = passcodeAt + passcodeLength;
            if (d.Length < nameAt + 1)
            {
                Array.Clear(d, 0, d.Length);
                throw new Mode2Exception("The panel's reply for a user was too short.");
            }

            var passcode = new byte[passcodeLength];
            Buffer.BlockCopy(d, passcodeAt, passcode, 0, passcodeLength);
            Array.Clear(d, passcodeAt, passcodeLength);

            int end = Array.IndexOf(d, (byte)0, nameAt);
            if (end < 0) end = d.Length;
            string name = Encoding.UTF8.GetString(d, nameAt, end - nameAt).Trim();
            var levels = new List<byte>();
            for (int i = end + 1; i < d.Length; i++) levels.Add(d[i]);
            return (new UserReading(Mode2Frame.ReadUInt16(d, 0), name, d[2], levels), passcode);
        }

        /// <summary>A passcode as the panel takes it: up to eight digits packed two to a byte, the rest 0xF.</summary>
        public static byte[] PackPasscode(string? digits)
        {
            var packed = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF };
            if (string.IsNullOrEmpty(digits)) return packed;
            if (digits!.Length > 8 || !digits.All(char.IsDigit)) throw new ArgumentException("A user's passcode is up to eight digits.", nameof(digits));
            for (int i = 0; i < digits.Length; i++)
            {
                int value = digits[i] - '0';
                packed[i / 2] = i % 2 == 0 ? (byte)((value << 4) | 0x0F) : (byte)((packed[i / 2] & 0xF0) | value);
            }

            return packed;
        }

        /// <summary>
        /// Adds (0x41) or rewrites (0x43) a user. <paramref name="levels"/> null leaves the levels out, which
        /// the panel requires for user 0. The packed passcode is wiped once sent.
        /// </summary>
        public async Task WriteUserAsync(bool add, int user, int group, byte[] passcode, string name, IReadOnlyList<byte>? levels, CancellationToken ct)
        {
            if (passcode is null || passcode.Length != 4) throw new ArgumentException("A packed passcode is four bytes.", nameof(passcode));
            byte[] data = Join(Word(user), new[] { (byte)group }, passcode, Text(name, 32), levels?.ToArray() ?? Array.Empty<byte>());
            try
            {
                await RequestAsync(add ? (byte)0x41 : (byte)0x43, data, ct).ConfigureAwait(false);
            }
            finally
            {
                Array.Clear(data, 0, data.Length);
                Array.Clear(passcode, 0, passcode.Length);
            }
        }

        public Task DeleteUserAsync(int user, CancellationToken ct) => RequestAsync(0x42, Word(user), ct);

        /// <summary>A user's cards and fob (Request User Information, format 1). Null when there is no such user.</summary>
        public async Task<UserInfoReading?> GetUserInfoAsync(int user, CancellationToken ct)
        {
            byte[] d;
            try
            {
                d = await RequestAsync(0x60, Join(new byte[] { 0x01 }, Word(user)), ct).ConfigureAwait(false);
            }
            catch (Mode2RefusedException)
            {
                return null;
            }

            // User (2), language, supervision, fob id (4), card type, card data (5), remote access.
            if (d.Length < 15) throw new Mode2Exception("The panel's reply for a user's cards was too short.");
            uint rfid = ((uint)d[4] << 24) | ((uint)d[5] << 16) | ((uint)d[6] << 8) | d[7];
            return new UserInfoReading(Mode2Frame.ReadUInt16(d, 0), d[2], d[3], rfid, d[8], d.Skip(9).Take(5).ToArray(), d[14]);
        }

        /// <summary>Sets a user's cards and fob (Set User Information, format 1). The card type must be the panel's own.</summary>
        public Task SetUserInfoAsync(UserInfoReading info, CancellationToken ct)
        {
            if (info is null) throw new ArgumentNullException(nameof(info));
            if (info.CardData.Length != 5) throw new ArgumentException("Card data is five bytes.", nameof(info));
            uint r = info.Rfid;
            return RequestAsync(0x61, Join(new byte[] { 0x01 }, Word(info.Number), new[] { info.Language, info.Supervision, (byte)(r >> 24), (byte)(r >> 16), (byte)(r >> 8), (byte)r, info.CardType },
                info.CardData, new[] { info.RemoteAccess }), ct);
        }

        // ---- Schedules, windows, holidays --------------------------------------------------------

        public Task SetSkedAsync(SkedReading sked, CancellationToken ct)
        {
            if (sked is null) throw new ArgumentNullException(nameof(sked));
            return RequestAsync(0x5D, new byte[]
            {
                (byte)sked.Number, sked.Enabled ? (byte)1 : (byte)0, sked.Days, sked.Holidays, (byte)sked.Month, (byte)sked.Day, (byte)sked.Hour, (byte)sked.Minute,
                sked.Editable ? (byte)1 : (byte)0, 0, 0, 0, 0, 0, 0,
            }, ct);
        }

        /// <summary>Null when the panel has no window of that number.</summary>
        public async Task<WindowReading?> GetUserGroupWindowAsync(int window, CancellationToken ct)
        {
            byte[] d;
            try
            {
                d = await RequestAsync(0xD1, new[] { (byte)0x01, (byte)window }, ct).ConfigureAwait(false);
            }
            catch (Mode2RefusedException ex) when (ex.Code == 0x05)
            {
                return null;
            }

            // Enabled, window, group, days, start hour and minute, end hour and minute, holiday lists.
            if (d.Length < 9) throw new Mode2Exception("The panel's reply for a user group window was too short.");
            return new WindowReading(window, d[0] != 0, d[2], d[3], d[4], d[5], d[6], d[7], d[8]);
        }

        public Task SetUserGroupWindowAsync(WindowReading w, CancellationToken ct) =>
            RequestAsync(0xD0, new byte[] { 0x01, (byte)w.Number, (byte)w.Group, w.Days, (byte)w.StartHour, (byte)w.StartMinute, (byte)w.EndHour, (byte)w.EndMinute, w.Holidays }, ct);

        /// <summary>Null when the panel has no window of that number.</summary>
        public async Task<OpenCloseReading?> GetOpenCloseWindowAsync(int window, CancellationToken ct)
        {
            byte[] d;
            try
            {
                d = await RequestAsync(0xD3, new[] { (byte)0x01, (byte)window }, ct).ConfigureAwait(false);
            }
            catch (Mode2RefusedException ex) when (ex.Code == 0x05)
            {
                return null;
            }

            // Enabled, days, holiday lists, six times of two bytes, then the areas.
            if (d.Length < 15) throw new Mode2Exception("The panel's reply for an open/close window was too short.");
            var times = new List<(int, int)>();
            for (int i = 0; i < 6; i++) times.Add((d[3 + i * 2], d[4 + i * 2]));
            return new OpenCloseReading(window, d[0] != 0, d[1], d[2], times, Mode2Frame.MaskToNumbers(d.Skip(15).ToArray()));
        }

        public Task SetOpenCloseWindowAsync(OpenCloseReading w, CancellationToken ct)
        {
            if (w is null) throw new ArgumentNullException(nameof(w));
            var data = new List<byte> { 0x01, (byte)w.Number, w.Days, w.Holidays };
            foreach ((int hour, int minute) in w.Times) { data.Add((byte)hour); data.Add((byte)minute); }
            if (w.Areas.Count > 0) data.AddRange(AreaMask(w.Areas));
            return RequestAsync(0xD2, data.ToArray(), ct);
        }

        /// <summary>The 46-byte day-of-year mask of a holiday list (a leap year's days: 29 February always has its bit). Null when there is no such list.</summary>
        public async Task<byte[]?> GetHolidaysAsync(int list, CancellationToken ct)
        {
            try
            {
                byte[] d = await RequestAsync(0xD5, new[] { (byte)0x01, (byte)list }, ct).ConfigureAwait(false);
                return d.Length >= 46 ? d.Take(46).ToArray() : throw new Mode2Exception("The panel's reply for a holiday list was too short.");
            }
            catch (Mode2RefusedException ex) when (ex.Code == 0x05)
            {
                return null;
            }
        }

        public Task SetHolidaysAsync(int list, byte[] mask, CancellationToken ct)
        {
            if (mask is null || mask.Length != 46) throw new ArgumentException("A holiday list is 46 bytes.", nameof(mask));
            return RequestAsync(0xD4, Join(new[] { (byte)0x01, (byte)list }, mask), ct);
        }

        // ---- Helpers -----------------------------------------------------------------------------

        /// <summary>Areas as the four-byte mask a US1 panel takes (area 1 is the first byte's top bit).</summary>
        internal static byte[] AreaMask(IReadOnlyList<int> areas)
        {
            var mask = new byte[4];
            foreach (int a in areas.Where(a => a >= 1 && a <= 32)) mask[(a - 1) / 8] |= (byte)(0x80 >> ((a - 1) % 8));
            return mask;
        }

        private static byte[] Word(int n)
        {
            if (n < 0 || n > 0xFFFF) throw new ArgumentOutOfRangeException(nameof(n));
            return new[] { (byte)(n >> 8), (byte)n };
        }

        /// <summary>A name as the panel takes it: at most so many characters, then a zero.</summary>
        private static byte[] Text(string? text, int most)
        {
            string value = (text ?? string.Empty).Trim();
            if (value.Length > most) value = value.Substring(0, most);
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            return Join(bytes, new byte[] { 0 });
        }

        private static byte[] Join(params byte[][] parts)
        {
            var result = new byte[parts.Sum(p => p.Length)];
            int at = 0;
            foreach (byte[] p in parts)
            {
                Buffer.BlockCopy(p, 0, result, at, p.Length);
                at += p.Length;
            }

            return result;
        }
    }
}
