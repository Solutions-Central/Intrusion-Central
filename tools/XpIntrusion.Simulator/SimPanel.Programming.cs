using System.Text;

namespace XpIntrusion.Simulator;

/// <summary>
/// The simulated panel's programming, held in memory and changeable over the automation connection the way
/// our driver writes it (src/XpIntrusion.Drivers.Bosch/Mode2Client.Programming.cs): names, users with their
/// passcodes, cards and fobs, user groups, authority levels, schedules, windows, holidays, output profiles
/// and custom functions. Refuses what a panel refuses: level 15, a duplicate passcode, card or fob, user 0's
/// authority, windows whose times are not in order.
/// </summary>
public sealed partial class SimPanel
{
    private sealed class SimUser
    {
        public string Name { get; set; } = string.Empty;
        public byte Group { get; set; }
        public byte[] Passcode { get; set; } = { 0xFF, 0xFF, 0xFF, 0xFF };
        public byte[] Levels { get; set; } = new byte[AreaCapacity];
        public byte Language { get; set; }
        public byte Supervision { get; set; }
        public uint Rfid { get; set; } = 0xFFFFFFFF;
        public byte CardType { get; set; }
        public byte[] CardData { get; set; } = { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };
        public byte Remote { get; set; }
    }

    private Dictionary<int, string>? _areaNames, _pointNames, _doorNames, _outputNames;
    private SortedDictionary<int, SimUser>? _users;
    private readonly Dictionary<int, string> _groupNames = new();
    private readonly Dictionary<int, string> _levelNames = new();
    private readonly Dictionary<int, byte[]> _levelMaps = new();
    private readonly Dictionary<int, byte[]> _skeds = new();
    private readonly Dictionary<int, byte[]> _groupWindows = new();
    private readonly Dictionary<int, byte[]> _openClose = new();
    private readonly Dictionary<int, byte[]> _holidays = new();
    private readonly Dictionary<int, string> _profileNames = new();
    private readonly Dictionary<int, byte> _outputProfiles = new();
    private readonly Dictionary<int, string> _functionNames = new();

    private const int Skeds = 80, Windows = 32, HolidayLists = 8, OutputProfiles = 63, Groups = 32;

    /// <summary>For tests: the passcode a user holds now, as digits ("" for none).</summary>
    public string PasscodeOf(int user)
    {
        lock (_gate)
        {
            Programming();
            if (!_users!.TryGetValue(user, out SimUser? u)) return string.Empty;
            var digits = new StringBuilder();
            foreach (byte b in u.Passcode)
            {
                foreach (int nibble in new[] { b >> 4, b & 0x0F })
                {
                    if (nibble > 9) return digits.ToString();
                    digits.Append((char)('0' + nibble));
                }
            }

            return digits.ToString();
        }
    }

    /// <summary>For tests: whether the panel has a user with this number.</summary>
    public bool HasUser(int user)
    {
        lock (_gate)
        {
            Programming();
            return _users!.ContainsKey(user);
        }
    }

    /// <summary>For tests: a user's authority level in an area (0 for none).</summary>
    public int LevelOf(int user, int area)
    {
        lock (_gate)
        {
            Programming();
            return _users!.TryGetValue(user, out SimUser? u) && area >= 1 && area <= AreaCapacity ? u.Levels[area - 1] : 0;
        }
    }

    /// <summary>For tests: changes a user's authority level in an area, as someone at a keypad would.</summary>
    public void SetLevelAtKeypad(int user, int area, int level)
    {
        lock (_gate)
        {
            Programming();
            if (_users!.TryGetValue(user, out SimUser? u) && area >= 1 && area <= AreaCapacity) u.Levels[area - 1] = (byte)level;
        }
    }

    /// <summary>Set up once, the first time any of it is asked for, from the same made-up names as before.</summary>
    private void Programming()
    {
        if (_users != null) return;
        _areaNames = _areas.Keys.ToDictionary(a => a, SimLayout.AreaName);
        _pointNames = _points.Keys.ToDictionary(p => p, SimLayout.PointName);
        _doorNames = _doors.Keys.ToDictionary(d => d, SimLayout.DoorName);
        _outputNames = _outputs.Keys.ToDictionary(o => o, SimLayout.OutputName);
        _users = new SortedDictionary<int, SimUser>();
        for (int n = 0; n <= _layout.Users; n++)
        {
            var user = new SimUser { Name = SimLayout.UserName(n), Group = (byte)(n == 0 ? 0 : (n - 1) % 4 + 1), Passcode = Pack((1000 + n * 7).ToString()) };
            for (int area = 1; area <= AreaCapacity; area++) user.Levels[area - 1] = n == 0 ? (byte)15 : _areas.ContainsKey(area) ? (byte)((n + area) % 3 + 1) : (byte)0;
            _users[n] = user;
        }

        for (int g = 1; g <= Groups; g++) _groupNames[g] = g <= 4 ? "Group Name " + g : string.Empty;
        for (int l = 1; l <= 15; l++)
        {
            _levelNames[l] = l == 15 ? string.Empty : "Level Name " + l;
            byte[] map = AuthorityMap((byte)l);
            map[2] |= 0x10;
            map[3] |= 0x80;
            _levelMaps[l] = map;
        }

        for (int s = 1; s <= Skeds; s++) _skeds[s] = Sked((byte)s);
        for (int w = 1; w <= Windows; w++)
        {
            _groupWindows[w] = new byte[] { (byte)Math.Min(w, Groups), 0, 0, 0, 0, 0, 0, 0 };
            _openClose[w] = new byte[18];
        }

        for (int h = 1; h <= HolidayLists; h++) _holidays[h] = new byte[46];
        for (int p = 1; p <= OutputProfiles; p++) _profileNames[p] = p <= 3 ? "Output Profile " + p : string.Empty;
        foreach (int o in _outputs.Keys) _outputProfiles[o] = 0;
        for (int f = 128; f <= 159; f++) _functionNames[f] = string.Empty;
    }

    /// <summary>The answer to a programming command, or null when the command is not one of them.</summary>
    private byte[]? HandleProgramming(byte command, byte[] d)
    {
        switch (command)
        {
            case 0x29: Programming(); return Data(Names(d, _areaNames!.Keys, n => _areaNames[n]));
            case 0x3C: Programming(); return Data(Names(d, _pointNames!.Keys, n => _pointNames[n]));
            case 0x33: Programming(); return Data(Names(d, _outputNames!.Keys, n => _outputNames[n]));
            case 0x2E: Programming(); return d.Length > 0 && _doorNames!.TryGetValue(d[0], out string? door) ? Data(Text(door)) : Nak(0x05);
            case 0x2A: Programming(); return SetName(_areaNames!, d.Length >= 3 ? Frame16(d, 0) : -1, d, 3, 32);
            case 0x3D: Programming(); return SetName(_pointNames!, d.Length >= 3 ? Frame16(d, 0) : -1, d, 3, 32);
            case 0x2F: Programming(); return SetName(_doorNames!, d.Length >= 2 ? d[0] : -1, d, 2, 32);
            case 0x34:
                Programming();
                return d.Length >= 1 && d[0] == 0 ? SetName(_outputNames!, d.Length >= 4 ? Frame16(d, 1) : -1, d, 4, 32) : SetName(_outputNames!, d.Length >= 2 ? d[0] : -1, d, 2, 32);
            case 0x40: Programming(); return d.Length >= 2 ? UserReply(Frame16(d, 0)) : Nak(0x02);
            case 0x41:
            case 0x43: Programming(); return WriteUser(command == 0x41, d);
            case 0x42:
                Programming();
                if (d.Length < 2) return Nak(0x02);
                int gone = Frame16(d, 0);
                return gone != 0 && _users!.Remove(gone) ? Ack() : Nak(0x05);
            case 0xC9: Programming(); return d.Length >= 3 ? Data(UserNamesFrom(Frame16(d, 1))) : Nak(0x02);
            case 0x60: Programming(); return d.Length >= 3 ? UserInfo(Frame16(d, 1)) : Nak(0x02);
            case 0x61: Programming(); return SetUserInfo(d);
            case 0x44: Programming(); return d.Length >= 1 && _levelMaps.TryGetValue(d[0], out byte[]? map) ? Data(map.ToArray()) : Nak(0x05);
            case 0xCD:
                Programming();
                if (d.Length < 16 || d[0] != 0x01) return Nak(0x02);
                if (d[1] < 1 || d[1] > 14) return Nak(0x05);
                byte[] next = d.Skip(2).Take(14).ToArray();
                next[2] |= 0x10;
                next[3] |= 0x80;
                _levelMaps[d[1]] = next;
                return Ack();
            case 0x8A: Programming(); return d.Length >= 3 && _levelNames.TryGetValue(Frame16(d, 1), out string? level) ? Data(Concat(new[] { d[1], d[2] }, Text(level))) : Nak(0x05);
            case 0x8B: Programming(); return d.Length >= 4 && Frame16(d, 1) is >= 1 and <= 14 ? Put(_levelNames, Frame16(d, 1), ReadText(d, 4, 32)) : Nak(0x05);
            case 0x5C: Programming(); return d.Length >= 1 && _skeds.TryGetValue(d[0], out byte[]? sked) ? Data(sked.ToArray()) : Nak(0x05);
            case 0x5D: Programming(); return SetSked(d);
            case 0xD7: Programming(); return d.Length >= 2 && _groupNames.TryGetValue(d[1], out string? group) ? Data(Text(group)) : Nak(0x05);
            case 0xD6: Programming(); return d.Length >= 3 && _groupNames.ContainsKey(d[1]) ? Put(_groupNames, d[1], ReadText(d, 3, 32)) : Nak(0x05);
            case 0xD1: Programming(); return d.Length >= 2 && _groupWindows.TryGetValue(d[1], out byte[]? gw) ? Data(new[] { (byte)(gw[2] + gw[3] + gw[4] + gw[5] > 0 ? 1 : 0), d[1], gw[0], gw[1], gw[2], gw[3], gw[4], gw[5], gw[6] }) : Nak(0x05);
            case 0xD0: Programming(); return SetGroupWindow(d);
            case 0xD3: Programming(); return d.Length >= 2 && _openClose.TryGetValue(d[1], out byte[]? oc) ? Data(Concat(new[] { (byte)(oc.Skip(2).Take(12).Any(b => b != 0) ? 1 : 0) }, oc.Take(14).Concat(oc.Skip(14).Take(4)).ToArray())) : Nak(0x05);
            case 0xD2: Programming(); return SetOpenClose(d);
            case 0xD5: Programming(); return d.Length >= 2 && _holidays.TryGetValue(d[1], out byte[]? days) ? Data(days.ToArray()) : Nak(0x05);
            case 0xD4:
                Programming();
                if (d.Length < 48) return Nak(0x02);
                if (!_holidays.ContainsKey(d[1])) return Nak(0x05);
                _holidays[d[1]] = d.Skip(2).Take(46).ToArray();
                return Ack();
            case 0x86: Programming(); return d.Length >= 2 && _profileNames.TryGetValue(d[1], out string? profile) ? Data(Text(profile)) : Nak(0x05);
            case 0x87: Programming(); return d.Length >= 3 && d[0] == 0x01 && _profileNames.ContainsKey(d[1]) ? Put(_profileNames, d[1], ReadText(d, 3, 32)) : Nak(0x05);
            case 0x88: Programming(); return d.Length >= 3 && _outputProfiles.TryGetValue(Frame16(d, 1), out byte number) ? Data(new[] { number }) : Nak(0x05);
            case 0x89:
                Programming();
                if (d.Length < 4 || !_outputProfiles.ContainsKey(Frame16(d, 1))) return Nak(0x05);
                if (d[3] > OutputProfiles) return Nak(0x05);
                _outputProfiles[Frame16(d, 1)] = d[3];
                return Ack();
            case 0x6D: Programming(); return d.Length >= 2 && _functionNames.TryGetValue(d[1], out string? function) ? Data(Text(function)) : Nak(0x05);
            case 0x6C: Programming(); return d.Length >= 3 && _functionNames.ContainsKey(d[1]) ? Put(_functionNames, d[1], ReadText(d, 3, 18)) : Nak(0x05);
            default:
                return null;
        }
    }

    private byte[] SetName(Dictionary<int, string> names, int number, byte[] d, int textAt, int most)
    {
        if (number < 0 || !names.ContainsKey(number)) return Nak(0x05);
        names[number] = ReadText(d, textAt, most);
        return Ack();
    }

    private static byte[] Put(Dictionary<int, string> names, int number, string text)
    {
        names[number] = text;
        return Ack();
    }

    private static string ReadText(byte[] d, int at, int most)
    {
        if (at >= d.Length) return string.Empty;
        int end = Array.IndexOf(d, (byte)0, at);
        string text = Encoding.UTF8.GetString(d, at, (end < 0 ? d.Length : end) - at);
        return text.Length > most ? text.Substring(0, most) : text;
    }

    private byte[] UserReply(int number)
    {
        if (!_users!.TryGetValue(number, out SimUser? u)) return Nak(0x05);
        var bytes = new List<byte> { (byte)(number >> 8), (byte)number, u.Group };
        bytes.AddRange(u.Passcode);
        bytes.AddRange(Encoding.UTF8.GetBytes(u.Name));
        bytes.Add(0);
        bytes.AddRange(u.Levels);
        return Data(bytes.ToArray());
    }

    private byte[] WriteUser(bool add, byte[] d)
    {
        if (d.Length < 8) return Nak(0x02);
        int number = Frame16(d, 0);
        if (number > 1999) return Nak(0x05);
        bool exists = _users!.TryGetValue(number, out SimUser? user);
        if (add == exists) return Nak(0x05);

        byte[] passcode = d.Skip(3).Take(4).ToArray();
        int end = Array.IndexOf(d, (byte)0, 7);
        if (end < 0) return Nak(0x02);
        byte[] levels = d.Skip(end + 1).ToArray();
        if (number == 0 && levels.Length > 0) return Nak(0x05);
        if (levels.Any(l => l == 15) && number != 0) return Nak(0x05);

        // Two users may not share a passcode.
        bool hasPasscode = passcode.Any(b => b != 0xFF);
        if (hasPasscode && _users.Any(u => u.Key != number && u.Value.Passcode.SequenceEqual(passcode))) return Nak(0x50);

        user ??= new SimUser();
        user.Group = d[2];
        user.Passcode = passcode;
        user.Name = Encoding.UTF8.GetString(d, 7, end - 7);
        for (int i = 0; i < levels.Length && i < AreaCapacity; i++) user.Levels[i] = levels[i];
        if (add) for (int i = levels.Length; i < AreaCapacity; i++) user.Levels[i] = 0;
        _users[number] = user;
        return Ack();
    }

    private byte[] UserNamesFrom(int from)
    {
        var bytes = new List<byte> { 0, 0 };
        int count = 0;
        foreach (KeyValuePair<int, SimUser> user in _users!.Where(u => from == 0 ? true : u.Key > from))
        {
            byte[] name = Encoding.UTF8.GetBytes(user.Value.Name);
            if (bytes.Count + 3 + name.Length > 1400) break;
            bytes.Add((byte)(user.Key >> 8));
            bytes.Add((byte)user.Key);
            bytes.AddRange(name);
            bytes.Add(0);
            count++;
        }

        bytes[0] = (byte)(count >> 8);
        bytes[1] = (byte)count;
        return bytes.ToArray();
    }

    private byte[] UserInfo(int number)
    {
        if (!_users!.TryGetValue(number, out SimUser? u)) return Nak(0x05);
        uint r = u.Rfid;
        return Data(new byte[] { (byte)(number >> 8), (byte)number, u.Language, u.Supervision, (byte)(r >> 24), (byte)(r >> 16), (byte)(r >> 8), (byte)r, u.CardType }
            .Concat(u.CardData).Concat(new[] { u.Remote }).ToArray());
    }

    private byte[] SetUserInfo(byte[] d)
    {
        if (d.Length < 16 || d[0] != 0x01) return Nak(0x02);
        int number = Frame16(d, 1);
        if (!_users!.TryGetValue(number, out SimUser? u)) return Nak(0x05);
        uint rfid = ((uint)d[5] << 24) | ((uint)d[6] << 16) | ((uint)d[7] << 8) | d[8];
        byte cardType = d[9];
        byte[] card = d.Skip(10).Take(5).ToArray();
        if (cardType != u.CardType) return Nak(0x05);
        bool hasCard = card.Any(b => b != 0xFF);
        if (hasCard && _users.Any(x => x.Key != number && x.Value.CardData.SequenceEqual(card))) return Nak(0xE4);
        bool hasFob = rfid != 0 && rfid != 0xFFFFFFFF;
        if (hasFob && _users.Any(x => x.Key != number && x.Value.Rfid == rfid)) return Nak(0xE3);
        u.Language = d[3];
        u.Supervision = d[4];
        u.Rfid = rfid;
        u.CardData = card;
        u.Remote = d[15];
        return Ack();
    }

    private byte[] SetSked(byte[] d)
    {
        if (d.Length < 9) return Nak(0x02);
        if (!_skeds.ContainsKey(d[0])) return Nak(0x05);
        if (d[1] > 1) return Nak(0xE8);
        bool date = d[4] != 0 || d[5] != 0;
        if (date && (d[4] < 1 || d[4] > 12)) return Nak(0xE9);
        if (date && (d[5] < 1 || d[5] > DateTime.DaysInMonth(2024, d[4]))) return Nak(0xEA);
        if (d[6] > 23) return Nak(0xEB);
        if (d[7] > 59) return Nak(0xEC);
        _skeds[d[0]] = new[] { d[1], d[2], d[3], d[4], d[5], d[6], d[7], d[8] };
        return Ack();
    }

    private byte[] SetGroupWindow(byte[] d)
    {
        // Format, window, group, days, start hour and minute, end hour and minute, holiday lists.
        if (d.Length < 9 || d[0] != 0x01) return Nak(0x02);
        if (!_groupWindows.ContainsKey(d[1]) || d[2] < 1 || d[2] > Groups) return Nak(0x05);
        int start = d[4] * 60 + d[5], end = d[6] * 60 + d[7];
        if (d[4] > 23 || d[6] > 23) return Nak(0xEB);
        if (d[5] > 59 || d[7] > 59) return Nak(0xEC);
        if (start == end && start != 0) return Nak(0xE8);
        if ((d[3] & 0x80) != 0 && d[8] == 0) return Nak(0xEA);
        _groupWindows[d[1]] = new[] { d[2], d[3], d[4], d[5], d[6], d[7], d[8], (byte)0 };
        return Ack();
    }

    private byte[] SetOpenClose(byte[] d)
    {
        // Format, window, days, holiday lists, six times, area mask.
        if (d.Length < 16 || d[0] != 0x01) return Nak(0x02);
        if (!_openClose.ContainsKey(d[1])) return Nak(0x05);
        var minutes = new List<int>();
        for (int i = 0; i < 6; i++)
        {
            if (d[4 + i * 2] > 23) return Nak(0xEB);
            if (d[5 + i * 2] > 59) return Nak(0xEC);
            minutes.Add(d[4 + i * 2] * 60 + d[5 + i * 2]);
        }

        // Each half (open, close) runs early to late, or is all zero for off.
        foreach (int half in new[] { 0, 3 })
        {
            var t = minutes.Skip(half).Take(3).ToList();
            if (t.All(m => m == 0)) continue;
            if (!(t[0] <= t[1] && t[1] < t[2])) return Nak(0x05);
        }

        if ((d[2] & 0x80) != 0 && d[3] == 0) return Nak(0xEA);
        byte[] areas = d.Skip(16).Take(4).ToArray();
        _openClose[d[1]] = new[] { d[2], d[3] }.Concat(d.Skip(4).Take(12)).Concat(areas.Concat(new byte[4]).Take(4)).ToArray();
        return Ack();
    }

    private static byte[] Pack(string digits)
    {
        var packed = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF };
        for (int i = 0; i < digits.Length && i < 8; i++)
        {
            int value = digits[i] - '0';
            packed[i / 2] = i % 2 == 0 ? (byte)((value << 4) | 0x0F) : (byte)((packed[i / 2] & 0xF0) | value);
        }

        return packed;
    }
}
