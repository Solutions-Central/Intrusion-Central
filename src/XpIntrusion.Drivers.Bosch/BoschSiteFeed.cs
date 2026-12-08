using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Drivers.Bosch
{
    public sealed class BoschPanelSettings
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        public string Name { get; set; } = "Panel";

        public string Host { get; set; } = string.Empty;

        public int Port { get; set; } = 7700;

        /// <summary>See <see cref="Mode2ConnectionOptions.PinnedCertificateSha256"/>.</summary>
        public string? PinnedCertificateSha256 { get; set; }
    }

    /// <summary>What does not change from one status read to the next: which areas and points exist and what they are called.</summary>
    public sealed class PanelLayout
    {
        public PanelLayout(IReadOnlyList<int> areas, IReadOnlyDictionary<int, string> areaNames, IReadOnlyDictionary<int, IReadOnlyList<int>> pointsByArea, IReadOnlyDictionary<int, string> pointNames,
            IReadOnlyDictionary<int, string>? outputs = null, IReadOnlyDictionary<int, string>? doors = null)
        {
            Areas = areas;
            AreaNames = areaNames;
            PointsByArea = pointsByArea;
            PointNames = pointNames;
            Outputs = outputs;
            Doors = doors;
        }

        /// <summary>The panel's outputs and their names, by number. Null when the panel would not say which it has.</summary>
        public IReadOnlyDictionary<int, string>? Outputs { get; private set; }

        /// <summary>The doors the panel controls and their names, by number. Null when the panel would not say which it has.</summary>
        public IReadOnlyDictionary<int, string>? Doors { get; private set; }

        public IReadOnlyList<int> Areas { get; }

        public IReadOnlyDictionary<int, string> AreaNames { get; private set; }

        public IReadOnlyDictionary<int, IReadOnlyList<int>> PointsByArea { get; }

        public IReadOnlyDictionary<int, string> PointNames { get; private set; }

        /// <summary>
        /// A name changed from XProtect. The status shows it from the next read on, without connecting again.
        /// Each list is replaced whole, so a read under way sees the old one or the new one, never half.
        /// </summary>
        internal void Rename(Core.Programming.ProgrammingTable table, int number, string name)
        {
            IReadOnlyDictionary<int, string> With(IReadOnlyDictionary<int, string> names) => new Dictionary<int, string>(names.ToDictionary(p => p.Key, p => p.Value)) { [number] = name };
            switch (table)
            {
                case Core.Programming.ProgrammingTable.Areas: AreaNames = With(AreaNames); break;
                case Core.Programming.ProgrammingTable.Points: PointNames = With(PointNames); break;
                case Core.Programming.ProgrammingTable.Doors when Doors != null && Doors.ContainsKey(number): Doors = With(Doors); break;
                case Core.Programming.ProgrammingTable.Outputs when Outputs != null && Outputs.ContainsKey(number): Outputs = With(Outputs); break;
            }
        }
    }

    /// <summary>Turns what the panel reports into the plugin's own model.</summary>
    public static class BoschPanelReader
    {
        /// <param name="optional">
        /// Looks after the reads a panel can live without: its outputs and doors. Left out, only the
        /// areas and points are read, as before those existed.
        /// </param>
        public static async Task<PanelLayout> ReadLayoutAsync(Mode2Client client, CancellationToken ct, OptionalReads? optional = null)
        {
            IReadOnlyList<int> areas = await client.GetConfiguredAreasAsync(ct).ConfigureAwait(false);
            IReadOnlyDictionary<int, string> areaNames = await client.GetAreaNamesAsync(ct).ConfigureAwait(false);
            IReadOnlyDictionary<int, string> pointNames = await client.GetPointNamesAsync(ct).ConfigureAwait(false);

            var pointsByArea = new Dictionary<int, IReadOnlyList<int>>();
            foreach (int area in areas) pointsByArea[area] = await client.GetPointsInAreaAsync(area, ct).ConfigureAwait(false);

            if (optional == null) return new PanelLayout(areas, areaNames, pointsByArea, pointNames);

            Dictionary<int, string>? outputs = await optional.ReadAsync("outputs", async () =>
            {
                IReadOnlyList<int> numbers = await client.GetConfiguredOutputsAsync(ct).ConfigureAwait(false);
                IReadOnlyDictionary<int, string> names = numbers.Count == 0
                    ? new Dictionary<int, string>()
                    : await client.GetOutputNamesAsync(ct).ConfigureAwait(false);
                return numbers.ToDictionary(n => n, n => names.TryGetValue(n, out string? name) ? name : string.Empty);
            }).ConfigureAwait(false);

            Dictionary<int, string>? doors = await optional.ReadAsync("doors", async () =>
            {
                var named = new Dictionary<int, string>();
                foreach (int door in await client.GetConfiguredDoorsAsync(ct).ConfigureAwait(false))
                {
                    named[door] = await client.GetDoorNameAsync(door, ct).ConfigureAwait(false);
                }

                return named;
            }).ConfigureAwait(false);

            return new PanelLayout(areas, areaNames, pointsByArea, pointNames, outputs, doors);
        }

        /// <summary>One full read of every area and point.</summary>
        public static async Task<IReadOnlyList<AreaState>> ReadAreasAsync(Mode2Client client, PanelLayout layout, ChangeTracker tracker, DateTimeOffset now, CancellationToken ct)
        {
            var session = new BoschPanelSession(client, layout, tracker);
            await session.RefreshAsync(now, ct).ConfigureAwait(false);
            return session.Areas;
        }

        /// <summary>
        /// What a door is doing, from the flags the panel reports. Trouble comes first, and a door that
        /// is letting someone through counts as that even if the panel also marks it unlocked.
        /// </summary>
        public static DoorMode ToDoorMode(DoorReading reading)
        {
            if (reading.InTrouble || reading.NotInstalled) return DoorMode.Trouble;
            if (reading.Secured) return DoorMode.Secured;
            if (reading.Cycling) return DoorMode.Cycling;
            return reading.Unlocked ? DoorMode.Unlocked : DoorMode.Locked;
        }

        /// <summary>Whether an armed area is counting down a delay, from the same code that says how it is armed.</summary>
        public static AreaDelay ToDelay(byte code) =>
            code == 0x07 || code == 0x08 ? AreaDelay.Exit
            : code == 0x05 || code == 0x06 ? AreaDelay.Entry
            : AreaDelay.None;

        /// <summary>What is wrong with the panel itself, each in a few plain words. Only what is so right now: the panel also keeps flags of things that went wrong once, long ago, and those are left out.</summary>
        public static IReadOnlyList<string> ToTroubles(SystemReading system)
        {
            var troubles = new List<string>();
            if (system.AcFailed) troubles.Add("Mains Power Failure");
            if (system.BatteryMissing) troubles.Add("Battery Missing");
            else if (system.BatteryLow) troubles.Add("Battery Low");
            if (system.PhoneLineFailed) troubles.Add("Phone Line Failure");
            if (system.ProgrammingDamaged) troubles.Add("Programming Check Failed");
            return troubles;
        }

        public static ArmState ToArmState(byte code)
        {
            switch (code)
            {
                case 0x01: // all on
                case 0x05: // all on, entry delay running
                case 0x07: // all on, exit delay running
                case 0x09: // all on, instant
                    return ArmState.AllOn;
                case 0x02: // part on, instant
                case 0x03: // part on, delay
                case 0x06: // part on, entry delay running
                case 0x08: // part on, exit delay running
                    return ArmState.PartOn;
                default:
                    return ArmState.Disarmed;
            }
        }

        public static PointStatus ToPointStatus(PointReading reading)
        {
            if (reading.InAlarm) return PointStatus.Alarm;
            if (reading.Bypassed) return PointStatus.Bypassed;
            if (reading.InTrouble || reading.IsMissing) return PointStatus.Trouble;

            // Short, open, or one of the extra resistor states: the circuit is not at rest.
            bool offNormal = reading.Electrical == 1 || reading.Electrical == 2 || reading.Electrical == 5 || reading.Electrical == 6;
            return offNormal ? PointStatus.Faulted : PointStatus.Normal;
        }
    }

    /// <summary>Carries an operator's request to a panel and puts the panel's answer into plain words.</summary>
    public static class BoschPanelCommands
    {
        public static async Task<PanelReply> SendAsync(Mode2Client client, PanelRequest request, CancellationToken ct)
        {
            if (client is null) throw new ArgumentNullException(nameof(client));
            if (request is null) throw new ArgumentNullException(nameof(request));

            try
            {
                switch (request.Action)
                {
                    case PanelAction.Bypass:
                        await client.BypassPointsAsync(request.Points, ct).ConfigureAwait(false);
                        break;
                    case PanelAction.Unbypass:
                        await client.UnbypassPointsAsync(request.Points, ct).ConfigureAwait(false);
                        break;
                    case PanelAction.SilenceBells:
                        await client.SilenceBellsAsync(request.Areas, ct).ConfigureAwait(false);
                        break;
                    case PanelAction.ResetSensors:
                        await client.ResetSensorsAsync(request.Areas, ct).ConfigureAwait(false);
                        break;
                    case PanelAction.ClearAlarmMemory:
                        await client.ClearBellsAsync(request.Areas, ct).ConfigureAwait(false);
                        break;
                    case PanelAction.OutputOn:
                    case PanelAction.OutputOff:
                        if (request.OutputNumbers.Count == 0) return PanelReply.Failed("No output was named.");
                        foreach (int output in request.OutputNumbers)
                        {
                            await client.SetOutputAsync(output, request.Action == PanelAction.OutputOn, ct).ConfigureAwait(false);
                        }

                        break;
                    case PanelAction.DoorCycle:
                    case PanelAction.DoorUnlock:
                    case PanelAction.DoorLock:
                    case PanelAction.DoorSecure:
                    case PanelAction.DoorUnsecure:
                        if (request.DoorNumbers.Count == 0) return PanelReply.Failed("No door was named.");
                        foreach (int door in request.DoorNumbers)
                        {
                            await client.SetDoorAsync(door, ToDoorCommand(request.Action), ct).ConfigureAwait(false);
                        }

                        break;
                    default:
                        // The ordinary way arms only when nothing is open, as pressing the arm key at a keypad does.
                        // Bypassing what is open is the panel's own second way of arming, used only when asked for.
                        await client.ArmAreasAsync(ToArmCommand(request.Action), request.Areas, request.BypassOpen && request.IsArming, ct).ConfigureAwait(false);
                        break;
                }

                return PanelReply.Done;
            }
            catch (Mode2RefusedException ex)
            {
                // "Cannot arm" is about the state the points are in, so the operator can be shown them.
                string why = Explain(request, ex);
                return ex.Code == CannotArm && request.IsArming ? PanelReply.NotReadyToArm(why) : PanelReply.Failed(why);
            }
            catch (Exception ex) when (ex is Mode2Exception || ex is IOException || ex is SocketException || ex is ObjectDisposedException)
            {
                return PanelReply.Failed("The panel did not answer, so it is not known whether this was done. " + ex.Message);
            }
        }

        private static ArmCommand ToArmCommand(PanelAction action)
        {
            switch (action)
            {
                case PanelAction.AllOnDelay: return ArmCommand.AllOnDelay;
                case PanelAction.AllOnInstant: return ArmCommand.AllOnInstant;
                case PanelAction.PartOnDelay: return ArmCommand.PartOnDelay;
                case PanelAction.PartOnInstant: return ArmCommand.PartOnInstant;
                case PanelAction.Disarm: return ArmCommand.Disarm;
                default: throw new ArgumentOutOfRangeException(nameof(action));
            }
        }

        private static DoorCommand ToDoorCommand(PanelAction action)
        {
            switch (action)
            {
                case PanelAction.DoorCycle: return DoorCommand.Cycle;
                case PanelAction.DoorUnlock: return DoorCommand.Unlock;
                case PanelAction.DoorLock: return DoorCommand.Lock;
                case PanelAction.DoorSecure: return DoorCommand.Secure;
                case PanelAction.DoorUnsecure: return DoorCommand.Unsecure;
                default: throw new ArgumentOutOfRangeException(nameof(action));
            }
        }

        private const byte CannotArm = 0x08;

        private static string Explain(PanelRequest request, Mode2RefusedException refusal)
        {
            PanelAction action = request.Action;
            if (request.IsAboutOutputs || request.IsAboutDoors)
            {
                string what = request.IsAboutOutputs ? "output" : "door";
                switch (refusal.Code)
                {
                    case 0x06: return "The panel's automation user is not allowed to control " + what + "s. That is set on the panel.";
                    case 0x05: return "The panel does not accept this for that " + what + ".";
                    default: return refusal.Message;
                }
            }

            bool aboutPoints = action == PanelAction.Bypass || action == PanelAction.Unbypass;
            bool bypassing = request.BypassOpen && request.IsArming;
            switch (refusal.Code)
            {
                case CannotArm:
                    return bypassing
                        ? "The panel would not arm, even bypassing what is open. A point may be set so that it cannot be bypassed, or the area may allow fewer bypassed points than are open."
                        : "The panel would not arm. A point in the area is open or bypassed.";
                case 0x06:
                    return bypassing
                        ? "The panel's automation user is not allowed to bypass points while arming. That is set on the panel."
                        : "The panel's automation user is not allowed to do this.";
                case 0x05:
                    return aboutPoints
                        ? "The panel does not accept this for that point. Some points cannot be bypassed."
                        : "The panel does not accept this for that area.";
                default:
                    return refusal.Message;
            }
        }
    }

    /// <summary>
    /// Remembers when each item was last seen to change. The first time an item is seen its time is
    /// unknown, because the panel does not say how long it has been in that state.
    /// </summary>
    public sealed class ChangeTracker
    {
        private readonly Dictionary<string, KeyValuePair<int, DateTimeOffset?>> _seen = new Dictionary<string, KeyValuePair<int, DateTimeOffset?>>();

        public DateTimeOffset? Since(string key, int state, DateTimeOffset now)
        {
            if (_seen.TryGetValue(key, out var previous))
            {
                if (previous.Key == state) return previous.Value;
                _seen[key] = new KeyValuePair<int, DateTimeOffset?>(state, now);
                return now;
            }

            _seen[key] = new KeyValuePair<int, DateTimeOffset?>(state, null);
            return null;
        }
    }

    /// <summary>
    /// Keeps one panel's state current. It connects, signs in, reads everything, and then asks the
    /// panel to announce changes by itself, so a door opening shows up at once. Everything is read
    /// again every half minute as a safety net, which also notices a connection that has gone quiet.
    /// A panel that will not announce changes is read on a short timer instead.
    /// Reconnects on its own. Stops for good if the panel rejects the passcode, so that a wrong one
    /// is never sent over and over.
    /// </summary>
    public sealed class BoschSiteFeed : ISiteFeed, IPanelCommands, Core.Programming.IPanelProgramming
    {
        private volatile Mode2Client? _live;
        private volatile PanelLayout? _liveLayout;
        private volatile Core.Programming.ProgrammingSheet? _sheet;
        private readonly SemaphoreSlim _programmingGate = new SemaphoreSlim(1, 1);
        private readonly BoschPanelSettings _settings;
        private readonly Func<string> _passcode;
        private readonly TimeSpan _pollInterval;
        private readonly TimeSpan _refreshInterval;
        private readonly Func<DateTimeOffset> _clock;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly ChangeTracker _tracker = new ChangeTracker();
        private readonly OptionalReads _optional = new OptionalReads();
        private readonly object _publishGate = new object();
        private readonly TimeSpan _programmingInterval;
        private Task? _loop;
        private PanelModel _model = PanelModel.Unknown;
        private IReadOnlyList<AreaState> _lastAreas = Array.Empty<AreaState>();
        private IReadOnlyList<OutputState>? _lastOutputs;
        private IReadOnlyList<DoorState>? _lastDoors;
        private IReadOnlyList<string>? _lastTroubles;
        private string _firmware = string.Empty;
        private PanelProgramming? _programming;
        private volatile IReadOnlyList<PanelDevice>? _devices;
        private readonly TimeSpan _deviceInterval;

        /// <param name="pollInterval">How often to read a panel that will not announce changes.</param>
        /// <param name="refreshInterval">How often to read everything again while the panel is announcing changes.</param>
        /// <param name="programmingInterval">
        /// How often to read how the panel is set up (devices, users, schedules) again. It changes
        /// rarely and takes hundreds of questions, so the default is once an hour. Zero never reads it.
        /// </param>
        /// <param name="deviceInterval">How often to ask how the known keypads and modules are doing, between full reads. Zero never asks.</param>
        public BoschSiteFeed(BoschPanelSettings settings, Func<string> passcode, TimeSpan? pollInterval = null, Func<DateTimeOffset>? clock = null, TimeSpan? refreshInterval = null,
            TimeSpan? programmingInterval = null, TimeSpan? deviceInterval = null)
        {
            _deviceInterval = deviceInterval ?? TimeSpan.FromSeconds(60);
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _passcode = passcode ?? throw new ArgumentNullException(nameof(passcode));
            _pollInterval = pollInterval ?? TimeSpan.FromSeconds(3);
            _refreshInterval = refreshInterval ?? TimeSpan.FromSeconds(30);
            _programmingInterval = programmingInterval ?? TimeSpan.FromHours(1);
            _clock = clock ?? (() => DateTimeOffset.Now);
        }

        /// <summary>The reads this panel is no longer asked for, because its connection was lost three times running while one was under way.</summary>
        public IReadOnlyList<string> LeftOut => _optional.LeftOut;

        /// <summary>Told, in plain words, when something worth an administrator's notice happens to the extra reads. May be called on any thread.</summary>
        public Action<string>? Log { get; set; }

        /// <summary>True while the panel is announcing changes by itself; false while it is being read on a timer.</summary>
        public bool LiveUpdates { get; private set; }

        /// <summary>How long changes the panel announces take to reach the clients, for the log.</summary>
        private readonly XpIntrusion.Core.Link.DelayTally _changeTiming = new XpIntrusion.Core.Link.DelayTally("Timing: changes from the panel to the clients", 1000);

        /// <summary>
        /// Logs how long a change took from the moment the panel's message arrived until it was handed
        /// to the clients: the wait before it was taken up (behind a full read of the panel, say), reading
        /// what changed, and handing it on.
        /// </summary>
        private void TimeChange(TimeSpan waited, TimeSpan read, TimeSpan handed, bool fullRead)
        {
            try
            {
                double total = (waited + read + handed).TotalMilliseconds;
                string detail = "it waited " + Core.Link.DelayTally.Text(waited.TotalMilliseconds) + ", "
                    + (fullRead ? "a full read of the panel took " : "reading the change took ") + Core.Link.DelayTally.Text(read.TotalMilliseconds)
                    + ", handing it on " + Core.Link.DelayTally.Text(handed.TotalMilliseconds);
                Action<string>? log = Log;
                foreach (string line in _changeTiming.Add(total, detail)) log?.Invoke(line);
            }
            catch (Exception)
            {
                // Timing is for the log only and never gets in the way of the panel.
            }
        }

        public SiteSnapshot Current { get; private set; } = SiteSnapshot.Empty;

        public event EventHandler<SiteSnapshot>? Changed;

        /// <summary>Why the panel is not connected, in plain words. Empty while connected.</summary>
        public string LastError { get; private set; } = string.Empty;

        /// <summary>
        /// True once the passcode is known to be unusable: the panel refused it, or it cannot be valid.
        /// The feed then stops for good, so a wrong passcode is never sent over and over.
        /// </summary>
        public bool PasscodeRejected { get; private set; }

        public void Start()
        {
            if (_loop == null) _loop = Task.Run(() => RunAsync(_stop.Token));
        }

        /// <summary>Sends an operator's request to the panel over the connection already in use.</summary>
        public Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));

            Mode2Client? client = _live;
            if (client is null || request.PanelId != _settings.Id) return Task.FromResult(PanelReply.Failed("The panel is not connected."));
            return BoschPanelCommands.SendAsync(client, request, cancellationToken);
        }

        // ---- Programming (the Workspace's tables) ------------------------------------------------------

        public Guid PanelId => _settings.Id;

        public Core.Programming.ProgrammingSchema.Limits Limits =>
            BoschProgrammingSheet.LimitsFor(_model, _liveLayout?.Areas.Count > 0 ? _liveLayout.Areas.Max() : 32);

        /// <summary>The programming as last read, with every change since worked in. Null until first read.</summary>
        public Core.Programming.ProgrammingSheet? Sheet => _sheet;

        /// <summary>Reads every programming table over the connection in use. Throws when the panel is not connected.</summary>
        public async Task<Core.Programming.ProgrammingSheet> ReadSheetAsync(CancellationToken cancellationToken)
        {
            await _programmingGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Mode2Client client = _live ?? throw new Mode2Exception("The panel is not connected.");
                PanelLayout layout = _liveLayout ?? throw new Mode2Exception("The panel is not connected.");
                Core.Programming.ProgrammingSheet sheet = await BoschProgrammingSheet.ReadAsync(client, layout, _settings.Id, Limits, _clock(), cancellationToken).ConfigureAwait(false);
                _sheet = sheet;
                return sheet;
            }
            finally
            {
                _programmingGate.Release();
            }
        }

        /// <summary>Writes one programming row over the connection in use and reads it back. This changes the panel.</summary>
        public async Task<Core.Programming.RowWriteResult> WriteRowAsync(Core.Programming.RowWrite write, CancellationToken cancellationToken)
        {
            if (write is null) throw new ArgumentNullException(nameof(write));
            await _programmingGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Mode2Client? client = _live;
                PanelLayout? layout = _liveLayout;
                if (client == null || layout == null) return Core.Programming.RowWriteResult.Refused("The panel is not connected.");
                Core.Programming.RowWriteResult result = await BoschProgrammingSheet.WriteRowAsync(client, layout, Limits, write, cancellationToken).ConfigureAwait(false);
                if (result.Refusal == null) _sheet = WithRow(_sheet, write, result.Row);
                return result;
            }
            finally
            {
                _programmingGate.Release();
            }
        }

        /// <summary>The sheet with one row as the panel now holds it (a removed user takes its cards with it; an added one gets an empty card row).</summary>
        private Core.Programming.ProgrammingSheet? WithRow(Core.Programming.ProgrammingSheet? sheet, Core.Programming.RowWrite write, Core.Programming.ProgrammingRow? row)
        {
            if (sheet == null) return null;
            var tables = sheet.Tables.ToDictionary(t => t.Key, t => t.Value);
            void Put(Core.Programming.ProgrammingTable table, int number, Core.Programming.ProgrammingRow? value)
            {
                List<Core.Programming.ProgrammingRow> rows = (tables.TryGetValue(table, out var list) ? list : Array.Empty<Core.Programming.ProgrammingRow>()).Where(r => r.Number != number).ToList();
                if (value != null) rows.Add(value);
                tables[table] = rows.OrderBy(r => r.Number).ToList();
            }

            Put(write.Table, write.Row, row);
            if (write.Table == Core.Programming.ProgrammingTable.Users && write.Kind == Core.Programming.RowWriteKind.Remove) Put(Core.Programming.ProgrammingTable.Cards, write.Row, null);
            if (write.Table == Core.Programming.ProgrammingTable.Users && write.Kind == Core.Programming.RowWriteKind.Add && tables.ContainsKey(Core.Programming.ProgrammingTable.Cards))
            {
                string cardType = tables[Core.Programming.ProgrammingTable.Cards].Select(r => r.Cell("cardType")).FirstOrDefault(t => t.Length > 0) ?? "26";
                Put(Core.Programming.ProgrammingTable.Cards, write.Row, new Core.Programming.ProgrammingRow(write.Row, new Dictionary<string, string>
                {
                    ["cardType"] = cardType, ["siteCode"] = string.Empty, ["cardNumber"] = string.Empty, ["fob"] = string.Empty,
                }));
            }

            return new Core.Programming.ProgrammingSheet(sheet.PanelId, sheet.ReadAt, tables.ToDictionary(t => t.Key, t => (IReadOnlyList<Core.Programming.ProgrammingRow>)t.Value));
        }

        public void Dispose()
        {
            _stop.Cancel();
            Changed = null;

            // Give the loop a moment to sign out of the panel before the process moves on.
            try
            {
                _loop?.Wait(TimeSpan.FromSeconds(3));
            }
            catch (AggregateException)
            {
            }
        }

        private async Task RunAsync(CancellationToken ct)
        {
            TimeSpan retry = TimeSpan.FromSeconds(2);
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    // Checked before connecting, so an entry that cannot be right is never sent to the panel.
                    string passcode = _passcode();
                    if (!Mode2Client.IsValidPasscode(passcode))
                    {
                        PasscodeRejected = true;
                        LastError = "The automation passcode must be 6 to 24 characters. Nothing was sent to the panel.";
                        Publish(ConnectionState.Offline);
                        return;
                    }

                    LiveUpdates = false;
                    Publish(ConnectionState.Connecting);
                    var options = new Mode2ConnectionOptions { Port = _settings.Port, PinnedCertificateSha256 = _settings.PinnedCertificateSha256 };
                    using (Mode2Connection connection = await Mode2Connection.ConnectAsync(_settings.Host, options, ct).ConfigureAwait(false))
                    {
                        var client = new Mode2Client(connection);
                        PanelIdentity identity = await client.IdentifyAsync(ct).ConfigureAwait(false);
                        _model = identity.Model;

                        LoginResult login = await client.SignInAsync(passcode, ct).ConfigureAwait(false);
                        if (login == LoginResult.WrongPasscode)
                        {
                            PasscodeRejected = true;
                            LastError = "The panel did not accept the automation passcode. It is not tried again until a different one is entered.";
                            Publish(ConnectionState.Offline);
                            return;
                        }

                        if (login == LoginResult.AllConnectionsInUse) throw new Mode2Exception("All of the panel's automation connections are in use.");

                        var programmingStop = new CancellationTokenSource();
                        Task programming = Task.CompletedTask;
                        try
                        {
                            PanelLayout layout = await BoschPanelReader.ReadLayoutAsync(client, ct, _optional).ConfigureAwait(false);
                            // Who did something at a keypad is told by number. The name comes from the panel's users, once they have been read.
                            var session = new BoschPanelSession(client, layout, _tracker, _optional,
                                number => _programming?.Users?.FirstOrDefault(u => u.Number == number)?.Name);

                            // Listen before reading, so a change that happens during the first read is not missed.
                            var inbox = new StatusInbox();
                            connection.StatusReceived += (s, message) => inbox.Add(message);
                            connection.Closed += (s, e) => inbox.ReportConnectionLost();
                            LiveUpdates = await client.SubscribeToChangesAsync(identity.IntegrationProtocol, ct).ConfigureAwait(false);

                            await session.RefreshAsync(_clock(), ct).ConfigureAwait(false);
                            var sinceFullRead = System.Diagnostics.Stopwatch.StartNew();
                            retry = TimeSpan.FromSeconds(2);
                            LastError = string.Empty;
                            Take(session);
                            _liveLayout = layout;
                            _live = client;
                            Publish(ConnectionState.Online);

                            // How the panel is set up is read beside the live connection, never in its way:
                            // it is hundreds of small questions, and a door opening must not wait for them.
                            if (_programmingInterval > TimeSpan.Zero)
                            {
                                programming = Task.Run(() => KeepProgrammingAsync(client, layout, programmingStop.Token));
                            }

                            while (!ct.IsCancellationRequested)
                            {
                                // For the log: how long a change the panel announced takes to reach the clients.
                                TimeSpan waited = TimeSpan.Zero;
                                bool announced = false;
                                bool fullRead = false;
                                var reading = System.Diagnostics.Stopwatch.StartNew();
                                if (LiveUpdates)
                                {
                                    TimeSpan untilFullRead = _refreshInterval - sinceFullRead.Elapsed;
                                    if (untilFullRead > TimeSpan.Zero) await inbox.WaitAsync(untilFullRead, ct).ConfigureAwait(false);
                                    if (inbox.ConnectionLost) throw new Mode2Exception("The panel closed the connection.");

                                    List<byte[]> messages = inbox.Drain();
                                    announced = messages.Count > 0;
                                    waited = inbox.LastWait;
                                    reading.Restart();
                                    if (sinceFullRead.Elapsed >= _refreshInterval)
                                    {
                                        fullRead = true;
                                        await session.RefreshAsync(_clock(), ct).ConfigureAwait(false);
                                        sinceFullRead.Restart();
                                    }
                                    else if (!await session.ApplyAsync(messages, _clock(), ct).ConfigureAwait(false))
                                    {
                                        continue;
                                    }
                                }
                                else
                                {
                                    await Task.Delay(_pollInterval, ct).ConfigureAwait(false);
                                    reading.Restart();
                                    await session.RefreshAsync(_clock(), ct).ConfigureAwait(false);
                                }

                                TimeSpan read = reading.Elapsed;
                                reading.Restart();
                                Take(session);
                                Publish(ConnectionState.Online);
                                if (announced) TimeChange(waited, read, reading.Elapsed, fullRead);
                            }
                        }
                        finally
                        {
                            _live = null;
                            _liveLayout = null;

                            // The read of the panel's set-up stops between two questions, so the one under
                            // way finishes and the sign-out below still goes over a connection in good order.
                            programmingStop.Cancel();
                            try
                            {
                                await programming.ConfigureAwait(false);
                            }
                            catch (Exception)
                            {
                                // It ended with the connection. Why the connection ended is reported by the loop itself.
                            }

                            programmingStop.Dispose();

                            // When stopping on purpose, tell the panel, so it frees the automation connection at once.
                            if (ct.IsCancellationRequested) await client.SignOutAsync(CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is Mode2Exception || ex is IOException || ex is SocketException || ex is ObjectDisposedException)
                {
                    LastError = ex.Message;
                    Publish(ConnectionState.Offline);
                }
                catch (Exception ex)
                {
                    // Anything unforeseen must still show as Offline with a reason, never as a feed that silently stopped.
                    LastError = "Unexpected problem: " + ex.Message;
                    Publish(ConnectionState.Offline);
                }

                // A read the panel can live without, under way each of the last three times the connection was lost, is not asked for again.
                foreach (string name in _optional.ConnectionEnded())
                {
                    Log?.Invoke("The connection was lost three times running while reading the panel's " + name + ". They are left out from now on, so the rest keeps working.");
                }

                try
                {
                    await Task.Delay(retry, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
            }
        }

        /// <summary>
        /// Reads how the panel is set up, now and then again every so often, for as long as this
        /// connection lasts. Nothing it runs into is allowed to disturb the live connection's own loop.
        /// </summary>
        private async Task KeepProgrammingAsync(Mode2Client client, PanelLayout layout, CancellationToken stop)
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    PanelProgramming read = await BoschProgrammingReader.ReadAsync(client, _optional, layout.Areas, () => !stop.IsCancellationRequested).ConfigureAwait(false);
                    if (stop.IsCancellationRequested || !ReferenceEquals(_live, client)) return;

                    // A part the panel would not give this time keeps what was read before, rather than going blank.
                    PanelProgramming? before = _programming;
                    _programming = before == null ? read : new PanelProgramming(
                        read.Devices ?? before.Devices, read.UserGroups ?? before.UserGroups, read.Users ?? before.Users,
                        read.AuthorityLevels ?? before.AuthorityLevels, read.Schedules ?? before.Schedules,
                        read.Firmware.Length > 0 ? read.Firmware : before.Firmware);

                    // The full read lists every device that answers. One listed before and missing now has stopped answering.
                    if (read.Devices != null) _devices = DeviceStatus.Merge(_devices, read.Devices, true, _clock());
                    Publish(ConnectionState.Online);

                    // Between full reads, the devices already known are asked how they are, so a keypad that
                    // stops answering shows within a minute rather than within the hour.
                    var sinceFull = System.Diagnostics.Stopwatch.StartNew();
                    while (!stop.IsCancellationRequested && sinceFull.Elapsed < _programmingInterval)
                    {
                        TimeSpan wait = _programmingInterval - sinceFull.Elapsed;
                        await Task.Delay(_deviceInterval > TimeSpan.Zero && _deviceInterval < wait ? _deviceInterval : wait, stop).ConfigureAwait(false);
                        if (_deviceInterval <= TimeSpan.Zero || sinceFull.Elapsed >= _programmingInterval) continue;

                        IReadOnlyList<PanelDevice>? known = _devices;
                        if (known == null || known.Count == 0) continue;
                        IReadOnlyList<PanelDevice> checkedNow = await CheckDevicesAsync(client, known, stop).ConfigureAwait(false);
                        if (stop.IsCancellationRequested || !ReferenceEquals(_live, client)) return;

                        IReadOnlyList<PanelDevice> merged = DeviceStatus.Merge(known, checkedNow, false, _clock());
                        bool changed = merged.Count != known.Count || merged.Zip(known, (a, b) => !a.SameStatus(b)).Any(x => x);
                        _devices = merged;
                        if (changed) Publish(ConnectionState.Online);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Stopped with the connection.
            }
            catch (Exception ex) when (ex is Mode2Exception || ex is IOException || ex is SocketException || ex is ObjectDisposedException)
            {
                // The connection ended under it. The loop that owns the connection reports that and connects again.
            }
            catch (Exception ex)
            {
                Log?.Invoke("Reading how the panel is set up stopped: " + ex.Message);
            }
        }

        /// <summary>
        /// Asks the panel how each known device is doing, kind by kind, eight at a time. A device the
        /// panel reports as missing has stopped answering. One it would not say anything about is left
        /// out of the answer, so it keeps the status it had.
        /// </summary>
        private static async Task<IReadOnlyList<PanelDevice>> CheckDevicesAsync(Mode2Client client, IReadOnlyList<PanelDevice> known, CancellationToken stop)
        {
            var result = new List<PanelDevice>();
            foreach (IGrouping<PanelDeviceKind, PanelDevice> kind in known.GroupBy(d => d.Kind))
            {
                stop.ThrowIfCancellationRequested();
                IReadOnlyList<ModuleReading> readings = await client.GetModuleReadingsAsync((byte)kind.Key, kind.Select(d => d.Address).ToList(), CancellationToken.None).ConfigureAwait(false);
                foreach (ModuleReading reading in readings)
                {
                    PanelDevice? device = kind.FirstOrDefault(d => d.Address == reading.Index);
                    if (device == null) continue;
                    result.Add(reading.Missing
                        ? device with { Answering = false, Tampered = false, Trouble = false, Millivolts = null }
                        : device with { Answering = true, Tampered = reading.Tampered, Trouble = reading.InTrouble, Millivolts = reading.HasVoltage ? reading.Millivolts : (int?)null });
                }
            }

            return result;
        }

        private void Take(BoschPanelSession session)
        {
            _lastAreas = session.Areas;
            _lastOutputs = session.Outputs;
            _lastDoors = session.Doors;
            _lastTroubles = session.Troubles;
            if (session.Firmware.Length > 0 && _firmware.Length == 0) _firmware = session.Firmware;
        }

        private void Publish(ConnectionState connection)
        {
            // Called from the connection's own loop and from the read of the panel's set-up, so one at a time.
            lock (_publishGate)
            {
                string problem = connection == ConnectionState.Online ? string.Empty : LastError;
                // The fuller firmware number comes with the panel's set-up; until then the shorter one it gives with its status.
                string firmware = _programming != null && _programming.Firmware.Length > 0 ? _programming.Firmware : _firmware;
                // Devices are only shown while the panel is online: offline, how they are doing is not known.
                var panel = new PanelState(_settings.Id, _settings.Name, _model, connection, _lastAreas, problem, _lastOutputs, _lastDoors, _programming,
                    connection == ConnectionState.Online ? _lastTroubles : null, firmware, connection == ConnectionState.Online ? _devices : null);
                Current = new SiteSnapshot(new[] { panel }, _clock(), false);
                Changed?.Invoke(this, Current);
            }
        }
    }
}
