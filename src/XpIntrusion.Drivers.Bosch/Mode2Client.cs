using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Drivers.Bosch
{
    public sealed record PanelIdentity(byte TypeCode, string ModelName, PanelModel Model, Version IntegrationProtocol, bool AutomationConnectionsInUse);

    public sealed record PanelCapacities(int Areas, int Points, int Outputs, int Users, int Keypads, int Doors);

    public enum LoginResult
    {
        Authorized,
        WrongPasscode,
        AllConnectionsInUse,
    }

    /// <summary>What an area can be told to do. "Delay" gives time to leave; "Instant" does not.</summary>
    public enum ArmCommand
    {
        Disarm,
        AllOnDelay,
        AllOnInstant,
        PartOnDelay,
        PartOnInstant,
    }

    /// <summary>What the panel reports for one point.</summary>
    /// <param name="Electrical">The raw circuit state: 1 short, 2 open, 3 normal, 4 missing.</param>
    /// <param name="Bypassable">Whether the panel allows this point to be bypassed.</param>
    /// <param name="ProfileCode">The number of the point profile assigned in the panel's programming.</param>
    /// <param name="Condition">Alarm, trouble and bypass flags. Zero when the panel did not send them.</param>
    public sealed record PointReading(int Number, byte Electrical, int Area, bool Bypassable, byte ProfileCode, bool HasCondition, int Condition)
    {
        private const int AlarmFlags = 0x80 | 0x40 | 0x08;
        private const int TroubleFlags = 0x20 | 0x10;
        private const int ServiceBypass = 0x04;
        private const int BypassField = 0x03;

        public bool IsNormalCircuit => Electrical == 3;

        public bool IsMissing => Electrical == 4;

        public bool InAlarm => (Condition & AlarmFlags) != 0;

        /// <summary>
        /// A burglary alarm and nothing worse: the panel's plain alarm flag, without fire or gas. A panel
        /// keeps this flag after the area is disarmed, until the area is armed again: it is then the
        /// panel's memory of the alarm, not an alarm going on.
        /// </summary>
        public bool InBurglaryAlarmOnly => (Condition & 0x40) != 0 && (Condition & (0x80 | 0x08)) == 0;

        /// <summary>The same reading with the panel's memory of a burglary alarm left out.</summary>
        public PointReading WithoutAlarmMemory() => this with { Condition = Condition & ~0x40 };

        public bool InTrouble => (Condition & TroubleFlags) != 0;

        public bool Bypassed => (Condition & ServiceBypass) != 0 || (Condition & BypassField) != 0;
    }

    /// <summary>What a door can be told to do.</summary>
    public enum DoorCommand
    {
        /// <summary>Let one person through: unlock for the door's strike time, then lock again.</summary>
        Cycle = 0x01,

        /// <summary>Hold the door unlocked until told otherwise.</summary>
        Unlock = 0x02,

        /// <summary>End an unlock: back to locked.</summary>
        Lock = 0x03,

        /// <summary>Lock the door against everyone, cards included.</summary>
        Secure = 0x04,

        /// <summary>End a secure: back to locked, cards work again.</summary>
        Unsecure = 0x05,
    }

    /// <summary>What the panel reports for one door: a set of flags. None set means locked, which is a door at rest.</summary>
    public sealed record DoorReading(int Number, byte Flags)
    {
        public bool Unlocked => (Flags & 0x80) != 0;

        public bool Secured => (Flags & 0x40) != 0;

        public bool NotInstalled => (Flags & 0x08) != 0;

        /// <summary>The door's controller is not answering the panel, or is being set up or tested.</summary>
        public bool InTrouble => (Flags & (0x20 | 0x10 | 0x04)) != 0;

        public bool Cycling => (Flags & 0x02) != 0;
    }

    /// <summary>
    /// One of the panel's users, without the passcode. The panel sends the passcode along with the rest;
    /// it is wiped as the reply is read and is never kept, shown or written anywhere.
    /// </summary>
    /// <param name="Group">The user group, or 0 for none.</param>
    /// <param name="Levels">The authority level in each area, in area order starting at area 1. 0 means no authority there.</param>
    public sealed record UserReading(int Number, string Name, int Group, IReadOnlyList<byte> Levels)
    {
        /// <summary>The authority level by area number, leaving out the areas where the user has none.</summary>
        public IReadOnlyDictionary<int, int> Authority
        {
            get
            {
                var result = new Dictionary<int, int>();
                for (int i = 0; i < Levels.Count; i++)
                {
                    if (Levels[i] != 0 && Levels[i] != 0xFF) result[i + 1] = Levels[i];
                }

                return result;
            }
        }
    }

    /// <summary>When one of the panel's schedules runs. What it does when it runs is not something the panel tells.</summary>
    /// <param name="Days">Bits for the days of the week: 0x40 Sunday down to 0x01 Saturday. 0x80 means not on holidays.</param>
    /// <param name="Month">The month of a schedule that runs on one date, or 0 for one that runs by day of the week.</param>
    public sealed record SkedReading(int Number, bool Enabled, byte Days, byte Holidays, int Month, int Day, int Hour, int Minute, bool Editable)
    {
        /// <summary>False for a schedule nobody has set up: not enabled, and no day or date to run on.</summary>
        public bool IsSet => Enabled || (Days & 0x7F) != 0 || Month != 0 || Day != 0;
    }

    /// <summary>A module on the panel's device bus, as its diagnostics describe it.</summary>
    /// <param name="Type">7 keypad, 8 door controller, 1 eight-input module, 4 eight-output module, 3 power supply, 5 network module, 2 wireless receiver.</param>
    public sealed record ModuleReading(byte Type, int Index, byte Status1, byte Status2, int Millivolts)
    {
        public bool HasVoltage => (Status1 & 0x01) != 0;

        public bool Missing => (Status1 & 0x08) != 0;

        public bool Tampered => (Status1 & 0x10) != 0;

        public bool InTrouble => (Status1 & 0x20) != 0;

        /// <summary>Whether the module is wired to the panel's bus. One that is not is not there at all.</summary>
        public bool Connected => (Status2 & 0x01) != 0;
    }

    /// <summary>
    /// One line of the panel's own log. The panel writes one for everything that happens, and for what
    /// a person did it says which user: that is the only place the panel tells who.
    /// </summary>
    /// <param name="Number">The line's number in the log. They count up by one.</param>
    /// <param name="Event">What happened, as the panel's own number for it.</param>
    /// <param name="Area">The area it happened in, counted from 1. Zero when the panel gave none.</param>
    /// <param name="Item">Usually the point or door it is about.</param>
    /// <param name="User">Usually the user who did it. 5001 to 5004 stand for the clock, remote programming, an automation system and a keyswitch.</param>
    public sealed record LogReading(long Number, int Event, int Area, int Item, int User, int Other, DateTime? At)
    {
        public const int AutomationUser = 5003;
    }

    /// <summary>A stretch of the panel's log: the lines, and the number the next line will have.</summary>
    public sealed record LogPage(long Next, IReadOnlyList<LogReading> Lines);

    /// <summary>How the panel itself stands: its power, its battery, its phone line.</summary>
    /// <param name="Status">The panel's own bits for what is wrong with it right now.</param>
    public sealed record SystemReading(Version Firmware, byte Option, int Status)
    {
        public bool AcFailed => (Status & 0x0020) != 0;

        public bool BatteryMissing => (Status & 0x0010) != 0;

        public bool BatteryLow => (Status & 0x0008) != 0;

        public bool PhoneLineFailed => (Status & 0x0002) != 0;

        /// <summary>The panel's check of its own programming failed.</summary>
        public bool ProgrammingDamaged => (Status & 0x0004) != 0;
    }

    /// <summary>A module's hardware and firmware, or the panel's own.</summary>
    public sealed record ModuleVersion(byte Type, int Index, string Serial, Version Firmware);

    /// <summary>The panel commands this plugin uses, as plain method calls.</summary>
    public sealed partial class Mode2Client
    {
        private const int MaxPointsPerRequest = 30;
        private const int MaxAreasPerRequest = 30;
        private const int MaxPointsPerCommand = 99;

        private readonly IMode2Transport _transport;

        public Mode2Client(IMode2Transport transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        /// <summary>Asks the panel what it is. Allowed before signing in.</summary>
        public async Task<PanelIdentity> IdentifyAsync(CancellationToken ct)
        {
            byte[] d = await RequestAsync(0x01, Array.Empty<byte>(), ct).ConfigureAwait(false);
            if (d.Length < 14) throw new Mode2Exception("The panel's identification reply was too short.");

            var protocol = new Version(d[5], d[6], d[7] | (d[8] << 8));
            (string name, PanelModel model) = DescribeType(d[0]);
            return new PanelIdentity(d[0], name, model, protocol, (d[13] & 0x02) != 0);
        }

        public const int MinPasscodeLength = 6;
        public const int MaxPasscodeLength = 24;

        /// <summary>
        /// Whether a passcode has a length the panel can accept at all. Checking this first keeps an entry
        /// that cannot be right from being sent, where it would count as a failed sign-in.
        /// </summary>
        public static bool IsValidPasscode(string? passcode)
        {
            if (string.IsNullOrEmpty(passcode)) return false;
            int length = Encoding.UTF8.GetByteCount(passcode);
            return length >= MinPasscodeLength && length <= MaxPasscodeLength;
        }

        /// <summary>Signs in as the automation user.</summary>
        public async Task<LoginResult> SignInAsync(string passcode, CancellationToken ct)
        {
            if (passcode is null) throw new ArgumentNullException(nameof(passcode));
            if (!IsValidPasscode(passcode)) throw new ArgumentException("The automation passcode must be 6 to 24 characters.", nameof(passcode));
            byte[] text = Encoding.UTF8.GetBytes(passcode);

            // User type, the passcode, then a zero to end it. A full-length passcode fills the field and takes no zero.
            var data = new byte[1 + text.Length + (text.Length < MaxPasscodeLength ? 1 : 0)];
            data[0] = 0x01;
            Buffer.BlockCopy(text, 0, data, 1, text.Length);

            byte[] d;
            try
            {
                d = await RequestAsync(0x06, data, ct).ConfigureAwait(false);
            }
            finally
            {
                // Do not leave the passcode lying around in memory longer than needed.
                Array.Clear(data, 0, data.Length);
                Array.Clear(text, 0, text.Length);
            }

            if (d.Length == 0) throw new Mode2Exception("The panel's sign-in reply was empty.");
            return d[0] == 0x01 ? LoginResult.Authorized : (d[0] & 0x02) != 0 ? LoginResult.AllConnectionsInUse : LoginResult.WrongPasscode;
        }

        public async Task<PanelCapacities> GetCapacitiesAsync(CancellationToken ct)
        {
            byte[] d = await RequestAsync(0x1F, Array.Empty<byte>(), ct).ConfigureAwait(false);
            if (d.Length < 11) throw new Mode2Exception("The panel's capacities reply was too short.");
            return new PanelCapacities(Mode2Frame.ReadUInt16(d, 1), Mode2Frame.ReadUInt16(d, 3), Mode2Frame.ReadUInt16(d, 5), Mode2Frame.ReadUInt16(d, 7), d[9], d[10]);
        }

        public async Task<IReadOnlyList<int>> GetConfiguredAreasAsync(CancellationToken ct)
        {
            return Mode2Frame.MaskToNumbers(await RequestAsync(0x24, Array.Empty<byte>(), ct).ConfigureAwait(false));
        }

        /// <summary>
        /// The areas the panel says are not ready to arm, out of those the automation user may arm.
        /// Null when the panel will not say: it does not know the question, or the user may not ask it.
        /// </summary>
        public async Task<IReadOnlyList<int>?> GetAreasNotReadyAsync(CancellationToken ct)
        {
            try
            {
                return Mode2Frame.MaskToNumbers(await RequestAsync(0x28, Array.Empty<byte>(), ct).ConfigureAwait(false));
            }
            catch (Mode2RefusedException)
            {
                return null;
            }
        }

        /// <summary>The raw arming status code for each area asked about.</summary>
        public async Task<IReadOnlyDictionary<int, byte>> GetAreaStatusAsync(IReadOnlyList<int> areas, CancellationToken ct)
        {
            var result = new Dictionary<int, byte>();
            foreach (var batch in Batches(areas, MaxAreasPerRequest))
            {
                byte[] d = await RequestAsync(0x26, Mode2Frame.UInt16List(batch), ct).ConfigureAwait(false);
                for (int i = 0; i + 2 < d.Length; i += 3) result[Mode2Frame.ReadUInt16(d, i)] = d[i + 2];
            }

            return result;
        }

        public Task<IReadOnlyDictionary<int, string>> GetAreaNamesAsync(CancellationToken ct) => GetNamesAsync(0x29, ct);

        public Task<IReadOnlyDictionary<int, string>> GetPointNamesAsync(CancellationToken ct) => GetNamesAsync(0x3C, ct);

        public async Task<IReadOnlyList<int>> GetPointsInAreaAsync(int area, CancellationToken ct)
        {
            return Mode2Frame.MaskToNumbers(await RequestAsync(0x36, Mode2Frame.UInt16List(new[] { area }), ct).ConfigureAwait(false));
        }

        /// <summary>
        /// Reads each point's circuit state and its alarm, trouble and bypass flags. Panels that do not
        /// support the fuller command return the circuit state only.
        /// </summary>
        public async Task<IReadOnlyList<PointReading>> GetPointReadingsAsync(IReadOnlyList<int> points, CancellationToken ct)
        {
            var result = new List<PointReading>();
            foreach (var batch in Batches(points, MaxPointsPerRequest))
            {
                byte[] d;
                bool extended = true;
                try
                {
                    var request = new List<byte> { 0x02 };
                    request.AddRange(Mode2Frame.UInt16List(batch));
                    d = await RequestAsync(0x59, request.ToArray(), ct).ConfigureAwait(false);
                }
                catch (Mode2RefusedException ex) when (ex.IsUnsupported)
                {
                    extended = false;
                    d = await RequestAsync(0x38, Mode2Frame.UInt16List(batch), ct).ConfigureAwait(false);
                }

                result.AddRange(extended ? ParseExtendedReadings(d, batch) : ParseBasicReadings(d));
            }

            return result;
        }

        /// <summary>
        /// Asks the panel to announce area, point, output and door changes by itself, so they need not be polled for.
        /// Returns false when the panel will not, in which case the caller keeps polling.
        /// A panel that agrees answers by announcing its whole current state straight away
        /// (seen on a B9512G: every area and every point, in one message).
        /// </summary>
        public async Task<bool> SubscribeToChangesAsync(Version protocol, CancellationToken ct)
        {
            if (protocol is null) throw new ArgumentNullException(nameof(protocol));
            const byte on = 0x01, off = 0x00;

            // In order: confidence, alarm memory, event log, configuration, area on/off, area ready,
            // output, point, door, walk test.
            var basic = new byte[] { 0x01, off, off, off, off, on, off, on, on, on, off };

            try
            {
                if (protocol >= new Version(5, 208))
                {
                    // The longer form adds: panel system status, an unused field, extended point state.
                    var extended = new byte[] { 0x03, off, off, off, off, on, off, on, on, on, off, off, 0x00, on };
                    try
                    {
                        await RequestAsync(0x5F, extended, ct).ConfigureAwait(false);
                        return true;
                    }
                    catch (Mode2RefusedException ex) when (ex.IsUnsupported)
                    {
                    }
                }

                await RequestAsync(0x5F, basic, ct).ConfigureAwait(false);
                return true;
            }
            catch (Mode2RefusedException)
            {
                return false;
            }
        }

        /// <summary>
        /// Arms or disarms areas. This changes the panel. The panel refuses with "cannot arm" when points
        /// are faulted, unless <paramref name="force"/> is set, which bypasses the faulted points.
        /// </summary>
        public Task ArmAreasAsync(ArmCommand command, IReadOnlyList<int> areas, bool force, CancellationToken ct)
        {
            if (areas is null) throw new ArgumentNullException(nameof(areas));

            byte[] mask = Mode2Frame.NumbersToMask(areas);
            if (mask.Length > 16) throw new ArgumentOutOfRangeException(nameof(areas), "Area numbers go up to 128.");

            var data = new byte[mask.Length + 1];
            data[0] = ArmingType(command, force);
            Buffer.BlockCopy(mask, 0, data, 1, mask.Length);
            return RequestAsync(0x27, data, ct);
        }

        /// <summary>Bypasses points. This changes the panel.</summary>
        public Task BypassPointsAsync(IReadOnlyList<int> points, CancellationToken ct) => SendPointListAsync(0x3A, points, ct);

        /// <summary>Returns bypassed points to service. This changes the panel.</summary>
        public Task UnbypassPointsAsync(IReadOnlyList<int> points, CancellationToken ct) => SendPointListAsync(0x3B, points, ct);

        internal static byte ArmingType(ArmCommand command, bool force)
        {
            switch (command)
            {
                case ArmCommand.Disarm: return 0x01;
                case ArmCommand.AllOnInstant: return force ? (byte)0x07 : (byte)0x02;
                case ArmCommand.AllOnDelay: return force ? (byte)0x06 : (byte)0x03;
                case ArmCommand.PartOnInstant: return force ? (byte)0x09 : (byte)0x04;
                case ArmCommand.PartOnDelay: return force ? (byte)0x08 : (byte)0x05;
                default: throw new ArgumentOutOfRangeException(nameof(command));
            }
        }

        private async Task SendPointListAsync(byte command, IReadOnlyList<int> points, CancellationToken ct)
        {
            if (points is null) throw new ArgumentNullException(nameof(points));
            if (points.Count == 0) throw new ArgumentException("At least one point is required.", nameof(points));
            if (points.Any(p => p < 1)) throw new ArgumentOutOfRangeException(nameof(points), "Point numbers start at 1.");

            foreach (var batch in Batches(points, MaxPointsPerCommand))
            {
                await RequestAsync(command, Mode2Frame.UInt16List(batch), ct).ConfigureAwait(false);
            }
        }

        // ---- Outputs ---------------------------------------------------------------------------

        public async Task<IReadOnlyList<int>> GetConfiguredOutputsAsync(CancellationToken ct)
        {
            return Mode2Frame.MaskToNumbers(await RequestAsync(0x30, Array.Empty<byte>(), ct).ConfigureAwait(false));
        }

        public Task<IReadOnlyDictionary<int, string>> GetOutputNamesAsync(CancellationToken ct) => GetNamesAsync(0x33, ct);

        /// <summary>The outputs that are on. The panel's list stops at the highest one that is on.</summary>
        public async Task<IReadOnlyList<int>> GetActiveOutputsAsync(CancellationToken ct)
        {
            return Mode2Frame.MaskToNumbers(await RequestAsync(0x31, Array.Empty<byte>(), ct).ConfigureAwait(false));
        }

        /// <summary>Turns an output on or off. This changes the panel.</summary>
        public Task SetOutputAsync(int output, bool on, CancellationToken ct)
        {
            if (output < 1 || output > 0xFFFF) throw new ArgumentOutOfRangeException(nameof(output));
            return RequestAsync(0x32, new[] { (byte)(output >> 8), (byte)output, on ? (byte)0x01 : (byte)0x00 }, ct);
        }

        // ---- Doors -----------------------------------------------------------------------------

        public async Task<IReadOnlyList<int>> GetConfiguredDoorsAsync(CancellationToken ct)
        {
            return Mode2Frame.MaskToNumbers(await RequestAsync(0x2B, Array.Empty<byte>(), ct).ConfigureAwait(false));
        }

        public async Task<string> GetDoorNameAsync(int door, CancellationToken ct)
        {
            return Mode2Frame.ReadText(await RequestAsync(0x2E, new[] { (byte)door, (byte)0x00 }, ct).ConfigureAwait(false), 0);
        }

        public async Task<IReadOnlyList<DoorReading>> GetDoorReadingsAsync(IReadOnlyList<int> doors, CancellationToken ct)
        {
            var result = new List<DoorReading>();
            foreach (var batch in Batches(doors, 32))
            {
                byte[] d = await RequestAsync(0x2C, batch.Select(n => (byte)n).ToArray(), ct).ConfigureAwait(false);
                for (int i = 0; i + 1 < d.Length; i += 2) result.Add(new DoorReading(d[i], d[i + 1]));
            }

            return result;
        }

        /// <summary>Cycles, unlocks, locks or secures a door. This changes the panel.</summary>
        public Task SetDoorAsync(int door, DoorCommand command, CancellationToken ct)
        {
            if (door < 1 || door > 255) throw new ArgumentOutOfRangeException(nameof(door));
            return RequestAsync(0x2D, new[] { (byte)door, (byte)command }, ct);
        }

        // ---- Bells and sensors -----------------------------------------------------------------

        /// <summary>Silences the bells in the areas, as the Silence key at a keypad does. This changes the panel.</summary>
        public Task SilenceBellsAsync(IReadOnlyList<int> areas, CancellationToken ct) => SendAreaListAsync(0x19, areas, ct);

        /// <summary>
        /// Clears the keypad displays in the areas, which is how the panel's memory of an alarm is
        /// cleared once the area has been disarmed. This changes the panel.
        /// </summary>
        public Task ClearBellsAsync(IReadOnlyList<int> areas, CancellationToken ct)
        {
            if (areas is null) throw new ArgumentNullException(nameof(areas));
            if (areas.Count == 0 || areas.Count > 50) throw new ArgumentException("Between 1 and 50 areas are required.", nameof(areas));
            if (areas.Any(a => a < 1)) throw new ArgumentOutOfRangeException(nameof(areas), "Area numbers start at 1.");
            var data = new List<byte> { 0x01 };
            data.AddRange(Mode2Frame.UInt16List(areas));
            return RequestAsync(0x7E, data.ToArray(), ct);
        }

        /// <summary>Resets the sensors in the areas (smoke detectors that latch, for one). This changes the panel.</summary>
        public Task ResetSensorsAsync(IReadOnlyList<int> areas, CancellationToken ct) => SendAreaListAsync(0x18, areas, ct);

        private Task SendAreaListAsync(byte command, IReadOnlyList<int> areas, CancellationToken ct)
        {
            if (areas is null) throw new ArgumentNullException(nameof(areas));
            if (areas.Count == 0 || areas.Count > 50) throw new ArgumentException("Between 1 and 50 areas are required.", nameof(areas));
            if (areas.Any(a => a < 1)) throw new ArgumentOutOfRangeException(nameof(areas), "Area numbers start at 1.");
            return RequestAsync(command, Mode2Frame.UInt16List(areas), ct);
        }

        // ---- Users, groups, authority levels ---------------------------------------------------

        /// <summary>
        /// Whether the panel takes the longer kind of command on this connection. The list of users is
        /// only to be had that way. False when the panel does not say, or the connection cannot carry it.
        /// </summary>
        public async Task<bool> SupportsLongCommandsAsync(CancellationToken ct)
        {
            if (!(_transport is IMode2LongTransport)) return false;
            try
            {
                byte[] d = await RequestAsync(0x01, new byte[] { 0x04 }, ct).ConfigureAwait(false);
                return d.Length > 0 && (d[0] & 0x10) != 0;
            }
            catch (Mode2RefusedException)
            {
                return false;
            }
        }

        /// <summary>The number and name of every user that has authority somewhere. Needs the longer kind of command.</summary>
        public async Task<IReadOnlyDictionary<int, string>> GetUserNamesAsync(CancellationToken ct)
        {
            var names = new Dictionary<int, string>();
            int from = 0;
            for (int guard = 0; guard < 400; guard++)
            {
                byte[] d = await RequestLongAsync(0xC9, new[] { (byte)0x01, (byte)(from >> 8), (byte)from }, ct).ConfigureAwait(false);

                // A count, then a number and a name for each. Asking again from the last number gives the
                // next batch whether or not the panel counts that number in, so stop when nothing new came.
                int added = 0, last = from;
                foreach (var pair in Mode2Frame.ReadNumberedTexts(d.Length >= 2 ? Slice(d, 2) : Array.Empty<byte>()))
                {
                    if (!names.ContainsKey(pair.Key)) added++;
                    names[pair.Key] = pair.Value;
                    if (pair.Key > last) last = pair.Key;
                }

                if (added == 0 || last == from) break;
                from = last;
            }

            return names;
        }

        /// <summary>
        /// One user's group and authority in each area. The panel's reply also carries the user's
        /// passcode: those bytes are wiped here, before anything else looks at the reply.
        /// </summary>
        public async Task<UserReading?> GetUserAsync(int user, CancellationToken ct)
        {
            byte[] d;
            try
            {
                d = await RequestAsync(0x40, new[] { (byte)(user >> 8), (byte)user }, ct).ConfigureAwait(false);
            }
            catch (Mode2RefusedException)
            {
                // No such user.
                return null;
            }

            // User number (2), group (1), passcode (4), name ending in a zero, then one level per area.
            const int passcodeAt = 3, passcodeLength = 4, nameAt = passcodeAt + passcodeLength;
            for (int i = passcodeAt; i < nameAt && i < d.Length; i++) d[i] = 0;
            if (d.Length < nameAt + 1) throw new Mode2Exception("The panel's reply for a user was too short.");

            int end = Array.IndexOf(d, (byte)0, nameAt);
            if (end < 0) end = d.Length;
            string name = Encoding.UTF8.GetString(d, nameAt, end - nameAt).Trim();

            var levels = new List<byte>();
            for (int i = end + 1; i < d.Length; i++) levels.Add(d[i]);
            return new UserReading(Mode2Frame.ReadUInt16(d, 0), name, d[2], levels);
        }

        /// <summary>A user group's name, empty when it has none. Null when the panel has no such group or will not say.</summary>
        public async Task<string?> GetUserGroupNameAsync(int group, CancellationToken ct)
        {
            try
            {
                return Mode2Frame.ReadText(await RequestAsync(0xD7, new[] { (byte)0x01, (byte)group, (byte)0x00 }, ct).ConfigureAwait(false), 0);
            }
            catch (Mode2RefusedException)
            {
                return null;
            }
        }

        /// <summary>An authority level's name. Null when the panel has no such level or will not say.</summary>
        public async Task<string?> GetAuthorityNameAsync(int level, CancellationToken ct)
        {
            try
            {
                byte[] d = await RequestAsync(0x8A, new[] { (byte)0x01, (byte)(level >> 8), (byte)level, (byte)0x00 }, ct).ConfigureAwait(false);
                return d.Length < 2 ? string.Empty : Mode2Frame.ReadText(d, 2);
            }
            catch (Mode2RefusedException)
            {
                return null;
            }
        }

        /// <summary>What an authority level allows, as the panel's own list of bits. Null when there is no such level.</summary>
        public async Task<byte[]?> GetAuthorityMapAsync(int level, CancellationToken ct)
        {
            try
            {
                return await RequestAsync(0x44, new[] { (byte)level }, ct).ConfigureAwait(false);
            }
            catch (Mode2RefusedException)
            {
                return null;
            }
        }

        // ---- Schedules -------------------------------------------------------------------------

        /// <summary>When a schedule runs. Null when the panel has no schedule of that number.</summary>
        public async Task<SkedReading?> GetSkedAsync(int sked, CancellationToken ct)
        {
            byte[] d;
            try
            {
                d = await RequestAsync(0x5C, new[] { (byte)sked }, ct).ConfigureAwait(false);
            }
            catch (Mode2RefusedException)
            {
                return null;
            }

            if (d.Length < 8) throw new Mode2Exception("The panel's reply for a schedule was too short.");
            return new SkedReading(sked, d[0] != 0, d[1], d[2], d[3], d[4], d[5], d[6], d[7] != 0);
        }

        // ---- The panel itself ------------------------------------------------------------------

        /// <summary>Whether the panel has mains power, a good battery and a working phone line, and its firmware.</summary>
        public async Task<SystemReading> GetSystemStatusAsync(CancellationToken ct)
        {
            byte[] d = await RequestAsync(0x20, Array.Empty<byte>(), ct).ConfigureAwait(false);

            // Firmware version (1) and revision (2), the panel's type, an option byte, then two bytes of what is wrong.
            if (d.Length < 7) throw new Mode2Exception("The panel's reply for its own status was too short.");
            return new SystemReading(new Version(d[0], Mode2Frame.ReadUInt16(d, 1)), d[4], Mode2Frame.ReadUInt16(d, 5));
        }

        // ---- The panel's own log ---------------------------------------------------------------

        /// <summary>
        /// Lines of the panel's log from a line number on, as many as fit in one reply. Asking from a
        /// number past the end gives no lines and the number the next line will have, which is how to
        /// find where the log stands now. Asking from 0 starts at the oldest line the panel still has.
        /// </summary>
        public async Task<LogPage> GetLogAsync(long from, int most, CancellationToken ct)
        {
            if (from < 0 || from > uint.MaxValue) throw new ArgumentOutOfRangeException(nameof(from));
            byte count = (byte)Math.Max(1, Math.Min(most, 50));
            byte[] d = await RequestAsync(0x63, new[] { count, (byte)(from >> 24), (byte)(from >> 16), (byte)(from >> 8), (byte)from }, ct).ConfigureAwait(false);
            if (d.Length < 5) throw new Mode2Exception("The panel's reply for its log was too short.");

            int lines = d[0];
            long first = ((long)d[1] << 24) | ((long)d[2] << 16) | ((long)d[3] << 8) | d[4];
            var list = new List<LogReading>();
            if (lines == 0) return new LogPage(first, list);

            // Every line has the same length, which differs between panel models. The fields used here
            // come first in all of them: what happened, the area, three values, and when.
            int size = (d.Length - 5) / lines;
            if (size < 14 || size * lines != d.Length - 5) throw new Mode2Exception("The panel's log has a layout this version does not understand (" + (d.Length - 5) + " bytes for " + lines + " lines).");
            for (int n = 0; n < lines; n++)
            {
                int at = 5 + n * size;
                int area = Mode2Frame.ReadUInt16(d, at + 2);
                list.Add(new LogReading(first + n, Mode2Frame.ReadUInt16(d, at), area >= 0xFF ? 0 : area + 1,
                    Mode2Frame.ReadUInt16(d, at + 4), Mode2Frame.ReadUInt16(d, at + 6), Mode2Frame.ReadUInt16(d, at + 8), LogTime(d, at + 10)));
            }

            return new LogPage(first + lines, list);
        }

        /// <summary>The panel's own clock time packed into four bytes: year from 2010, month, day, hour, minute, second.</summary>
        internal static DateTime? LogTime(byte[] d, int offset)
        {
            uint t = ((uint)d[offset] << 24) | ((uint)d[offset + 1] << 16) | ((uint)d[offset + 2] << 8) | d[offset + 3];
            int year = 2010 + (int)(t >> 26), month = (int)((t >> 22) & 0x0F), day = (int)((t >> 17) & 0x1F);
            int hour = (int)((t >> 12) & 0x1F), minute = (int)((t >> 6) & 0x3F), second = (int)(t & 0x3F);
            if (month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59) return null;
            return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
        }

        // ---- Modules on the device bus ---------------------------------------------------------

        /// <summary>
        /// The diagnostics of up to eight modules of one type, by their positions on the bus.
        /// Empty when the panel will not say.
        /// </summary>
        public async Task<IReadOnlyList<ModuleReading>> GetModuleReadingsAsync(byte type, IReadOnlyList<int> indexes, CancellationToken ct)
        {
            if (indexes is null) throw new ArgumentNullException(nameof(indexes));
            var result = new List<ModuleReading>();
            foreach (var batch in Batches(indexes, 8))
            {
                var request = new List<byte> { 0x01, type };
                request.AddRange(batch.Select(i => (byte)i));

                byte[] d;
                try
                {
                    d = await RequestAsync(0x64, request.ToArray(), ct).ConfigureAwait(false);
                }
                catch (Mode2RefusedException)
                {
                    continue;
                }

                // Fourteen bytes for each module asked about, in the order asked.
                const int size = 14;
                for (int n = 0; n < batch.Count && (n + 1) * size <= d.Length; n++)
                {
                    int at = n * size;
                    result.Add(new ModuleReading(type, batch[n], d[at], d[at + 1], Mode2Frame.ReadUInt16(d, at + 4)));
                }
            }

            return result;
        }

        /// <summary>A module's serial number and firmware, or the panel's own with type 0. Null when there is no such module.</summary>
        public async Task<ModuleVersion?> GetModuleVersionAsync(byte type, int index, CancellationToken ct)
        {
            byte[] d;
            try
            {
                d = await RequestAsync(0x4A, new[] { type, (byte)index }, ct).ConfigureAwait(false);
            }
            catch (Mode2RefusedException)
            {
                return null;
            }

            // Serial (6), then four versions of four bytes each: hardware, bootloader, updater, application.
            if (d.Length < 22) return null;
            string serial = BitConverter.ToString(d, 0, 6).Replace("-", string.Empty);
            return new ModuleVersion(type, index, serial, new Version(d[18], d[19], Mode2Frame.ReadUInt16(d, 20)));
        }

        /// <summary>Tells the panel the session is over. Failure is ignored: the connection is closing either way.</summary>
        public async Task SignOutAsync(CancellationToken ct)
        {
            try
            {
                await _transport.SendAsync(0x05, Array.Empty<byte>(), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is Mode2Exception || ex is ObjectDisposedException || ex is System.IO.IOException)
            {
            }
        }

        internal static List<PointReading> ParseExtendedReadings(byte[] d, IReadOnlyList<int> requested)
        {
            // Six bytes per point: number (2), circuit state, area and bypassable flag, point profile, condition.
            // Confirmed against a B9512G on protocol 5.239.
            const int size = 6;
            if (d.Length % size != 0)
            {
                throw new Mode2Exception("The panel's point status reply has a layout this version does not understand (" + d.Length + " bytes for " + requested.Count + " points).");
            }

            var list = new List<PointReading>();
            for (int i = 0; i < d.Length; i += size)
            {
                list.Add(new PointReading(
                    Mode2Frame.ReadUInt16(d, i),
                    d[i + 2],
                    (d[i + 3] & 0x7F) + 1,
                    (d[i + 3] & 0x80) == 0,
                    d[i + 4],
                    true,
                    d[i + 5]));
            }

            return list;
        }

        internal static List<PointReading> ParseBasicReadings(byte[] d)
        {
            var list = new List<PointReading>();
            for (int i = 0; i + 2 < d.Length; i += 3) list.Add(new PointReading(Mode2Frame.ReadUInt16(d, i), d[i + 2], 0, false, 0, false, 0));
            return list;
        }

        private async Task<IReadOnlyDictionary<int, string>> GetNamesAsync(byte command, CancellationToken ct)
        {
            // Each reply holds as many names as fit; asking again from the last number returns the next batch.
            var names = new Dictionary<int, string>();
            int from = 0;
            for (int guard = 0; guard < 1000; guard++)
            {
                byte[] d = await RequestAsync(command, new[] { (byte)(from >> 8), (byte)from, (byte)0x00, (byte)0x01 }, ct).ConfigureAwait(false);
                var batch = Mode2Frame.ReadNumberedTexts(d);
                if (batch.Count == 0) break;

                int last = from;
                foreach (var pair in batch)
                {
                    names[pair.Key] = pair.Value;
                    if (pair.Key > last) last = pair.Key;
                }

                if (last == from) break;
                from = last;
            }

            return names;
        }

        private async Task<byte[]> RequestAsync(byte command, byte[] data, CancellationToken ct)
        {
            Mode2Response response = await _transport.SendAsync(command, data, ct).ConfigureAwait(false);
            if (response.Kind == Mode2ResponseKind.Nak) throw new Mode2RefusedException(command, response.Code);
            return response.Data;
        }

        private async Task<byte[]> RequestLongAsync(byte command, byte[] data, CancellationToken ct)
        {
            if (!(_transport is IMode2LongTransport longer)) throw new Mode2Exception("This connection cannot carry the panel's longer commands.");
            Mode2Response response = await longer.SendLongAsync(command, data, ct).ConfigureAwait(false);
            if (response.Kind == Mode2ResponseKind.Nak) throw new Mode2RefusedException(command, response.Code);
            return response.Data;
        }

        private static byte[] Slice(byte[] source, int start)
        {
            var result = new byte[Math.Max(0, source.Length - start)];
            if (result.Length > 0) Buffer.BlockCopy(source, start, result, 0, result.Length);
            return result;
        }

        private static IEnumerable<List<int>> Batches(IReadOnlyList<int> items, int size)
        {
            for (int i = 0; i < items.Count; i += size) yield return items.Skip(i).Take(size).ToList();
        }

        private static (string Name, PanelModel Model) DescribeType(byte code)
        {
            switch (code)
            {
                case 0xA7: return ("B9512G", PanelModel.B9512G);
                case 0xA6: return ("B8512G", PanelModel.B8512G);
                case 0xA9: return ("B6512", PanelModel.B6512);
                case 0xA0: return ("B4512", PanelModel.Unknown);
                case 0xA4: return ("B5512", PanelModel.Unknown);
                case 0xA8: return ("B3512", PanelModel.Unknown);
                case 0x79: return ("D7412GV4", PanelModel.Unknown);
                case 0x84: return ("D9412GV4", PanelModel.Unknown);
                default: return ("Panel type 0x" + code.ToString("X2"), PanelModel.Unknown);
            }
        }
    }
}
