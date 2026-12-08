using System.Text;
using XpIntrusion.Drivers.Bosch;

namespace XpIntrusion.Simulator;

/// <summary>
/// One simulated Bosch B/G panel: its areas, points, doors, outputs, keypads and users, how each stands,
/// its own log, and the answer to every Mode 2 command our driver sends. Answers are built the way our
/// driver reads them (src/XpIntrusion.Drivers.Bosch), which is what this is for; it does not try to be a
/// full panel. Thread safe: one lock around everything.
/// </summary>
public sealed partial class SimPanel
{
    public const int AutomationUser = 5003;
    private const int AreaCapacity = 32;
    private const int PointCapacity = 599;
    private const byte TypeB9512G = 0xA7;

    // Area status codes as the panel reports them.
    public const byte Disarmed = 0x04, AllOn = 0x01, PartOnDelay = 0x03, PartOnInstant = 0x02, AllOnInstant = 0x09, AllOnExit = 0x07, PartOnExit = 0x08;

    // Log event numbers our driver names changes by (BoschPanelSession).
    private const int LogOpening = 61, LogClosing = 67, LogBypass = 9, LogAccessGranted = 2, LogDoorCycled = 131, LogDoorUnlocked = 134, LogDoorSecured = 137, LogDoorLocked = 157;

    private readonly object _gate = new object();
    private readonly SimLayout _layout;
    private readonly Dictionary<int, Area> _areas = new();
    private readonly SortedDictionary<int, Point> _points = new();
    private readonly SortedDictionary<int, Door> _doors = new();
    private readonly SortedDictionary<int, bool> _outputs = new();
    private readonly SortedDictionary<int, Module> _keypads = new();
    private readonly SortedDictionary<int, Module> _doorControllers = new();
    private readonly List<LogLine> _log = new();
    private long _logNext = 1000;
    private int _systemStatus;
    private int _signedIn;

    private sealed class Area
    {
        public required int Number { get; init; }
        public byte Code { get; set; } = Disarmed;
        public int Version { get; set; }
    }

    private sealed class Point
    {
        public required int Number { get; init; }
        public required int Area { get; init; }
        public byte Electrical { get; set; } = 3;
        public bool Alarm { get; set; }
        public bool Trouble { get; set; }
        public bool Bypassed { get; set; }
        public bool ForceBypassed { get; set; }
        public bool Bypassable { get; init; } = true;
        public byte Profile { get; init; }

        public bool Faulted => Electrical == 1 || Electrical == 2;

        public byte Condition => (byte)((Alarm ? 0x40 : 0) | (Trouble ? 0x10 : 0) | (Bypassed ? 0x01 : 0));
    }

    private sealed class Door
    {
        public required int Number { get; init; }
        public byte Flags { get; set; }

        /// <summary>The door's own point, which the panel's log names door events by.</summary>
        public int Point { get; init; }
    }

    private sealed class Module
    {
        public bool Answering { get; set; } = true;
        public bool Tampered { get; set; }
        public bool Trouble { get; set; }
        public int Millivolts { get; set; } = 13600;
    }

    private sealed record LogLine(long Number, int Event, int Area, int Item, int User, DateTime At);

    public SimPanel(int index, SimLayout layout)
    {
        Index = index;
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        for (int a = 1; a <= Math.Min(layout.Areas, AreaCapacity); a++) _areas[a] = new Area { Number = a };
        for (int p = 1; p <= Math.Min(layout.Points, PointCapacity); p++)
        {
            _points[p] = new Point { Number = p, Area = layout.AreaOf(p), Bypassable = p % 25 != 0, Profile = (byte)(p % 7 + 1) };
        }

        for (int d = 1; d <= layout.Doors; d++)
        {
            _doors[d] = new Door { Number = d, Point = Math.Min(PointCapacity, layout.Points + d) };
            _doorControllers[d] = new Module();
        }

        for (int o = 1; o <= layout.Outputs; o++) _outputs[o] = false;
        for (int k = 1; k <= layout.Keypads; k++) _keypads[k] = new Module();
    }

    /// <summary>The panel's number in the farm, from 1. Only for the console and counters.</summary>
    public int Index { get; }

    public SimLayout Layout => _layout;

    /// <summary>Change messages for subscribed connections: each one is the list of status items, at most one packet long.</summary>
    public event Action<IReadOnlyList<byte[]>>? Pushed;

    public int SignedInCount
    {
        get
        {
            lock (_gate) return _signedIn;
        }
    }

    public IReadOnlyList<int> AreaNumbers
    {
        get
        {
            lock (_gate) return _areas.Keys.OrderBy(a => a).ToList();
        }
    }

    public IReadOnlyList<int> PointNumbers
    {
        get
        {
            lock (_gate) return _points.Keys.ToList();
        }
    }

    public IReadOnlyList<int> PointsIn(int area)
    {
        lock (_gate) return _points.Values.Where(p => p.Area == area).Select(p => p.Number).ToList();
    }

    public byte AreaCode(int area)
    {
        lock (_gate) return _areas.TryGetValue(area, out Area? a) ? a.Code : (byte)0;
    }

    public bool IsArmed(int area) => AreaCode(area) is AllOn or AllOnInstant or PartOnDelay or PartOnInstant or AllOnExit or PartOnExit;

    public bool PointFaulted(int point)
    {
        lock (_gate) return _points.TryGetValue(point, out Point? p) && p.Faulted;
    }

    public bool PointInAlarm(int point)
    {
        lock (_gate) return _points.TryGetValue(point, out Point? p) && p.Alarm;
    }

    public bool PointBypassed(int point)
    {
        lock (_gate) return _points.TryGetValue(point, out Point? p) && p.Bypassed;
    }

    public byte DoorFlags(int door)
    {
        lock (_gate) return _doors.TryGetValue(door, out Door? d) ? d.Flags : (byte)0;
    }

    // ---- Sessions ----------------------------------------------------------------------------------

    /// <summary>A connection that signed in. Returns the sign-in answer byte: 1 signed in, 2 all connections in use, 0 wrong passcode.</summary>
    internal byte SignIn(string passcode)
    {
        lock (_gate)
        {
            if (!string.Equals(passcode, _layout.Passcode, StringComparison.Ordinal)) return 0x00;
            if (_signedIn >= _layout.MaxAutomationConnections) return 0x02;
            _signedIn++;
            return 0x01;
        }
    }

    internal void SignedOut()
    {
        lock (_gate)
        {
            if (_signedIn > 0) _signedIn--;
        }
    }

    // ---- What happens on the panel (the change generator and the console call these) ---------------

    /// <summary>A point's circuit opens (door or window open, motion seen). In an armed area that is an alarm.</summary>
    public void Fault(int point)
    {
        Change(() =>
        {
            if (!_points.TryGetValue(point, out Point? p) || p.Faulted) return null;
            p.Electrical = 2;
            Area area = _areas[p.Area];
            bool armed = area.Code is AllOn or AllOnInstant or PartOnDelay or PartOnInstant;
            if (armed && !p.Bypassed) p.Alarm = true;
            return Points(new[] { p });
        });
    }

    /// <summary>A point's circuit is back to normal. An alarm flag stays: the panel keeps it until disarmed and re-armed, or cleared.</summary>
    public void Restore(int point)
    {
        Change(() =>
        {
            if (!_points.TryGetValue(point, out Point? p) || p.Electrical == 3) return null;
            p.Electrical = 3;
            return Points(new[] { p });
        });
    }

    /// <summary>Forces an alarm on a point, arming its area first if it is not armed.</summary>
    public void Alarm(int point)
    {
        Change(() =>
        {
            if (!_points.TryGetValue(point, out Point? p)) return null;
            Area area = _areas[p.Area];
            var items = new List<byte[]>();
            if (area.Code == Disarmed)
            {
                area.Code = AllOn;
                items.AddRange(Areas(new[] { area }));
            }

            p.Electrical = 2;
            p.Alarm = true;
            items.AddRange(Points(new[] { p }));
            return items;
        });
    }

    public void PointTrouble(int point, bool on)
    {
        Change(() =>
        {
            if (!_points.TryGetValue(point, out Point? p) || p.Trouble == on) return null;
            p.Trouble = on;
            return Points(new[] { p });
        });
    }

    /// <summary>Arms or disarms an area as a keypad user would. Returns false when the panel would not arm.</summary>
    public bool KeypadArm(int area, byte code, int user)
    {
        bool done = false;
        Change(() =>
        {
            var result = ArmLocked(new[] { area }, code, false, user, out byte nak);
            done = nak == 0;
            return result;
        });
        return done;
    }

    /// <summary>A card at a door: access granted and the door cycles.</summary>
    public void CardAtDoor(int door, int user)
    {
        Change(() =>
        {
            if (!_doors.TryGetValue(door, out Door? d)) return null;
            Log(LogAccessGranted, 0, d.Point - 1, user);
            return DoorLocked(d, 0x01, user);
        });
    }

    public void KeypadAnswering(int address, bool answering)
    {
        lock (_gate)
        {
            if (_keypads.TryGetValue(address, out Module? m)) m.Answering = answering;
        }
    }

    public void KeypadTampered(int address, bool tampered)
    {
        lock (_gate)
        {
            if (_keypads.TryGetValue(address, out Module? m)) m.Tampered = tampered;
        }
    }

    /// <summary>Mains power failed (true) or came back. The panel reports it with its own status, which our driver reads with every full read.</summary>
    public void MainsFailed(bool failed)
    {
        lock (_gate) _systemStatus = failed ? _systemStatus | 0x0020 : _systemStatus & ~0x0020;
    }

    public void BatteryLow(bool low)
    {
        lock (_gate) _systemStatus = low ? _systemStatus | 0x0008 : _systemStatus & ~0x0008;
    }

    private void Change(Func<IReadOnlyList<byte[]>?> change)
    {
        IReadOnlyList<byte[]>? items;
        lock (_gate) items = change();
        if (items != null && items.Count > 0) Push(items);
    }

    // ---- Commands ----------------------------------------------------------------------------------

    /// <summary>
    /// Answers one command. The result is the reply packet as it follows the length: 0xFC ack, 0xFD nak
    /// with its code, or 0xFE and the data. Changes the command makes are pushed after the reply is built.
    /// </summary>
    internal byte[] Handle(SimSession session, byte command, byte[] d)
    {
        var pushes = new List<byte[]>();
        byte[] reply;
        lock (_gate)
        {
            reply = HandleLocked(session, command, d, pushes);
        }

        if (pushes.Count > 0) session.AfterReply(() => Push(pushes));
        return reply;
    }

    private byte[] HandleLocked(SimSession session, byte command, byte[] d, List<byte[]> pushes)
    {
        // Before sign-in only the identification and the sign-in itself are answered.
        if (!session.SignedIn && command != 0x01 && command != 0x06) return Nak(0x04);

        byte[]? programming = HandleProgramming(command, d);
        if (programming != null) return programming;

        switch (command)
        {
            case 0x01:
                // With 0x04: which protocol forms the connection takes. Bit 0x10: the longer commands.
                if (d.Length > 0 && d[0] == 0x04) return Data(new byte[] { 0x10 });
                return Data(Identify());
            case 0x05:
                session.SignOut();
                return Ack();
            case 0x06:
                return Data(new[] { session.SignIn(PasscodeOf(d)) });
            case 0x1F:
                return Data(new byte[] { 0, 0, AreaCapacity, PointCapacity >> 8, PointCapacity & 0xFF, 0x02, 0x57, 0x07, 0xD0, 32, 32 });
            case 0x20:
                return Data(new byte[] { 3, 0, 15, TypeB9512G, 0, (byte)(_systemStatus >> 8), (byte)_systemStatus });
            case 0x24:
                return Data(Mask(_areas.Keys));
            case 0x26:
                return Data(Pairs(ReadNumbers(d, 0), area => _areas.TryGetValue(area, out Area? a) ? a.Code : (byte)0));
            case 0x27:
                return Arm(d, pushes);
            case 0x28:
                return Data(Mask(_areas.Values.Where(a => a.Code == Disarmed && !Ready(a.Number)).Select(a => a.Number)));
            case 0x2B:
                return Data(Mask(_doors.Keys));
            case 0x2C:
                return Data(d.Where(n => _doors.ContainsKey(n)).SelectMany(n => new[] { n, _doors[n].Flags }).ToArray());
            case 0x2D:
                return DoorCommand(d, pushes);
            case 0x30:
                return Data(Mask(_outputs.Keys));
            case 0x31:
                return Data(Mask(_outputs.Where(o => o.Value).Select(o => o.Key)));
            case 0x32:
                return SetOutput(d, pushes);
            case 0x36:
                return d.Length >= 2 ? Data(Mask(_points.Values.Where(p => p.Area == Frame16(d, 0)).Select(p => p.Number))) : Nak(0x02);
            case 0x38:
                return Data(ReadNumbers(d, 0).Where(_points.ContainsKey).SelectMany(n => new byte[] { (byte)(n >> 8), (byte)n, _points[n].Electrical }).ToArray());
            case 0x3A:
            case 0x3B:
                return Bypass(command == 0x3A, ReadNumbers(d, 0), pushes);
            case 0x4A:
                return Version(d);
            case 0x59:
                return d.Length >= 1 && d[0] == 0x02 ? Data(ExtendedPoints(ReadNumbers(d, 1))) : Nak(0x0E);
            case 0x5F:
                session.Subscribe(d.Length > 0 && d[0] == 0x03);
                session.AfterReply(() => session.Send(FullState(session.Extended)));
                return Ack();
            case 0x63:
                return d.Length >= 5 ? Data(LogPage(d)) : Nak(0x02);
            case 0x64:
                return Diagnostics(d);
            case 0x7E:
                return d.Length >= 1 && d[0] == 0x01 ? ClearAlarmMemory(ReadNumbers(d, 1), pushes) : Nak(0x05);
            case 0x18:
            case 0x19:
                return Ack();
            default:
                // A command this simulator does not know: what a panel says for one it does not support.
                return Nak(0x03);
        }
    }

    private static string PasscodeOf(byte[] d)
    {
        if (d.Length < 2) return string.Empty;
        int end = Array.IndexOf(d, (byte)0, 1);
        return Encoding.UTF8.GetString(d, 1, (end < 0 ? d.Length : end) - 1);
    }

    private byte[] Identify()
    {
        // Type, four bytes our driver does not read, protocol 5.239.0, four more, then the connection flags.
        var id = new byte[14];
        id[0] = TypeB9512G;
        id[5] = 5;
        id[6] = 239;
        if (_signedIn >= _layout.MaxAutomationConnections) id[13] |= 0x02;
        return id;
    }

    private bool Ready(int area) => _points.Values.Where(p => p.Area == area).All(p => !p.Faulted && !p.Bypassed);

    private byte[] Arm(byte[] d, List<byte[]> pushes)
    {
        if (d.Length < 2) return Nak(0x02);
        byte type = d[0];
        List<int> areas = Mode2Frame.MaskToNumbers(d.Skip(1).ToArray()).Where(_areas.ContainsKey).ToList();
        if (areas.Count == 0) return Nak(0x05);

        bool force = type >= 0x06 && type <= 0x09;
        byte code = type switch
        {
            0x01 => Disarmed,
            0x02 or 0x07 => AllOnInstant,
            0x03 or 0x06 => AllOnExit,
            0x04 or 0x09 => PartOnInstant,
            0x05 or 0x08 => PartOnExit,
            _ => 0,
        };
        if (code == 0) return Nak(0x05);

        pushes.AddRange(ArmLocked(areas, code, force, AutomationUser, out byte nak));
        return nak == 0 ? Ack() : Nak(nak);
    }

    /// <summary>Arms (exit delay, instant) or disarms areas. Without force, nothing is armed if any area is not ready.</summary>
    private List<byte[]> ArmLocked(IReadOnlyList<int> numbers, byte code, bool force, int user, out byte nak)
    {
        nak = 0;
        var areas = numbers.Where(_areas.ContainsKey).Select(n => _areas[n]).ToList();
        var items = new List<byte[]>();
        var changedPoints = new List<Point>();

        if (code != Disarmed && !force && areas.Any(a => a.Code == Disarmed && !Ready(a.Number)))
        {
            nak = 0x08;
            return items;
        }

        foreach (Area area in areas)
        {
            if (code == Disarmed)
            {
                if (area.Code == Disarmed) continue;
                area.Code = Disarmed;
                area.Version++;

                // A point the panel bypassed to arm returns to service at disarm.
                foreach (Point p in _points.Values.Where(p => p.Area == area.Number && p.ForceBypassed))
                {
                    p.ForceBypassed = false;
                    p.Bypassed = false;
                    changedPoints.Add(p);
                }

                Log(LogOpening, area.Number - 1, 0, user);
                continue;
            }

            if (area.Code != Disarmed) continue;
            if (force)
            {
                foreach (Point p in _points.Values.Where(p => p.Area == area.Number && p.Faulted && !p.Bypassed && p.Bypassable))
                {
                    p.Bypassed = true;
                    p.ForceBypassed = true;
                    changedPoints.Add(p);
                    Log(LogBypass, area.Number - 1, p.Number - 1, user);
                }
            }

            // Arming clears the panel's memory of the last alarm.
            foreach (Point p in _points.Values.Where(p => p.Area == area.Number && p.Alarm))
            {
                p.Alarm = false;
                changedPoints.Add(p);
            }

            area.Code = code;
            int version = ++area.Version;
            if (code == AllOnExit || code == PartOnExit)
            {
                // The panel writes who armed only when the exit delay ends (seen on a B9512G).
                byte armed = code == AllOnExit ? AllOn : PartOnDelay;
                int number = area.Number;
                _ = Task.Delay(_layout.ExitDelay).ContinueWith(_ => Change(() =>
                {
                    Area a = _areas[number];
                    if (a.Version != version) return null;
                    a.Code = armed;
                    Log(LogClosing, number - 1, 0, user);
                    return Areas(new[] { a });
                }), TaskScheduler.Default);
            }
            else
            {
                Log(LogClosing, area.Number - 1, 0, user);
            }
        }

        items.AddRange(Areas(areas));
        if (changedPoints.Count > 0) items.AddRange(Points(changedPoints.Distinct()));
        return items;
    }

    private byte[] Bypass(bool bypass, IReadOnlyList<int> numbers, List<byte[]> pushes)
    {
        var points = numbers.Where(_points.ContainsKey).Select(n => _points[n]).ToList();
        if (points.Count == 0) return Nak(0x05);
        if (bypass && points.Any(p => !p.Bypassable)) return Nak(0x05);

        foreach (Point p in points)
        {
            p.Bypassed = bypass;
            p.ForceBypassed = false;
            if (bypass) Log(LogBypass, p.Area - 1, p.Number - 1, AutomationUser);
        }

        pushes.AddRange(Points(points));
        return Ack();
    }

    private byte[] ClearAlarmMemory(IReadOnlyList<int> areas, List<byte[]> pushes)
    {
        var cleared = _points.Values.Where(p => p.Alarm && areas.Contains(p.Area) && _areas[p.Area].Code == Disarmed).ToList();
        foreach (Point p in cleared) p.Alarm = false;
        pushes.AddRange(Points(cleared));
        return Ack();
    }

    private byte[] SetOutput(byte[] d, List<byte[]> pushes)
    {
        if (d.Length < 3) return Nak(0x02);
        int output = Frame16(d, 0);
        if (!_outputs.ContainsKey(output)) return Nak(0x05);
        _outputs[output] = d[2] != 0;
        pushes.AddRange(Split(Mode2StatusType.Output, new[] { new byte[] { (byte)(output >> 8), (byte)output, d[2] != 0 ? (byte)1 : (byte)0 } }));
        return Ack();
    }

    private byte[] DoorCommand(byte[] d, List<byte[]> pushes)
    {
        if (d.Length < 2 || !_doors.TryGetValue(d[0], out Door? door) || d[1] < 1 || d[1] > 5) return Nak(0x05);
        pushes.AddRange(DoorLocked(door, d[1], AutomationUser));
        return Ack();
    }

    /// <summary>Works a door: 1 cycle, 2 unlock, 3 lock, 4 secure, 5 end secure. A cycle locks again by itself.</summary>
    private List<byte[]> DoorLocked(Door door, byte command, int user)
    {
        switch (command)
        {
            case 0x01:
                door.Flags = 0x82;
                Log(LogDoorCycled, 0, door.Point - 1, user);
                int number = door.Number;
                _ = Task.Delay(_layout.DoorCycleTime).ContinueWith(_ => Change(() =>
                {
                    Door again = _doors[number];
                    if (again.Flags != 0x82) return null;
                    again.Flags = 0x00;
                    return DoorItems(again);
                }), TaskScheduler.Default);
                break;
            case 0x02:
                door.Flags = 0x80;
                Log(LogDoorUnlocked, 0, door.Point - 1, user);
                break;
            case 0x03:
            case 0x05:
                door.Flags = 0x00;
                Log(LogDoorLocked, 0, door.Point - 1, user);
                break;
            case 0x04:
                door.Flags = 0x40;
                Log(LogDoorSecured, 0, door.Point - 1, user);
                break;
        }

        return DoorItems(door);
    }

    private List<byte[]> DoorItems(Door door) =>
        Split(Mode2StatusType.Door, new[] { new byte[] { (byte)(door.Number >> 8), (byte)door.Number, door.Flags } });

    private byte[] User(int number)
    {
        if (number < 0 || number > _layout.Users) return Nak(0x05);

        // Number, group, four bytes of passcode (made up: our driver wipes them unread), name, one level per area.
        var bytes = new List<byte> { (byte)(number >> 8), (byte)number, (byte)(number == 0 ? 0 : (number - 1) % 4 + 1), 0x11, 0x22, 0x33, 0x44 };
        bytes.AddRange(Encoding.UTF8.GetBytes(SimLayout.UserName(number)));
        bytes.Add(0);
        for (int area = 1; area <= AreaCapacity; area++)
        {
            bytes.Add(number == 0 ? (byte)15 : _areas.ContainsKey(area) ? (byte)((number + area) % 3 + 1) : (byte)0);
        }

        return Data(bytes.ToArray());
    }

    /// <summary>User names from a number on, for the longer command. A count first, then number and name pairs.</summary>
    private byte[] UserNames(int from)
    {
        var bytes = new List<byte> { 0, 0 };
        int count = 0;
        for (int user = from == 0 ? 0 : from + 1; user <= _layout.Users; user++)
        {
            byte[] name = Encoding.UTF8.GetBytes(SimLayout.UserName(user));
            if (bytes.Count + 3 + name.Length > 1400) break;
            bytes.Add((byte)(user >> 8));
            bytes.Add((byte)user);
            bytes.AddRange(name);
            bytes.Add(0);
            count++;
        }

        bytes[0] = (byte)(count >> 8);
        bytes[1] = (byte)count;
        return bytes.ToArray();
    }

    private static byte[] AuthorityMap(byte level)
    {
        // Fourteen bytes of permission bits. Level 1 may do everything; the others a little less each.
        var map = new byte[14];
        for (int i = 0; i < map.Length; i++) map[i] = level == 1 ? (byte)0xFF : (byte)(0xFF >> Math.Min(7, level / 2));
        return map;
    }

    private static byte[] Sked(byte number)
    {
        // Enabled, days (0x40 Sunday .. 0x01 Saturday), holidays, month, day, hour, minute, editable. The first four are set up.
        bool set = number <= 4;
        return new byte[] { set && number % 2 == 1 ? (byte)1 : (byte)0, set ? (byte)0x3E : (byte)0, 0, 0, 0, set ? (byte)(6 + number) : (byte)0, set ? (byte)30 : (byte)0, 1 };
    }

    private byte[] Version(byte[] d)
    {
        if (d.Length < 2) return Nak(0x02);
        byte type = d[0];
        int index = d[1];
        bool present = type == 0 || (type == 7 && _keypads.ContainsKey(index)) || (type == 8 && _doorControllers.ContainsKey(index));
        if (!present) return Nak(0x05);

        // Serial (6), then four versions of four bytes: hardware, bootloader, updater, application.
        var bytes = new byte[22];
        bytes[0] = 0x51;
        bytes[1] = (byte)Index;
        bytes[2] = type;
        bytes[3] = (byte)index;
        (byte major, byte minor, int build) = type == 0 ? ((byte)3, (byte)15, 24) : type == 7 ? ((byte)1, (byte)1, 22) : ((byte)1, (byte)6, 3);
        bytes[18] = major;
        bytes[19] = minor;
        bytes[20] = (byte)(build >> 8);
        bytes[21] = (byte)build;
        return Data(bytes);
    }

    private byte[] Diagnostics(byte[] d)
    {
        if (d.Length < 3) return Nak(0x02);
        byte type = d[1];
        var bytes = new List<byte>();
        for (int i = 2; i < d.Length; i++)
        {
            Module? module = type == 7 && _keypads.TryGetValue(d[i], out Module? k) ? k : type == 8 && _doorControllers.TryGetValue(d[i], out Module? c) ? c : null;
            var entry = new byte[14];
            if (module == null || !module.Answering)
            {
                // Nothing there, or no longer answering: reported as missing.
                entry[0] = 0x08;
            }
            else
            {
                entry[0] = (byte)(0x03 | (module.Tampered ? 0x10 : 0) | (module.Trouble ? 0x20 : 0));
                entry[1] = 0x05;
                entry[4] = (byte)(module.Millivolts >> 8);
                entry[5] = (byte)module.Millivolts;
            }

            bytes.AddRange(entry);
        }

        return Data(bytes.ToArray());
    }

    private byte[] ExtendedPoints(IReadOnlyList<int> numbers)
    {
        // Six bytes a point: number, circuit, area from zero with 0x80 when it cannot be bypassed, profile, condition.
        var bytes = new List<byte>();
        foreach (int n in numbers)
        {
            if (!_points.TryGetValue(n, out Point? p)) continue;
            bytes.Add((byte)(n >> 8));
            bytes.Add((byte)n);
            bytes.Add(p.Electrical);
            bytes.Add((byte)((p.Area - 1) | (p.Bypassable ? 0 : 0x80)));
            bytes.Add(p.Profile);
            bytes.Add(p.Condition);
        }

        return bytes.ToArray();
    }

    // ---- The panel's own log -----------------------------------------------------------------------

    private void Log(int @event, int areaFromZero, int itemFromZero, int user)
    {
        _log.Add(new LogLine(_logNext++, @event, areaFromZero, itemFromZero, user, DateTime.Now));
        if (_log.Count > 2000) _log.RemoveRange(0, _log.Count - 2000);
    }

    private byte[] LogPage(byte[] d)
    {
        // As many lines as fit in one reply (its length is one byte), however many were asked for.
        int most = Math.Clamp((int)d[0], 1, 7);
        long from = ((long)d[1] << 24) | ((long)d[2] << 16) | ((long)d[3] << 8) | d[4];
        var lines = _log.Where(l => l.Number >= from).Take(most).ToList();
        long first = lines.Count > 0 ? lines[0].Number : _logNext;

        var bytes = new List<byte> { (byte)lines.Count, (byte)(first >> 24), (byte)(first >> 16), (byte)(first >> 8), (byte)first };
        foreach (LogLine line in lines)
        {
            // Thirty-two bytes a line, as a B9512G gives them: event, area, two values, a third, the time, then padding.
            var entry = new byte[32];
            Put16(entry, 0, line.Event);
            Put16(entry, 2, line.Area);
            Put16(entry, 4, line.Item);
            Put16(entry, 6, line.User);
            uint t = (uint)((line.At.Year - 2010) << 26 | line.At.Month << 22 | line.At.Day << 17 | line.At.Hour << 12 | line.At.Minute << 6 | line.At.Second);
            entry[10] = (byte)(t >> 24);
            entry[11] = (byte)(t >> 16);
            entry[12] = (byte)(t >> 8);
            entry[13] = (byte)t;
            bytes.AddRange(entry);
        }

        return bytes.ToArray();
    }

    // ---- Change messages ---------------------------------------------------------------------------

    private void Push(IReadOnlyList<byte[]> messages) => Pushed?.Invoke(messages);

    /// <summary>Everything as it stands, as a panel announces it when asked to report changes.</summary>
    internal IReadOnlyList<byte[]> FullState(bool extended)
    {
        lock (_gate)
        {
            var messages = new List<byte[]>();
            messages.AddRange(Areas(_areas.Values.OrderBy(a => a.Number)));
            messages.AddRange(Split(Mode2StatusType.Point, _points.Values.Select(p => new byte[] { (byte)(p.Number >> 8), (byte)p.Number, p.Electrical })));
            if (extended) messages.AddRange(Points(_points.Values));
            return messages;
        }
    }

    private List<byte[]> Areas(IEnumerable<Area> areas) =>
        Split(Mode2StatusType.AreaOnOff, areas.Select(a => new byte[] { (byte)(a.Number >> 8), (byte)a.Number, a.Code }));

    private List<byte[]> Points(IEnumerable<Point> points) =>
        Split(Mode2StatusType.PointExtended, points.Select(p => new byte[]
        {
            (byte)(p.Number >> 8), (byte)p.Number, p.Electrical, (byte)(p.Area >> 8), (byte)p.Area, p.Bypassable ? (byte)0 : (byte)0x80, p.Profile, 0, 0, p.Condition,
        }));

    /// <summary>Puts entries of one kind into messages no longer than the panel sends: a kind and a count, then the entries.</summary>
    private static List<byte[]> Split(byte type, IEnumerable<byte[]> entries)
    {
        var messages = new List<byte[]>();
        var current = new List<byte[]>();
        int size = 2;
        foreach (byte[] entry in entries)
        {
            if (current.Count == 255 || size + entry.Length > Mode2Frame.MaxStatusLength)
            {
                messages.Add(Item(type, current));
                current = new List<byte[]>();
                size = 2;
            }

            current.Add(entry);
            size += entry.Length;
        }

        if (current.Count > 0) messages.Add(Item(type, current));
        return messages;
    }

    private static byte[] Item(byte type, List<byte[]> entries)
    {
        var bytes = new List<byte> { type, (byte)entries.Count };
        foreach (byte[] entry in entries) bytes.AddRange(entry);
        return bytes.ToArray();
    }

    // ---- Small helpers -----------------------------------------------------------------------------

    internal static byte[] Ack() => new byte[] { 0xFC, 0x00 };

    internal static byte[] Nak(byte code) => new byte[] { 0xFD, code };

    internal static byte[] Data(byte[] data) => Concat(new byte[] { 0xFE }, data);

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var result = new byte[a.Length + b.Length];
        Buffer.BlockCopy(a, 0, result, 0, a.Length);
        Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
        return result;
    }

    private static byte[] Text(string text) => Concat(Encoding.UTF8.GetBytes(text), new byte[] { 0 });

    private static int Frame16(byte[] d, int at) => (d[at] << 8) | d[at + 1];

    private static void Put16(byte[] d, int at, int value)
    {
        d[at] = (byte)(value >> 8);
        d[at + 1] = (byte)value;
    }

    private static List<int> ReadNumbers(byte[] d, int from)
    {
        var numbers = new List<int>();
        for (int i = from; i + 1 < d.Length; i += 2) numbers.Add(Frame16(d, i));
        return numbers;
    }

    private static byte[] Mask(IEnumerable<int> numbers)
    {
        var list = numbers.ToList();
        return list.Count == 0 ? Array.Empty<byte>() : Mode2Frame.NumbersToMask(list);
    }

    private static byte[] Pairs(IEnumerable<int> numbers, Func<int, byte> value) =>
        numbers.SelectMany(n => new[] { (byte)(n >> 8), (byte)n, value(n) }).ToArray();

    /// <summary>Names after the number asked from, as many as fit in one reply: number, name, a zero.</summary>
    private static byte[] Names(byte[] d, IEnumerable<int> numbers, Func<int, string> name)
    {
        int from = d.Length >= 2 ? Frame16(d, 0) : 0;
        var bytes = new List<byte>();
        foreach (int n in numbers.Where(n => n > from).OrderBy(n => n))
        {
            byte[] text = Encoding.UTF8.GetBytes(name(n));
            if (bytes.Count + 3 + text.Length > 230) break;
            bytes.Add((byte)(n >> 8));
            bytes.Add((byte)n);
            bytes.AddRange(text);
            bytes.Add(0);
        }

        return bytes.ToArray();
    }
}
