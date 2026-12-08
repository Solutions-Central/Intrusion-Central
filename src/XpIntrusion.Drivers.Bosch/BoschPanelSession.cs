using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Drivers.Bosch
{
    /// <summary>
    /// What is known about one signed-in panel right now. It is filled by reading everything, and then
    /// kept current from the messages the panel sends when something changes.
    ///
    /// A change message is used as a pointer to what changed rather than as the new value: an area's
    /// new arming state is taken as sent, but a changed point is read again with the same command used
    /// for a full read, so there is one place that decides what a point's status is.
    /// </summary>
    public sealed class BoschPanelSession
    {
        private readonly Mode2Client _client;
        private readonly PanelLayout _layout;
        private readonly ChangeTracker _tracker;
        private readonly Dictionary<int, byte> _armCodes = new Dictionary<int, byte>();
        private readonly Dictionary<int, PointReading> _readings = new Dictionary<int, PointReading>();
        private readonly HashSet<int> _points;

        /// <summary>The areas the panel says are not ready to arm. Null while that is not known.</summary>
        private HashSet<int>? _notReady;

        /// <summary>False once the panel has shown it will not answer the question, so it is not asked again.</summary>
        private bool _askReadiness = true;

        private readonly OptionalReads _optional;

        /// <summary>The outputs that are on. Null while that is not known.</summary>
        private HashSet<int>? _outputsOn;

        /// <summary>Each door's flags as the panel reports them. Null while they are not known.</summary>
        private Dictionary<int, byte>? _doorFlags;

        /// <summary>The name of one of the panel's users by number, or null when it is not known.</summary>
        private readonly Func<int, string?> _userName;

        /// <summary>Who the panel's log says made the change each area, point and door is in now. Only what has a name is here.</summary>
        private readonly Dictionary<int, string> _areaBy = new Dictionary<int, string>();
        private readonly Dictionary<int, string> _pointBy = new Dictionary<int, string>();
        private readonly Dictionary<int, string> _doorBy = new Dictionary<int, string>();

        /// <summary>Lines of the panel's log that have just been read and not yet been put to a change, with when each was read.</summary>
        private readonly List<KeyValuePair<LogReading, DateTimeOffset>> _log = new List<KeyValuePair<LogReading, DateTimeOffset>>();

        /// <summary>The number the log's next line will have. Null until the log has been looked at.</summary>
        private long? _logNext;

        /// <summary>False once the panel has refused its log, so it is not asked for again.</summary>
        private bool _askLog = true;

        /// <summary>False once the panel has refused to say how it stands itself.</summary>
        private bool _askSystem = true;

        /// <param name="optional">Looks after the reads a panel can live without. Left out, a session has one of its own.</param>
        /// <param name="userName">The name of one of the panel's users by number, for saying who did something. Left out, users are named by number.</param>
        public BoschPanelSession(Mode2Client client, PanelLayout layout, ChangeTracker tracker, OptionalReads? optional = null, Func<int, string?>? userName = null)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _layout = layout ?? throw new ArgumentNullException(nameof(layout));
            _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
            _optional = optional ?? new OptionalReads();
            _userName = userName ?? (_ => null);
            _points = new HashSet<int>(layout.PointsByArea.Values.SelectMany(p => p));
        }

        /// <summary>
        /// How long to wait before looking in the panel's log a second time for who made a change.
        /// What is done at a keypad can be written into the log a moment after the panel announces it.
        /// </summary>
        public TimeSpan LogRetryDelay { get; set; } = TimeSpan.FromMilliseconds(300);

        /// <summary>How long a line that was read stays usable. Short, so a line that came late for one change is never put to the next.</summary>
        private static readonly TimeSpan LogLineLife = TimeSpan.FromSeconds(5);

        /// <summary>
        /// The areas that were armed without the panel saying by whom, and when each was. A panel
        /// writes who armed an area only once the exit delay has run out, so the name comes later,
        /// while the area stands as it stood. An area is here from when it is armed until it is
        /// named, changes again, or has waited too long.
        /// </summary>
        private readonly Dictionary<int, DateTimeOffset> _awaiting = new Dictionary<int, DateTimeOffset>();

        /// <summary>How long after an area was armed its name can still come: the longest exit delay a panel can be set to, and a little more.</summary>
        public static readonly TimeSpan LateNameWindow = TimeSpan.FromMinutes(11);

        public IReadOnlyList<AreaState> Areas { get; private set; } = Array.Empty<AreaState>();

        /// <summary>The panel's outputs and whether each is on. Null when the panel did not say which it has, or how they stand.</summary>
        public IReadOnlyList<OutputState>? Outputs { get; private set; }

        /// <summary>The doors the panel controls and what each is doing. Null when the panel did not say which it has, or how they stand.</summary>
        public IReadOnlyList<DoorState>? Doors { get; private set; }

        /// <summary>What is wrong with the panel itself right now. Empty when nothing is, null when the panel will not say.</summary>
        public IReadOnlyList<string>? Troubles { get; private set; }

        /// <summary>The panel's firmware as it gives it with its status, or empty.</summary>
        public string Firmware { get; private set; } = string.Empty;

        /// <summary>Reads every area and point afresh.</summary>
        public async Task RefreshAsync(DateTimeOffset now, CancellationToken ct)
        {
            Standing before = Stand();
            IReadOnlyDictionary<int, byte> armCodes = await _client.GetAreaStatusAsync(_layout.Areas, ct).ConfigureAwait(false);

            var readings = new List<PointReading>();
            foreach (int area in _layout.Areas)
            {
                IReadOnlyList<int> numbers = _layout.PointsByArea[area];
                if (numbers.Count > 0) readings.AddRange(await _client.GetPointReadingsAsync(numbers, ct).ConfigureAwait(false));
            }

            _armCodes.Clear();
            foreach (var pair in armCodes) _armCodes[pair.Key] = pair.Value;

            _readings.Clear();
            foreach (PointReading reading in readings) _readings[reading.Number] = reading;

            await ReadReadinessAsync(ct).ConfigureAwait(false);
            await ReadOutputsAndDoorsAsync(ct).ConfigureAwait(false);

            // The panel itself: mains, battery, phone line. Asked with every full read; it changes rarely and nothing waits on it.
            // A panel that will not say is not asked again.
            if (_askSystem)
            {
                SystemReading? system = await _optional.ReadAsync("panel status", () => _client.GetSystemStatusAsync(ct)).ConfigureAwait(false);
                Troubles = system == null ? null : BoschPanelReader.ToTroubles(system);
                if (system != null) Firmware = system.Firmware.ToString();
                else _askSystem = false;
            }

            await NameChangesAsync(before, now, true, ct).ConfigureAwait(false);
            Rebuild(now);
        }

        /// <summary>
        /// How the outputs and doors stand. A panel with none of either is not asked. When the panel
        /// will not say, they are left as not known, which shows nothing rather than something stale.
        /// </summary>
        private async Task ReadOutputsAndDoorsAsync(CancellationToken ct)
        {
            if (_layout.Outputs != null && _layout.Outputs.Count > 0)
            {
                IReadOnlyList<int>? on = await _optional.ReadAsync("output status", () => _client.GetActiveOutputsAsync(ct)).ConfigureAwait(false);
                _outputsOn = on == null ? null : new HashSet<int>(on);
            }

            if (_layout.Doors != null && _layout.Doors.Count > 0)
            {
                IReadOnlyList<DoorReading>? doors = await _optional.ReadAsync("door status",
                    () => _client.GetDoorReadingsAsync(_layout.Doors.Keys.OrderBy(n => n).ToList(), ct)).ConfigureAwait(false);
                _doorFlags = doors?.ToDictionary(d => d.Number, d => d.Flags);
            }
        }

        /// <summary>
        /// Asks the panel which areas are not ready to arm. Whether an area is ready is the panel's own
        /// judgement: it knows which points count for arming and which do not, which cannot be worked
        /// out from the points' states. A panel that will not answer is not asked again, and readiness
        /// is then simply not known: nothing else depends on it.
        /// </summary>
        private async Task ReadReadinessAsync(CancellationToken ct)
        {
            if (!_askReadiness) return;
            try
            {
                IReadOnlyList<int>? notReady = await _client.GetAreasNotReadyAsync(ct).ConfigureAwait(false);
                if (notReady == null)
                {
                    _askReadiness = false;
                    _notReady = null;
                }
                else
                {
                    _notReady = new HashSet<int>(notReady);
                }
            }
            catch (Mode2Exception)
            {
                // No answer, or one that could not be read. The connection is left to the reads that matter.
                _askReadiness = false;
                _notReady = null;
            }
        }

        /// <summary>
        /// Takes in messages the panel sent by itself. Returns true when they changed what is known.
        /// </summary>
        public async Task<bool> ApplyAsync(IEnumerable<byte[]> messages, DateTimeOffset now, CancellationToken ct)
        {
            if (messages is null) throw new ArgumentNullException(nameof(messages));

            Standing stood = Stand();
            bool readEverything = false;
            bool areaChanged = false;
            bool otherChanged = false;
            var changedPoints = new SortedSet<int>();

            foreach (byte[] message in messages)
            {
                IReadOnlyList<Mode2StatusItem> items = Mode2Status.Parse(message, out bool complete);
                foreach (Mode2StatusItem item in items)
                {
                    switch (item.Type)
                    {
                        case Mode2StatusType.AreaOnOff:
                            foreach (byte[] entry in item.Entries)
                            {
                                int area = Mode2Frame.ReadUInt16(entry, 0);
                                if (!_layout.PointsByArea.ContainsKey(area)) continue;
                                _armCodes[area] = entry[2];
                                areaChanged = true;
                            }

                            break;

                        case Mode2StatusType.Point:
                        case Mode2StatusType.PointExtended:
                            foreach (byte[] entry in item.Entries)
                            {
                                int point = Mode2Frame.ReadUInt16(entry, 0);
                                if (_points.Contains(point)) changedPoints.Add(point);
                            }

                            break;

                        // An output or a door: its number, then how it stands now. Taken as sent.
                        case Mode2StatusType.Output:
                            foreach (byte[] entry in item.Entries)
                            {
                                int output = Mode2Frame.ReadUInt16(entry, 0);
                                if (_layout.Outputs == null || !_layout.Outputs.ContainsKey(output)) continue;
                                if (_outputsOn == null) _outputsOn = new HashSet<int>();
                                otherChanged |= entry[2] != 0 ? _outputsOn.Add(output) : _outputsOn.Remove(output);
                            }

                            break;

                        case Mode2StatusType.Door:
                            foreach (byte[] entry in item.Entries)
                            {
                                int door = Mode2Frame.ReadUInt16(entry, 0);
                                if (_layout.Doors == null || !_layout.Doors.ContainsKey(door)) continue;
                                if (_doorFlags == null) _doorFlags = new Dictionary<int, byte>();
                                if (_doorFlags.TryGetValue(door, out byte before) && before == entry[2]) continue;
                                _doorFlags[door] = entry[2];
                                otherChanged = true;
                            }

                            break;
                    }
                }

                // A message that could not be read to its end may have held changes that were missed.
                if (!complete) readEverything = true;
            }

            if (readEverything)
            {
                await RefreshAsync(now, ct).ConfigureAwait(false);
                return true;
            }

            if (changedPoints.Count > 0)
            {
                foreach (PointReading reading in await _client.GetPointReadingsAsync(changedPoints.ToList(), ct).ConfigureAwait(false))
                {
                    _readings[reading.Number] = reading;
                }
            }

            if (!areaChanged && changedPoints.Count == 0 && !otherChanged) return false;

            // A point opening or closing, or an area arming, can change which areas are ready.
            if (areaChanged || changedPoints.Count > 0) await ReadReadinessAsync(ct).ConfigureAwait(false);
            await NameChangesAsync(stood, now, false, ct).ConfigureAwait(false);
            Rebuild(now);
            return true;
        }

        // The panel's own numbers for what its log says a person did. Each is logged with the user who did it.
        private static readonly int[] Opened = { 61, 62, 63, 172 };
        private static readonly int[] Armed = { 64, 65, 66, 67, 68, 69, 120, 121, 122, 123, 173 };
        private static readonly int[] BypassedByUser = { 9 };
        private static readonly int[] DoorCycled = { 2, 3, 131 };
        private static readonly int[] DoorUnlocked = { 134 };
        private static readonly int[] DoorSecured = { 137 };
        private static readonly int[] DoorLocked = { 157 };

        /// <summary>How every area, point and door stands, for telling afterwards which of them changed.</summary>
        private sealed class Standing
        {
            public Dictionary<int, ArmState> Areas { get; } = new Dictionary<int, ArmState>();

            /// <summary>Each area as the panel itself reports it, which tells an exit delay that is running from one that has run out.</summary>
            public Dictionary<int, byte> Codes { get; } = new Dictionary<int, byte>();

            public Dictionary<int, PointStatus> Points { get; } = new Dictionary<int, PointStatus>();

            public Dictionary<int, DoorMode> Doors { get; } = new Dictionary<int, DoorMode>();
        }

        /// <summary>A change that wants a name: an area (a), a point (p) or a door (d), and which lines of the log would name it.</summary>
        private sealed class Unnamed
        {
            public Unnamed(char kind, int number, int[] events)
            {
                Kind = kind;
                Number = number;
                Events = events;
            }

            public char Kind { get; }

            public int Number { get; }

            public int[] Events { get; }
        }

        private Standing Stand()
        {
            var standing = new Standing();
            foreach (KeyValuePair<int, byte> area in _armCodes)
            {
                standing.Areas[area.Key] = BoschPanelReader.ToArmState(area.Value);
                standing.Codes[area.Key] = area.Value;
            }

            foreach (KeyValuePair<int, PointReading> point in _readings) standing.Points[point.Key] = BoschPanelReader.ToPointStatus(point.Value);
            if (_doorFlags != null)
            {
                foreach (KeyValuePair<int, byte> door in _doorFlags) standing.Doors[door.Key] = BoschPanelReader.ToDoorMode(new DoorReading(door.Key, door.Value));
            }

            return standing;
        }

        /// <summary>
        /// Finds out who made the changes since <paramref name="before"/>, from the panel's own log: the
        /// only place a panel says who armed or disarmed an area, bypassed a point or worked a door.
        /// A change nobody is named for is nobody's: an older name never stays on a newer change.
        /// An area that was armed and is nobody's yet is named later, without changing again, when its
        /// exit delay runs out and the panel writes who armed it.
        /// </summary>
        /// <param name="keepUp">Look in the log even when nothing changed, so that it is known where the log stands.</param>
        private async Task NameChangesAsync(Standing before, DateTimeOffset now, bool keepUp, CancellationToken ct)
        {
            Standing after = Stand();
            var unnamed = new List<Unnamed>();
            var changedAreas = new List<int>();
            var changedPoints = new List<int>();
            bool doorChanged = false;

            foreach (KeyValuePair<int, ArmState> area in after.Areas)
            {
                if (!before.Areas.TryGetValue(area.Key, out ArmState was) || was == area.Value) continue;
                _areaBy.Remove(area.Key);
                _awaiting.Remove(area.Key);
                changedAreas.Add(area.Key);
                unnamed.Add(new Unnamed('a', area.Key, area.Value == ArmState.Disarmed ? Opened : Armed));
            }

            foreach (KeyValuePair<int, PointStatus> point in after.Points)
            {
                if (!before.Points.TryGetValue(point.Key, out PointStatus was) || was == point.Value) continue;
                _pointBy.Remove(point.Key);
                changedPoints.Add(point.Key);
                if (point.Value == PointStatus.Bypassed) unnamed.Add(new Unnamed('p', point.Key, BypassedByUser));
            }

            foreach (KeyValuePair<int, DoorMode> door in after.Doors)
            {
                if (!before.Doors.TryGetValue(door.Key, out DoorMode was) || was == door.Value) continue;
                _doorBy.Remove(door.Key);
                doorChanged = true;
                int[]? events = door.Value == DoorMode.Cycling ? DoorCycled
                    : door.Value == DoorMode.Unlocked ? DoorUnlocked
                    : door.Value == DoorMode.Secured ? DoorSecured
                    : door.Value == DoorMode.Locked && was != DoorMode.Cycling ? DoorLocked
                    : null;
                if (events != null) unnamed.Add(new Unnamed('d', door.Key, events));
            }

            // An area that is armed as it was, but that the panel now reports differently: its exit delay
            // has run out. That is the moment the panel writes who armed it.
            List<int> delayEnded = after.Codes
                .Where(code => _awaiting.ContainsKey(code.Key) && before.Codes.TryGetValue(code.Key, out byte was) && was != code.Value)
                .Select(code => code.Key).ToList();

            if (!_askLog || (!keepUp && unnamed.Count == 0 && delayEnded.Count == 0)) return;

            await ReadLogAsync(now, ct).ConfigureAwait(false);
            Name(unnamed);
            NameLate(now);

            // The panel can announce a change a moment before it writes the line that says who made it.
            if ((unnamed.Count > 0 || delayEnded.Any(_awaiting.ContainsKey)) && _askLog && _logNext != null && LogRetryDelay > TimeSpan.Zero)
            {
                await Task.Delay(LogRetryDelay, ct).ConfigureAwait(false);
                await ReadLogAsync(now, ct).ConfigureAwait(false);
                Name(unnamed);
                NameLate(now);
            }

            // An area that was armed and is still nobody's waits for the line the panel writes when its exit delay ends.
            foreach (Unnamed change in unnamed)
            {
                if (change.Kind == 'a' && after.Areas[change.Number] != ArmState.Disarmed) _awaiting[change.Number] = now;
            }

            // Every line read so far about something that has just changed was written for that change or
            // before it. None of them is about what happens to it next, so none is kept for that.
            if (changedAreas.Count > 0) _log.RemoveAll(line => IsAboutArming(line.Key) && changedAreas.Contains(line.Key.Area));
            if (changedPoints.Count > 0) _log.RemoveAll(line => Array.IndexOf(BypassedByUser, line.Key.Event) >= 0 && changedPoints.Contains(line.Key.Item + 1));
            if (doorChanged) _log.RemoveAll(line => IsAboutDoor(line.Key));
        }

        private static bool IsAboutArming(LogReading line) => Array.IndexOf(Opened, line.Event) >= 0 || Array.IndexOf(Armed, line.Event) >= 0;

        private static bool IsAboutDoor(LogReading line) =>
            Array.IndexOf(DoorCycled, line.Event) >= 0 || Array.IndexOf(DoorUnlocked, line.Event) >= 0
            || Array.IndexOf(DoorSecured, line.Event) >= 0 || Array.IndexOf(DoorLocked, line.Event) >= 0;

        /// <summary>
        /// Names the areas that were armed a while ago and are still waiting to hear by whom, from
        /// lines that have been read since. Such a line was written after the area was armed, because
        /// everything about the area that was in the log when it was armed was let go of then. An
        /// area that has waited longer than any exit delay lasts stops waiting.
        /// </summary>
        private void NameLate(DateTimeOffset now)
        {
            foreach (int area in _awaiting.Keys.ToList())
            {
                if (now - _awaiting[area] > LateNameWindow)
                {
                    _awaiting.Remove(area);
                    continue;
                }

                // The newest such line: the one for the arming the area is in now.
                int at = _log.FindLastIndex(line => Array.IndexOf(Armed, line.Key.Event) >= 0 && line.Key.Area == area);
                if (at < 0) continue;

                string name = NameOf(_log[at].Key.User);
                _log.RemoveAll(line => IsAboutArming(line.Key) && line.Key.Area == area);
                _awaiting.Remove(area);
                if (name.Length > 0) _areaBy[area] = name;
            }
        }

        /// <summary>
        /// Reads what has been written into the panel's log since it was last looked at. The first
        /// time, it only finds where the log stands: what is already in it happened before this
        /// connection and names nothing here.
        /// </summary>
        private async Task ReadLogAsync(DateTimeOffset now, CancellationToken ct)
        {
            _log.RemoveAll(line => now - line.Value > LogLineLife);

            string? done = await _optional.ReadAsync("log", async () =>
            {
                if (_logNext == null)
                {
                    _logNext = (await _client.GetLogAsync(uint.MaxValue, 1, ct).ConfigureAwait(false)).Next;
                    return "found";
                }

                // A page is a handful of lines. The limit only guards against a panel that never says it is done.
                for (int page = 0; page < 40; page++)
                {
                    LogPage read = await _client.GetLogAsync(_logNext.Value, 7, ct).ConfigureAwait(false);
                    _logNext = read.Next;
                    if (read.Lines.Count == 0) break;
                    foreach (LogReading line in read.Lines) _log.Add(new KeyValuePair<LogReading, DateTimeOffset>(line, now));
                }

                return "read";
            }).ConfigureAwait(false);

            // Refused, or left out: this panel does not give its log. Nothing is named, and nothing else depends on it.
            if (done == null) _askLog = false;
        }

        /// <summary>Puts each change that wants a name to the line of the log that says who made it, when there is one. Each line names one change.</summary>
        private void Name(List<Unnamed> unnamed)
        {
            for (int i = 0; i < unnamed.Count; i++)
            {
                Unnamed change = unnamed[i];

                // An area is named by a line about that area, a point by a line about that point (the log
                // counts points from zero). A door's line carries the door's own point, not its number, so
                // it goes to the door that just changed that way. The newest such line is the one for this
                // change: an older one that is still here was for the change before.
                int at = _log.FindLastIndex(line => Array.IndexOf(change.Events, line.Key.Event) >= 0
                    && (change.Kind == 'a' ? line.Key.Area == change.Number : change.Kind != 'p' || line.Key.Item + 1 == change.Number));
                if (at < 0) continue;

                string name = NameOf(_log[at].Key.User);
                _log.RemoveAt(at);
                unnamed.RemoveAt(i--);
                if (name.Length == 0) continue;
                (change.Kind == 'a' ? _areaBy : change.Kind == 'p' ? _pointBy : _doorBy)[change.Number] = name;
            }
        }

        /// <summary>
        /// The name to put on what a user of the panel did. Another system working the panel is
        /// "Automation": when it was this one, the Event Server knows which operator asked and puts
        /// that name over it.
        /// </summary>
        private string NameOf(int user)
        {
            switch (user)
            {
                case LogReading.AutomationUser: return "Automation";
                case 5004: return "Keyswitch";
                case 5002: return "Remote Programming";
            }

            // The clock, and numbers that stand for nobody.
            if (user >= 5000) return string.Empty;

            string? name = _userName(user);
            return string.IsNullOrWhiteSpace(name) ? "User " + user : name!.Trim();
        }

        /// <summary>Points whose alarm flag is the panel's memory of an alarm that was dealt with by disarming, not an alarm going on.</summary>
        private readonly HashSet<int> _alarmMemory = new HashSet<int>();

        /// <summary>Whether each area was armed when this was last worked out. An area not here has not been seen yet.</summary>
        private readonly Dictionary<int, bool> _wasArmed = new Dictionary<int, bool>();

        /// <summary>
        /// Works out which alarm flags are only the panel's memory. A Bosch panel keeps a point's alarm
        /// flag after the area is disarmed, until it is armed again (seen on a B9512G); disarming is how
        /// an alarm is dealt with, so from then on the point shows how its circuit stands. An alarm that
        /// starts while the area is already disarmed (a panic button, a 24-hour point) is a real one and
        /// shows as such. Fire and gas alarms always show. When a connection starts, an alarm flag in a
        /// disarmed area is taken as memory, because there is no telling when it started.
        /// </summary>
        private void SortAlarmMemory()
        {
            var areaOf = new Dictionary<int, int>();
            foreach (KeyValuePair<int, IReadOnlyList<int>> area in _layout.PointsByArea)
            {
                foreach (int point in area.Value) areaOf[point] = area.Key;
            }

            var armedNow = new Dictionary<int, bool>();
            foreach (int area in _layout.Areas)
            {
                armedNow[area] = BoschPanelReader.ToArmState(_armCodes.TryGetValue(area, out byte code) ? code : (byte)0) != ArmState.Disarmed;
            }

            foreach (KeyValuePair<int, PointReading> point in _readings)
            {
                if (!point.Value.InBurglaryAlarmOnly || !areaOf.TryGetValue(point.Key, out int area))
                {
                    _alarmMemory.Remove(point.Key);
                    continue;
                }

                bool armed = armedNow.TryGetValue(area, out bool a) && a;
                bool justDisarmed = !armed && (!_wasArmed.TryGetValue(area, out bool was) || was);
                if (armed) _alarmMemory.Remove(point.Key);
                else if (justDisarmed) _alarmMemory.Add(point.Key);
            }

            foreach (KeyValuePair<int, bool> area in armedNow) _wasArmed[area.Key] = area.Value;
        }

        /// <summary>A point's status as it is shown: its alarm left out when that is only the panel's memory of it.</summary>
        private PointStatus Shown(int number, PointReading reading) =>
            BoschPanelReader.ToPointStatus(_alarmMemory.Contains(number) ? reading.WithoutAlarmMemory() : reading);

        private void Rebuild(DateTimeOffset now)
        {
            SortAlarmMemory();
            var areas = new List<AreaState>();
            foreach (int area in _layout.Areas)
            {
                IReadOnlyList<int> numbers = _layout.PointsByArea[area];
                var points = new List<PointState>();
                foreach (int number in numbers.OrderBy(n => n))
                {
                    if (!_readings.TryGetValue(number, out PointReading? reading)) continue;

                    PointStatus status = Shown(number, reading);
                    string name = _layout.PointNames.TryGetValue(number, out string? text) && text.Length > 0 ? text : "Point " + number;
                    points.Add(new PointState(number, name, PointKind.Other, status, _tracker.Since("p" + number, (int)status, now),
                        _pointBy.TryGetValue(number, out string? pointBy) ? pointBy : string.Empty, reading.ProfileCode));
                }

                ArmState arm = BoschPanelReader.ToArmState(_armCodes.TryGetValue(area, out byte code) ? code : (byte)0);
                string areaName = _layout.AreaNames.TryGetValue(area, out string? an) && an.Length > 0 ? an : "Area " + area;

                // Readiness is about arming, so it is only said of an area that is disarmed.
                bool? ready = arm != ArmState.Disarmed || _notReady == null ? (bool?)null : !_notReady.Contains(area);
                // The points whose alarm the panel still remembers here: shown by their circuit, offered to be cleared.
                List<int> memory = numbers.Where(_alarmMemory.Contains).OrderBy(n => n).ToList();
                areas.Add(new AreaState(area, areaName, arm, numbers.Count, points, _tracker.Since("a" + area, (int)arm, now), ready,
                    _areaBy.TryGetValue(area, out string? areaBy) ? areaBy : string.Empty, BoschPanelReader.ToDelay(code), memory.Count > 0 ? memory : null));
            }

            Areas = areas;

            // A panel that says it has none has none: an empty list. One whose state could not be read is not known.
            Outputs = _layout.Outputs == null ? null
                : _layout.Outputs.Count == 0 ? Array.Empty<OutputState>()
                : _outputsOn == null ? null
                : _layout.Outputs.OrderBy(o => o.Key).Select(o =>
                {
                    bool on = _outputsOn.Contains(o.Key);
                    return new OutputState(o.Key, o.Value.Length > 0 ? o.Value : "Output " + o.Key, on, _tracker.Since("o" + o.Key, on ? 1 : 0, now));
                }).ToList();

            Doors = _layout.Doors == null ? null
                : _layout.Doors.Count == 0 ? Array.Empty<DoorState>()
                : _doorFlags == null ? null
                : _layout.Doors.OrderBy(d => d.Key).Where(d => _doorFlags.ContainsKey(d.Key)).Select(d =>
                {
                    DoorMode mode = BoschPanelReader.ToDoorMode(new DoorReading(d.Key, _doorFlags[d.Key]));
                    return new DoorState(d.Key, d.Value.Length > 0 ? d.Value : "Door " + d.Key, mode, _tracker.Since("d" + d.Key, (int)mode, now),
                        _doorBy.TryGetValue(d.Key, out string? doorBy) ? doorBy : string.Empty);
                }).ToList();
        }
    }

    /// <summary>
    /// Holds the panel's own messages until the session is ready for them, and lets a waiting loop
    /// sleep until one arrives.
    /// </summary>
    public sealed class StatusInbox
    {
        private readonly ConcurrentQueue<byte[]> _queue = new ConcurrentQueue<byte[]>();
        private readonly SemaphoreSlim _signal = new SemaphoreSlim(0);

        /// <summary>When the oldest message not yet taken arrived, as <see cref="System.Diagnostics.Stopwatch"/> counts; zero when none is waiting.</summary>
        private long _oldest;

        /// <summary>Set when the connection ended, so a woken loop knows not to go back to sleep.</summary>
        public bool ConnectionLost { get; private set; }

        /// <summary>How long the oldest of the messages last taken had waited to be taken. Zero when none were taken.</summary>
        public TimeSpan LastWait { get; private set; }

        public void Add(byte[] message)
        {
            Interlocked.CompareExchange(ref _oldest, System.Diagnostics.Stopwatch.GetTimestamp(), 0);
            _queue.Enqueue(message);
            _signal.Release();
        }

        public void ReportConnectionLost()
        {
            ConnectionLost = true;
            _signal.Release();
        }

        /// <summary>Waits until something arrives or the time is up.</summary>
        public Task WaitAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);

        /// <summary>Takes everything that has arrived so far.</summary>
        public List<byte[]> Drain()
        {
            // Empty the signal before the queue: a message that arrives in between is then picked up by
            // the next wait instead of being left behind.
            while (_signal.Wait(0))
            {
            }

            long oldest = Interlocked.Exchange(ref _oldest, 0);
            var messages = new List<byte[]>();
            while (_queue.TryDequeue(out byte[]? message)) messages.Add(message);
            LastWait = messages.Count == 0 || oldest == 0
                ? TimeSpan.Zero
                : TimeSpan.FromSeconds((System.Diagnostics.Stopwatch.GetTimestamp() - oldest) / (double)System.Diagnostics.Stopwatch.Frequency);
            return messages;
        }
    }
}
