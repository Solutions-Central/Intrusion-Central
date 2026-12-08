using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using VideoOS.Platform.AccessControl.Elements;
using VideoOS.Platform.AccessControl.Plugin;
using VideoOS.Platform.AccessControl.TypeCategories;
using XpIntrusion.Core.Access;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using XpIntrusion.Drivers.Bosch;
using XpIntrusion.Plugin.Server;

namespace XpIntrusion.Plugin.Access
{
    /// <summary>
    /// The panels in XProtect Access (the Event Server's access control framework), so their areas,
    /// points, doors, outputs and keypads are XProtect's own access control units: on the Smart Map and
    /// the classic map with a picture that follows their state, in the Access Control view, in alarms
    /// and rules, with their commands. Loaded by the Event Server from acplugin.def, from this same
    /// assembly, so it works from the panel connection the plugin already holds: a panel has only a few
    /// automation connections and a second would be one too many.
    ///
    /// Only doors are door units, so only doors take XProtect Access door licenses.
    /// </summary>
    public sealed class IntrusionAccessDefinition : ACPluginDefinition
    {
        private readonly List<ACPlugin> _plugins = new List<ACPlugin> { new IntrusionAccessPlugin() };

        public override Guid Id => new Guid("5d0b6f3e-6a8c-4f2e-9b47-1c3e8a2d9f60");

        public override string Name => "Intrusion";

        public override string Manufacturer => "Solutions Central";

        public override string VersionString => typeof(IntrusionAccessDefinition).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        public override List<ACPlugin> ACPlugins => _plugins;
    }

    internal sealed class IntrusionAccessPlugin : ACPlugin
    {
        private Image? _icon;

        /// <summary>XProtect's id for this kind of integration: its systems are listed under it.</summary>
        public static readonly Guid PluginId = new Guid("8f6a2c41-3b7d-4e95-a0c2-6d1f4b8e7a35");

        public override Guid Id => PluginId;

        public override string Name => "Intrusion Panels";

        public override Image Icon => _icon ??= PluginIcons.Panels(16);

        public override Version Version => typeof(IntrusionAccessPlugin).Assembly.GetName().Version ?? new Version(0, 1, 0);

        public override string VersionText => Version.ToString(3);

        public override void Init()
        {
        }

        public override void Close()
        {
        }

        /// <summary>Every kind of unit in every look, drawn as on the plugin's own map pictures.</summary>
        public override IEnumerable<ACIconInfo> GetIcons()
        {
            // Each in every look, and in alarm also its second picture, which it switches to and from to pulse.
            var icons = new List<ACIconInfo>();
            void Add(string key, MapItemKind kind, MapLook look, PointKind pointKind, bool module = false)
            {
                icons.Add(new ACIconInfo(key, MapIcons.Make(kind, look, pointKind, false, module)));
                if (look == MapLook.Alarm) icons.Add(new ACIconInfo(AccessModel.PulseKey(key), MapIcons.Make(kind, look, pointKind, true, module)));
            }

            foreach (MapItemKind kind in (MapItemKind[])Enum.GetValues(typeof(MapItemKind)))
            {
                foreach (MapLook look in MapIcons.Looks) Add(AccessModel.IconKey(kind, look), kind, look, PointKind.Other);
            }

            // A keypad as a keypad, any other module as a module.
            foreach (MapLook look in MapIcons.Looks)
            {
                Add(AccessModel.DeviceIconKey(new PanelDevice(PanelDeviceKind.Keypad, 1, string.Empty, true, false, false, null), look), MapItemKind.Device, look, PointKind.Other);
                Add(AccessModel.DeviceIconKey(new PanelDevice(PanelDeviceKind.DoorController, 1, string.Empty, true, false, false, null), look), MapItemKind.Device, look, PointKind.Other, true);
            }

            // A point shows what kind of device it is.
            foreach (PointKind pointKind in PointKinds.All)
            {
                foreach (MapLook look in MapIcons.Looks) Add(AccessModel.PointIconKey(pointKind, look), MapItemKind.Point, look, pointKind);
            }

            return icons;
        }

        /// <summary>
        /// The plugin's own event categories, Trouble and Restore, so every site has them for its alarm definitions (Alarm
        /// and Warning are XProtect's own). Their ids never change: XProtect makes each category's id from them.
        /// </summary>
        public override IEnumerable<ACCategoryInfo> GetCategories() => new[]
        {
            new ACCategoryInfo(Core.Alarms.IntrusionAlarms.TroubleCategoryId, "Trouble", ACCategoryInfo.ACTypes.EventType),
            new ACCategoryInfo(Core.Alarms.IntrusionAlarms.RestoreCategoryId, "Restore", ACCategoryInfo.ACTypes.EventType),
        };

        /// <summary>
        /// What the administrator enters in the Access Control wizard. XProtect shows only Required properties on
        /// the wizard's first page; Optional ones appear afterwards, in the integration's properties. So the panel's
        /// address, port and passcode are Required (the address was once Optional, which hid it from the wizard
        /// while validation still asked for it), and the list of further panels is Optional. The panel has no name
        /// of its own here: it is called what the integration is called (XProtect's Name, above these), so there is
        /// one name to enter and to change.
        /// </summary>
        public override IEnumerable<ACPropertyDefinition> GetPropertyDefinitions() => new[]
        {
            new ACPropertyDefinition(AccessPanels.AddressKey, "Address", string.Empty, ACImportance.Required, true,
                "The panel's IP address or host name.", ACValueTypes.StringType, Array.Empty<ACProperty>()),
            new ACPropertyDefinition(AccessPanels.PortKey, "Port", BoschPanelProperties.DefaultPort.ToString(CultureInfo.InvariantCulture), ACImportance.Required, true,
                "The panel's automation port. 7700 unless it was changed in the panel's programming.", ACValueTypes.IntType, Array.Empty<ACProperty>()),
            new ACPropertyDefinition(AccessPanels.PasscodeKey, "Automation Passcode", string.Empty, ACImportance.Required, true,
                "The automation passcode set in the panel's programming, 6 to 24 characters. Shared by every panel in this integration.", ACValueTypes.PasswordStringType, Array.Empty<ACProperty>()),
            new ACPropertyDefinition(AccessPanels.PanelsKey, "More Panels", string.Empty, ACImportance.Optional, true,
                "Further panels in this integration, after the one above: Name=address or Name=address:port, separated by semicolons. They share the automation passcode.", ACValueTypes.StringType, Array.Empty<ACProperty>()),
        };

        public override ACPropertyValidationResult ValidateProperties(IEnumerable<ACProperty> properties)
        {
            var values = (properties ?? Array.Empty<ACProperty>()).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.First().Value ?? string.Empty);
            string Value(string key) => values.TryGetValue(key, out string? v) ? v.Trim() : string.Empty;

            (List<XpIntrusion.Core.Config.PanelListEntry>? listed, string listProblem) = XpIntrusion.Core.Config.PanelList.Parse(Value(AccessPanels.PanelsKey));
            if (listed == null) return new ACPropertyValidationResult(AccessPanels.PanelsKey, listProblem);
            if (Value(AccessPanels.AddressKey).Length == 0) return new ACPropertyValidationResult(AccessPanels.AddressKey, "Enter the panel's address.");
            string port = Value(AccessPanels.PortKey);
            if (port.Length > 0 && (!int.TryParse(port, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1 || n > 65535))
            {
                return new ACPropertyValidationResult(AccessPanels.PortKey, "The port must be a number from 1 to 65535.");
            }

            string passcode = values.TryGetValue(AccessPanels.PasscodeKey, out string? code) ? code : string.Empty;
            if (passcode.Length < 6 || passcode.Length > 24) return new ACPropertyValidationResult(AccessPanels.PasscodeKey, "The automation passcode must be 6 to 24 characters.");
            return new ACPropertyValidationResult();
        }

        public override ACSystem GenerateAccessControlSystem() => new IntrusionAccessSystem();
    }

    internal sealed class IntrusionAccessSystem : ACSystem
    {
        private readonly AccessLink _link = new AccessLink();

        public IntrusionAccessSystem()
        {
            ConnectionManager = new Connection(_link);
            ConfigurationManager = new ConfigurationReader(_link);
            StateManager = new States(_link);
            EventManager = new Events(_link);
            CommandManager = new Commands(_link);
            var users = new PanelUsers(_link);
            CredentialHolderManager = users;
            _link.HolderOf = users.Find;
        }

        public override ACConnectionManager ConnectionManager { get; }

        public override ACConfigurationManager ConfigurationManager { get; }

        public override ACCredentialHolderManager CredentialHolderManager { get; }

        public override ACCommandManager CommandManager { get; }

        public override ACStateManager StateManager { get; }

        public override ACEventManager EventManager { get; }

        public override IEnumerable<ACExternalCommand> ExternalCommands => Array.Empty<ACExternalCommand>();

        /// <summary>The panel's settings, from the wizard. Without an address, the integration stands for every panel watched (as one made before panels were set up here does).</summary>
        public override void SetProperties(IEnumerable<ACProperty> properties)
        {
            try
            {
                _link.PanelIds = AccessPanels.Set(this, (properties ?? Array.Empty<ACProperty>()).Select(p => new KeyValuePair<string, string>(p.Key, p.Value)));
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(IntrusionAccessSystem), ex);
            }
        }

        public override void Init(ACConfiguration acConfiguration)
        {
        }

        public override void Close()
        {
            AccessPanels.Remove(this);
            _link.Dispose();
        }
    }

    /// <summary>
    /// Ties one XProtect Access system to the panels the Event Server plugin is watching. That plugin
    /// may start after this does, so the panels are looked for every couple of seconds until found.
    /// </summary>
    internal sealed class AccessLink : IDisposable
    {
        private readonly Timer _timer;
        private readonly object _gate = new object();
        private Dictionary<string, AccessUnitState> _told = new Dictionary<string, AccessUnitState>();
        private PanelHub? _hub;
        private bool _connected;

        public AccessLink()
        {
            _timer = new Timer(_ => Look(), null, Timeout.Infinite, Timeout.Infinite);
            _pulse = new Timer(_ => Pulse(), null, PulsePeriod, PulsePeriod);
        }

        /// <summary>How often something in alarm switches between its two pictures.</summary>
        private static readonly TimeSpan PulsePeriod = TimeSpan.FromMilliseconds(700);

        private readonly Timer _pulse;
        private ISiteFeed? _feed;
        private bool _phase;

        public event Action<bool>? ConnectedChanged;

        public event Action<IReadOnlyList<AccessUnitState>>? StatesChanged;

        public event Action<AccessEvent>? EventOccurred;

        /// <summary>
        /// The panels the plugin is watching. Not only once connected: XProtect asks for the configuration
        /// (the administrator's wizard) independently of Connect, often before it.
        /// </summary>
        public PanelHub? Hub => _hub ?? IntrusionEventServerPlugin.Current;

        /// <summary>The site with each point's kind of device worked in, as the Smart Client gets it; the bare panels before that is there.</summary>
        public SiteSnapshot Site => Only(IntrusionEventServerPlugin.Site?.Current ?? Hub?.Current ?? SiteSnapshot.Empty);

        /// <summary>The cardholder (one of the panel's users) an event's "by" name stands for, if any.</summary>
        public Func<Guid, string, string?>? HolderOf { get; set; }

        /// <summary>The panel this integration is for, or null when it stands for every panel.</summary>
        public IReadOnlyList<Guid>? PanelIds
        {
            get => _panelIds?.ToList();
            set => _panelIds = value == null ? null : new HashSet<Guid>(value);
        }

        private HashSet<Guid>? _panelIds;

        /// <summary>The server at the top of this integration's units: one per panel.</summary>
        public string ServerId => _panelIds == null ? AccessModel.ServerId : _panelIds.Count == 1 ? "server:" + _panelIds.First().ToString("N") : "server:panels";

        /// <summary>The site as this integration sees it: its own panel only, when it is for one.</summary>
        public SiteSnapshot Only(SiteSnapshot site)
        {
            HashSet<Guid>? mine = _panelIds;
            if (mine != null) return site with { Panels = site.Panels.Where(p => mine.Contains(p.Id)).ToList() };

            // An integration made before panels were set up one per integration stands for every panel, but
            // never for one that has its own integration now: the same door twice would take two door licenses.
            var own = new HashSet<Guid>(AccessPanels.All.Select(p => p.Id));
            return own.Count == 0 ? site : site with { Panels = site.Panels.Where(p => !own.Contains(p.Id)).ToList() };
        }

        /// <summary>Says at once whether the panels are being watched, as XProtect requires; if not yet, keeps looking.</summary>
        public void Connect()
        {
            _connected = true;
            Look();
            if (_hub == null) ConnectedChanged?.Invoke(false);
        }

        public void Disconnect()
        {
            _connected = false;
            Detach();
            ConnectedChanged?.Invoke(false);
        }

        private void Look()
        {
            if (!_connected) return;
            PanelHub? hub = IntrusionEventServerPlugin.Current;
            if (hub == null)
            {
                _timer.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
                return;
            }

            lock (_gate)
            {
                if (_hub == null)
                {
                    // The site with each point's kind of device, so a window shows as a window; the bare panels if that is not there.
                    _hub = hub;
                    _feed = (ISiteFeed?)IntrusionEventServerPlugin.Site ?? hub;
                    _feed.Changed += OnSiteChanged;
                    IntrusionEventServerPlugin.EventRaised += OnEvent;
                }
            }

            ConnectedChanged?.Invoke(true);
            OnSiteChanged(this, Site);
        }

        private void Detach()
        {
            lock (_gate)
            {
                if (_feed != null) _feed.Changed -= OnSiteChanged;
                IntrusionEventServerPlugin.EventRaised -= OnEvent;
                _feed = null;
                _hub = null;
                _told = new Dictionary<string, AccessUnitState>();
                _looked = Array.Empty<PanelState>();
                _details = NoDetails;
            }
        }

        private static readonly IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<string, string>>> NoDetails =
            new Dictionary<string, IReadOnlyList<KeyValuePair<string, string>>>();

        // Each unit's panel, area and number as of the last look, sent with its state.
        private IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<string, string>>> _details = NoDetails;

        /// <summary>A unit's panel, area and number, which XProtect's Access Control tab lists beside its state.</summary>
        public IReadOnlyList<KeyValuePair<string, string>> DetailsOf(string unitId) =>
            Volatile.Read(ref _details).TryGetValue(unitId, out IReadOnlyList<KeyValuePair<string, string>>? details) ? details : Array.Empty<KeyValuePair<string, string>>();

        // The panels this integration last looked at, and whether a look is already on its way. With one
        // integration per panel and hundreds of panels, a change on one panel must not set every other
        // integration working: each looks only when its own panel is a new object.
        private IReadOnlyList<PanelState> _looked = Array.Empty<PanelState>();
        private bool _lookQueued;

        private void OnSiteChanged(object? sender, SiteSnapshot snapshot)
        {
            IReadOnlyList<PanelState> mine = Only(snapshot).Panels;
            lock (_gate)
            {
                if (_lookQueued) return;
                if (mine.Count == _looked.Count && mine.Zip(_looked, (a, b) => ReferenceEquals(a, b)).All(same => same)) return;
                _looked = mine;
                _lookQueued = true;
            }

            // Raised while the hub holds its lock: XProtect is told on another thread. The look takes the
            // newest site when it runs, so one look covers every change that came in before it.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    List<AccessUnitState> changed;
                    lock (_gate)
                    {
                        _lookQueued = false;
                        SiteSnapshot site = Only(_feed?.Current ?? snapshot);
                        _looked = site.Panels;
                        _details = AccessModel.StateDetails(site);
                        var now = AccessModel.States(site).ToDictionary(s => s.UnitId);
                        changed = now.Values.Where(s => !_told.TryGetValue(s.UnitId, out AccessUnitState? was) || was != s).ToList();
                        _told = now;
                    }

                    if (changed.Count > 0) StatesChanged?.Invoke(changed);
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(AccessLink), ex);
                }
            });
        }

        /// <summary>
        /// A map shows a still picture for each state, so whatever is in alarm is switched between its
        /// alarm picture and its second picture, over and over, for as long as it stays in alarm. Only
        /// those units are sent anything; when nothing is in alarm nothing is sent.
        /// </summary>
        private void Pulse()
        {
            try
            {
                List<AccessUnitState> alarmed;
                lock (_gate)
                {
                    if (_hub == null) return;
                    alarmed = _told.Values.Where(AccessModel.Pulses).ToList();
                    if (alarmed.Count == 0)
                    {
                        _phase = false;
                        return;
                    }

                    _phase = !_phase;
                }

                bool second = _phase;
                StatesChanged?.Invoke(alarmed.Select(s => second ? s with { IconKey = AccessModel.PulseKey(s.IconKey) } : s).ToList());
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(AccessLink), ex);
            }
        }

        private void OnEvent(PanelEvent e)
        {
            try
            {
                if (_panelIds != null && !_panelIds.Contains(e.PanelId)) return;
                AccessEvent? access = AccessModel.EventFor(e);
                if (access == null) return;

                // Done at a keypad or with a card by one of the panel's users: the event names that cardholder.
                string? holder = HolderOf?.Invoke(e.PanelId, e.By);
                EventOccurred?.Invoke(holder == null ? access : access with { CredentialHolderId = holder });
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(AccessLink), ex);
            }
        }

        public void Dispose()
        {
            _connected = false;
            Detach();
            _timer.Dispose();
            _pulse.Dispose();
        }
    }

    internal sealed class Connection : ACConnectionManager
    {
        private readonly AccessLink _link;

        public Connection(AccessLink link)
        {
            _link = link;
            _link.ConnectedChanged += connected => FireACSystemConnectionStateChanged(connected);
        }

        public override void Connect() => _link.Connect();

        public override void Disconnect() => _link.Disconnect();
    }

    /// <summary>
    /// What units there are. XProtect asks, shows the administrator what was found, and applies it
    /// when the administrator accepts. A panel's new areas or points therefore appear in XProtect Access
    /// after an administrator refreshes the configuration in the Management Client.
    /// </summary>
    internal sealed class ConfigurationReader : ACConfigurationManager
    {
        /// <summary>
        /// The Management Client's refresh window ignores an answer that reaches it while its request to the
        /// Event Server is still on its way back, and then waits for ever ("Initiating configuration update").
        /// An answer given at once, because the panels have long been read, gets there that soon. So nothing
        /// final is given sooner than this after the request.
        /// </summary>
        private static readonly TimeSpan NoSooner = TimeSpan.FromSeconds(3);

        private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(90);

        private readonly AccessLink _link;

        // Counts requests: a request that is cancelled, or overtaken by a newer one, stops answering.
        private int _request;

        public ConfigurationReader(AccessLink link)
        {
            _link = link;
        }

        public override void StartFetchConfiguration()
        {
            int request = Interlocked.Increment(ref _request);
            PluginLog.Info(nameof(ConfigurationReader), "XProtect asked for the configuration.");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    // A panel just entered in the wizard is connected to and read first: about half a minute
                    // for its areas and points, and its keypads a little after. The wizard is told meanwhile.
                    DateTime asked = DateTime.UtcNow;
                    SiteSnapshot site = _link.Site;
                    while (DateTime.UtcNow - asked < GiveUpAfter
                        && (DateTime.UtcNow - asked < NoSooner || _link.PanelIds != null && !ReadEnough(site, _link.PanelIds.Count)))
                    {
                        if (Volatile.Read(ref _request) != request) return;
                        FireFetchConfigurationStatusChanged(new ACFetchConfigurationStatusChangedEventArgs(
                            Math.Min(0.95, (DateTime.UtcNow - asked).TotalSeconds / GiveUpAfter.TotalSeconds), Doing(site, _link.PanelIds?.Count ?? site.Panels.Count)));
                        Thread.Sleep(500);
                        site = _link.Site;
                    }

                    if (Volatile.Read(ref _request) != request) return;
                    if (site.Panels.Count == 0)
                    {
                        Fail("The panel is not being watched yet. Check the address and port in this integration's properties, and wait for the panel to connect.");
                        return;
                    }

                    if (site.Panels.Any(p => p.Connection == ConnectionState.Online && p.Areas.Count == 0) || site.Panels.All(p => p.Connection != ConnectionState.Online))
                    {
                        Fail("The panels have not been read yet. Wait until they are connected and try again.");
                        return;
                    }

                    ACConfiguration configuration = AccessConfiguration.Build(site, _link.ServerId);
                    FireFetchConfigurationStatusChanged(new ACFetchConfigurationStatusChangedEventArgs(configuration));
                    PluginLog.Info(nameof(ConfigurationReader), "Gave XProtect the configuration: "
                        + configuration.ACElements.OfType<ACUnit>().Count() + " unit(s), after " + (DateTime.UtcNow - asked).TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s.");
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(ConfigurationReader), ex);
                    FireFetchConfigurationStatusChanged(new ACFetchConfigurationStatusChangedEventArgs("Reading the panels failed: " + ex.Message));
                }
            });
        }

        private void Fail(string why)
        {
            PluginLog.Info(nameof(ConfigurationReader), "Gave XProtect no configuration: " + why);
            FireFetchConfigurationStatusChanged(new ACFetchConfigurationStatusChangedEventArgs(why));
        }

        private static string Doing(SiteSnapshot site, int expected)
        {
            PanelState? panel = site.Panels.FirstOrDefault();
            int ready = site.Panels.Count(p => p.Connection == ConnectionState.Online && p.Areas.Count > 0 && p.Devices != null);
            return expected > 1 ? "Reading the panels: " + ready + " of " + expected + " ready..."
                : panel == null ? "Starting to watch the panel..."
                : ready == 1 ? "Reading the panel's areas, points and doors..."
                : panel.Connection == ConnectionState.Online ? "Reading the panel's keypads and modules..."
                : panel.Problem.Length > 0 ? "Connecting to the panel: " + panel.Problem
                : "Connecting to the panel...";
        }

        /// <summary>Every panel of the integration is online with its areas and points, and its keypads and modules have been read.</summary>
        private static bool ReadEnough(SiteSnapshot site, int expected) =>
            site.Panels.Count >= expected && site.Panels.All(p => p.Connection == ConnectionState.Online && p.Areas.Count > 0 && p.Devices != null);

        public override void CancelFetchConfiguration()
        {
            Interlocked.Increment(ref _request);
            PluginLog.Info(nameof(ConfigurationReader), "XProtect cancelled its request for the configuration.");
        }

        public override void ApplyConfiguration(ACConfiguration acConfiguration)
        {
        }
    }

    internal sealed class States : ACStateManager
    {
        private readonly AccessLink _link;

        public States(AccessLink link)
        {
            _link = link;
            _link.StatesChanged += states => FireStatesChanged(states.Select(s => AccessConfiguration.ToState(s, _link.DetailsOf(s.UnitId))).ToList());
        }

        public override IEnumerable<ACState> GetStates(IEnumerable<string> operationableInstanceIds)
        {
            // XProtect expects an answer for every unit it asks about: one not known now is said to be not known.
            var wanted = new HashSet<string>(operationableInstanceIds ?? Array.Empty<string>());
            SiteSnapshot site = _link.Site;
            var details = AccessModel.StateDetails(site);
            var states = AccessModel.States(site).Where(s => wanted.Contains(s.UnitId))
                .Select(s => AccessConfiguration.ToState(s, details.TryGetValue(s.UnitId, out var these) ? these : Array.Empty<KeyValuePair<string, string>>())).ToList();
            foreach (string id in wanted.Where(w => w != _link.ServerId && states.All(s => s.OperationableInstanceId != w)))
            {
                states.Add(new ACState(id, new[] { AccessModel.UnknownStateId }, AccessModel.IconKey(MapItemKind.Panel, MapLook.Normal), Array.Empty<ACProperty>()));
            }

            // The server is connected while the panels are being watched.
            if (wanted.Contains(_link.ServerId))
            {
                bool watching = _link.Hub != null;
                states.Add(new ACState(_link.ServerId, new[] { watching ? AccessModel.ConnectedStateId : AccessModel.NotConnectedStateId },
                    AccessModel.IconKey(MapItemKind.Panel, watching ? MapLook.Normal : MapLook.Trouble), Array.Empty<ACProperty>()));
            }

            return states;
        }
    }

    /// <summary>
    /// Hands each recorded event to XProtect Access, in the order they happened, never on the thread that
    /// records them. What arrives within a quarter of a second goes over in one call: at hundreds of
    /// panels there can be hundreds of events a second, and one call each would be that many calls.
    /// </summary>
    internal sealed class Events : ACEventManager
    {
        private static readonly TimeSpan Gather = TimeSpan.FromMilliseconds(250);
        private const int MostAtOnce = 500;

        private readonly object _gate = new object();
        private readonly List<AccessEvent> _waiting = new List<AccessEvent>();
        private readonly Timer _timer;
        private bool _sending;

        public Events(AccessLink link)
        {
            _timer = new Timer(_ => Send(), null, Timeout.Infinite, Timeout.Infinite);
            link.EventOccurred += e =>
            {
                lock (_gate)
                {
                    _waiting.Add(e);
                    if (_waiting.Count == 1 && !_sending) _timer.Change(Gather, Timeout.InfiniteTimeSpan);
                }
            };
        }

        private void Send()
        {
            while (true)
            {
                List<AccessEvent> batch;
                lock (_gate)
                {
                    if (_waiting.Count == 0)
                    {
                        _sending = false;
                        return;
                    }

                    _sending = true;
                    batch = _waiting.Take(MostAtOnce).ToList();
                    _waiting.RemoveRange(0, batch.Count);
                }

                try
                {
                    FireEventsOccurred(batch.Select(e => new ACEvent(e.Id, e.EventTypeId, e.UnitId, e.At.UtcDateTime, e.Message, string.Empty,
                        e.CredentialHolderId == null ? Array.Empty<string>() : new[] { e.CredentialHolderId }, Array.Empty<string>(),
                        e.Details == null ? Array.Empty<ACProperty>() : e.Details.Select(d => new ACProperty(d.Key, d.Value)).ToArray())).ToList());
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(Events), ex);
                }
            }
        }
    }

    /// <summary>
    /// An operator's command from the Access Control view, a map or a rule. XProtect has already
    /// checked the operator's access control permissions. It is carried out exactly as the Workspace's
    /// action of the same name, recorded under the operator's name, and answered once the panel has.
    /// </summary>
    internal sealed class Commands : ACCommandManager
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
        private readonly AccessLink _link;

        public Commands(AccessLink link)
        {
            _link = link;
        }

        public override ACCommandResult ExecuteCommand(string operationableInstanceId, string commandTypeId) =>
            ExecuteCommand(operationableInstanceId, commandTypeId, "XProtect Access");

        public override ACCommandResult ExecuteCommand(string operationableInstanceId, string commandTypeId, string vmsUsername)
        {
            PanelHub? hub = _link.Hub;
            if (hub == null) return new ACCommandResult(false, "The panels are not being watched right now.");

            (PanelRequest? request, string refusal) = AccessModel.Command(hub.Current, operationableInstanceId, commandTypeId);
            string what = "Access: " + commandTypeId + " on " + Describe(operationableInstanceId);
            if (request == null)
            {
                PluginLog.Info(nameof(Commands), what + ": not sent. " + refusal);
                return new ACCommandResult(false, refusal);
            }

            string user = string.IsNullOrWhiteSpace(vmsUsername) ? "XProtect Access" : vmsUsername;
            string id = Guid.NewGuid().ToString("N");
            ActionLedger? ledger = IntrusionEventServerPlugin.Ledger;
            try
            {
                ledger?.Asked(id, request, user, DateTimeOffset.Now);
                using (var patience = new CancellationTokenSource(Patience))
                {
                    PanelReply reply = hub.SendAsync(request, patience.Token).GetAwaiter().GetResult();
                    if (!reply.Succeeded) ledger?.NotDone(id);
                    PluginLog.Info(nameof(Commands), what + ": " + (reply.Succeeded ? "done." : "not done. " + reply.Message));
                    return reply.Succeeded ? new ACCommandResult(true) : new ACCommandResult(false, reply.Message);
                }
            }
            catch (Exception ex)
            {
                ledger?.NotDone(id);
                PluginLog.Info(nameof(Commands), what + ": not done. " + ex.Message);
                return new ACCommandResult(false, "The panel did not answer.");
            }
        }

        /// <summary>By kind, panel id and number only: names stay out of the log.</summary>
        private static string Describe(string unitId)
        {
            string[] parts = (unitId ?? string.Empty).Split(':');
            string kind = parts.Length == 0 ? "?" : parts[0] == "a" ? (parts.Length == 4 ? "point" : "area") : parts[0] == "d" ? "door" : parts[0] == "o" ? "output" : parts[0] == "v" ? "device" : "panel";
            return kind + " " + (parts.Length > 2 ? parts[parts.Length - 1] : string.Empty) + " on panel " + (parts.Length > 1 ? parts[1] : "?");
        }
    }

    /// <summary>
    /// The panel's own users, as XProtect Access cardholders: found by name or number in the Smart
    /// Client's Access Control view, with their user group and authority by area. Read only: the panel's
    /// programming is changed at a keypad or in RPS. Never a passcode: the panel's users are read
    /// without it (see BoschProgrammingReader).
    /// </summary>
    internal sealed class PanelUsers : ACCredentialHolderManager
    {
        private readonly AccessLink _link;

        public PanelUsers(AccessLink link)
        {
            _link = link;
        }

        public override bool CredentialHolderSearchSupported => true;

        public override bool CredentialHolderImageOverrideEnabled => false;

        public static string IdOf(PanelState panel, PanelUser user) => "user:" + panel.Id.ToString("N") + ":" + user.Number.ToString(CultureInfo.InvariantCulture);

        private IEnumerable<(PanelState Panel, PanelUser User)> Users() =>
            _link.Site.Panels.SelectMany(p => (p.Programming?.Users ?? Array.Empty<PanelUser>()).Select(u => (p, u)));

        private static string NameOf(PanelUser user) =>
            "User " + user.Number.ToString(CultureInfo.InvariantCulture) + (string.IsNullOrWhiteSpace(user.Name) ? string.Empty : " · " + user.Name.Trim());

        private static string GroupOf(PanelState panel, PanelUser user)
        {
            PanelUserGroup? group = panel.Programming?.UserGroups?.FirstOrDefault(g => g.Number == user.Group);
            return user.Group == 0 ? "No User Group" : PanelProgramming.GroupName(group ?? new PanelUserGroup(user.Group, string.Empty));
        }

        public override ACCredentialHolder GetCredentialHolder(string credentialHolderId)
        {
            foreach ((PanelState panel, PanelUser user) in Users())
            {
                if (IdOf(panel, user) != credentialHolderId) continue;

                Dictionary<int, string> levels = (panel.Programming?.AuthorityLevels ?? Array.Empty<PanelAuthorityLevel>()).ToDictionary(l => l.Number, l => l.Name);
                var properties = new List<ACProperty>
                {
                    new ACProperty("User Number", user.Number.ToString(CultureInfo.InvariantCulture)),
                    new ACProperty("User Group", GroupOf(panel, user)),
                    new ACProperty("Panel", panel.Name),
                };
                foreach (KeyValuePair<int, int> area in user.Authority)
                {
                    string level = levels.TryGetValue(area.Value, out string? n) && !string.IsNullOrWhiteSpace(n) ? n : "Level " + area.Value.ToString(CultureInfo.InvariantCulture);
                    properties.Add(new ACProperty("Area " + area.Key.ToString(CultureInfo.InvariantCulture), level));
                }

                return new ACCredentialHolder(credentialHolderId, NameOf(user), new[] { GroupOf(panel, user) }, null!, properties);
            }

            return null!;
        }

        public override ACCredentialHolderSearchResults SearchCredentialHolders(string searchString, int searchLimit)
        {
            string find = (searchString ?? string.Empty).Trim();
            var found = Users()
                .Where(x => find.Length == 0 || NameOf(x.User).IndexOf(find, StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(x => new ACCredentialHolderSearchResult(IdOf(x.Panel, x.User), NameOf(x.User), new[] { GroupOf(x.Panel, x.User) }))
                .ToList();
            int limit = searchLimit > 0 ? searchLimit : int.MaxValue;
            return new ACCredentialHolderSearchResults(found.Take(limit).ToList(), found.Count > limit);
        }

        /// <summary>The cardholder an event's "by" name stands for, when it is one of the panel's own users.</summary>
        public string? Find(Guid panelId, string by)
        {
            if (string.IsNullOrWhiteSpace(by)) return null;
            foreach ((PanelState panel, PanelUser user) in Users())
            {
                if (panel.Id == panelId && string.Equals(user.Name?.Trim(), by.Trim(), StringComparison.OrdinalIgnoreCase)) return IdOf(panel, user);
            }

            return null;
        }
    }

    /// <summary>Turns the model into the access control framework's own types.</summary>
    internal static class AccessConfiguration
    {
        /// <summary>A unit's state, with its panel, area and number for the Access Control tab to list beside it.</summary>
        public static ACState ToState(AccessUnitState state, IReadOnlyList<KeyValuePair<string, string>> details) =>
            new ACState(state.UnitId, new[] { state.StateTypeId }, state.IconKey, details.Select(d => new ACProperty(d.Key, d.Value)).ToArray());

        public static ACConfiguration Build(SiteSnapshot site) => Build(site, AccessModel.ServerId);

        /// <summary>How an event type declares its category to XProtect Access: XProtect's own key, or the plugin's category id.</summary>
        internal static string EventCategoryKey(PanelEventKind kind)
        {
            switch (Core.Alarms.IntrusionAlarms.CategoryOf(kind))
            {
                case Core.Alarms.EventCategory.Alarm: return ACBuiltInEventTypeCategories.Alarm;
                case Core.Alarms.EventCategory.Warning: return ACBuiltInEventTypeCategories.Warning;
                case Core.Alarms.EventCategory.Trouble: return Core.Alarms.IntrusionAlarms.TroubleCategoryId;
                case Core.Alarms.EventCategory.Restore: return Core.Alarms.IntrusionAlarms.RestoreCategoryId;
                default: return string.Empty;
            }
        }

        public static ACConfiguration Build(SiteSnapshot site, string serverId)
        {
            var elements = new List<ACElement>();
            var none = Array.Empty<ACProperty>();
            string[] NoCategories() => Array.Empty<string>();
            string[] Category(string category) => category.Length == 0 ? NoCategories() : new[] { category };

            // Kinds of state, command and event, each once.
            elements.Add(new ACStateType(AccessModel.UnknownStateId, AccessModel.Unknown.Name, AccessModel.IconKey(MapItemKind.Panel, MapLook.Normal), none, Category(AccessModel.Unknown.Category)));
            elements.Add(new ACStateType(AccessModel.ConnectedStateId, "Connected", AccessModel.IconKey(MapItemKind.Panel, MapLook.Normal), none, new[] { "ServerStatusConnectionConnected" }));
            elements.Add(new ACStateType(AccessModel.NotConnectedStateId, "Not Connected", AccessModel.IconKey(MapItemKind.Panel, MapLook.Trouble), none, new[] { "ServerStatusConnectionNotConnected" }));

            foreach (AccessUnitType type in AccessModel.UnitTypes)
            {
                foreach (AccessStateType state in type.States) elements.Add(new ACStateType(state.Id, state.Name, AccessModel.IconKey(type.Kind, state.Look), none, Category(state.Category)));
                foreach (AccessCommandType command in type.Commands) elements.Add(new ACCommandType(command.Id, command.Name, AccessModel.IconKey(type.Kind, MapLook.Normal), none, NoCategories(), command.Order));
                foreach (PanelEventKind kind in type.Events)
                {
                    // Each kind in the category the user chose (2026-12-08), which the panel's alarm definitions are triggered by.
                    EventCatalog.Entry entry = EventCatalog.Of(kind);
                    elements.Add(new ACEventType(AccessModel.EventTypeId(kind), entry.Name, AccessModel.IconKey(type.Kind, MapLook.Normal), none, Category(EventCategoryKey(kind))));
                }

                elements.Add(new ACUnitType(type.Id, type.Name, AccessModel.IconKey(type.Kind, MapLook.Normal), none,
                    type.IsDoor ? new[] { "Door" } : NoCategories(),
                    type.States.Select(s => s.Id).Concat(new[] { AccessModel.UnknownStateId }),
                    type.Commands.Select(c => c.Id),
                    type.Events.Select(AccessModel.EventTypeId)));
            }

            // The server stands for every panel together: one Access Control system for all of them.
            elements.Add(new ACServerType(AccessModel.ServerTypeId, AccessModel.ServerName, AccessModel.IconKey(MapItemKind.Panel, MapLook.Normal), none, NoCategories(),
                new[] { AccessModel.ConnectedStateId, AccessModel.NotConnectedStateId }, Array.Empty<string>(), Array.Empty<string>()));
            elements.Add(new ACServer(serverId, site.Panels.Count == 1 ? site.Panels[0].Name : AccessModel.ServerName, AccessModel.IconKey(MapItemKind.Panel, MapLook.Normal), none, AccessModel.ServerTypeId));

            Dictionary<string, AccessUnitType> types = AccessModel.UnitTypes.ToDictionary(t => t.Id);
            foreach (AccessUnit unit in AccessModel.Units(site))
            {
                // No position: operators place units on the Smart Map themselves. The details (the plain name, the
                // number, the area) are what XProtect shows beside the unit; its name keeps the number for the tree.
                IEnumerable<ACProperty> details = unit.Details == null ? none : unit.Details.Select(d => new ACProperty(d.Key, d.Value)).ToList();
                elements.Add(new ACUnit(unit.Id, unit.Name, unit.IconKey.Length > 0 ? unit.IconKey : AccessModel.IconKey(types[unit.TypeId].Kind, MapLook.Normal), details, unit.TypeId, unit.ParentId.Length == 0 ? null : unit.ParentId));
            }

            return ACConfiguration.CreateACConfiguration(DateTime.UtcNow, elements);
        }
    }
}
