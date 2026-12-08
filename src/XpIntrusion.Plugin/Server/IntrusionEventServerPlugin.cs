using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using VideoOS.Platform;
using VideoOS.Platform.Background;
using VideoOS.Platform.Messaging;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using XpIntrusion.Drivers.Bosch;
using XpIntrusion.Plugin.Link;

namespace XpIntrusion.Plugin.Server
{
    /// <summary>
    /// Runs inside the XProtect Event Server for as long as it runs. It is the only part that talks to the
    /// panels: a panel has few automation connections, so there is one per panel however many clients are
    /// open, and the panels stay watched when nobody is signed in. The panels are set up as XProtect
    /// Access integrations (see Access.AccessPanels); this watches them, keeps their history, answers the
    /// Smart Client's Intrusion tab, and hands what happens to XProtect Access.
    /// </summary>
    internal sealed class IntrusionEventServerPlugin : BackgroundPlugin
    {
        private ServerKeyStore? _keys;
        private PanelHub? _hub;
        private SettingsLinkServer? _thingSettings;
        private ProgrammingLinkServer? _programming;
        private SharedProgrammingHost? _shared;
        private PointKindFeed? _site;
        private MipChannel? _channel;
        private SiteLinkServer? _server;
        private EventLinkServer? _events;
        private ReportLinkServer? _reports;
        private FileEventStore? _kept;
        private volatile bool _closing;
        private SenderDirectory? _senders;
        private ResponseKeeper? _responses;
        private AlarmDefinitionKeeper? _definitions;
        private AccessDirectoryReader? _directory;
        private AlarmToolsPublisher? _alarmTools;
        private RecordingRuleKeeper? _recordingRules;
        private RecordingLinkServer? _recordingLink;
        private object? _configReceiver;
        private Timer? _reloadTimer;

        // Once a minute, the line about motion detectors when it says something new: how many there are, how each was
        // recognised, and how many keep their Faulted events. Counts only.
        private Timer? _motionTimer;
        private string _motionLine = string.Empty;
        private Dictionary<Guid, ConnectionState> _lastStates = new Dictionary<Guid, ConnectionState>();
        private string _settings = string.Empty;
        private readonly HashSet<Guid> _setUpLogged = new HashSet<Guid>();

        public override Guid Id => Ids.EventServerPlugin;

        public override string Name => "Intrusion Panel Service";

        public override List<EnvironmentType> TargetEnvironments => new List<EnvironmentType> { EnvironmentType.Service };

        /// <summary>The running hub. Null outside the Event Server.</summary>
        public static PanelHub? Current { get; private set; }

        /// <summary>What was asked of the panels in the last minute and by whom, for naming the changes that follow. Null outside the Event Server.</summary>
        public static ActionLedger? Ledger { get; private set; }

        /// <summary>The site as clients get it: with each point's kind of device worked in. Null outside the Event Server.</summary>
        public static ISiteFeed? Site { get; private set; }

        /// <summary>Each event as it is recorded, numbered and named, for XProtect Access. Raised on the recording thread: handlers return at once.</summary>
        public static event Action<PanelEvent>? EventRaised;

        public override void Init()
        {
            try
            {
                // This server's key: clients seal new user passcodes for it (programming and shared programming).
                _keys = ServerKeyStore.LoadOrCreate();

                // What versions before 2026-11-20 left in XProtect's configuration (Intrusion Panels items under
                // Devices) is removed in the background; nothing reads it any more.
                System.Threading.Tasks.Task.Run(OldItemsCleanup.Run);

                _hub = new PanelHub();
                _hub.Changed += OnSiteChanged;
                Current = _hub;

                _channel = new MipChannel(LinkIds.SnapshotRequest, LinkIds.CommandRequest, LinkIds.EventsRequest,
                    ReportLinkIds.Request, LinkIds.OlderEventsRequest, LinkIds.EventSearchRequest, SettingsLinkIds.Request, SettingsLinkIds.Change,
                    ProgrammingLinkIds.SheetRequest, ProgrammingLinkIds.Change, ProgrammingLinkIds.Discover, ProgrammingLinkIds.KeyRequest,
                    SharedLinkIds.Get, SharedLinkIds.Save, SharedLinkIds.Preview, SharedLinkIds.SyncRequest, SharedLinkIds.Answer,
                    RecordingLinkIds.Request);
                _channel.Start();

                // What operators ask the panels to do is remembered for a minute, so the change a panel
                // then reports is kept with the name of who asked for it.
                var ledger = new ActionLedger();
                Ledger = ledger;

                // The Event Server checks for itself that whoever sent an action may do it. Until it is
                // told to enforce, it only writes down what it would have decided.
                PermissionGate? permissions = PermissionCheck.Start(Log, out _senders);

                // Each thing's settings (its cameras, a point's device type): kept here, edited from the Smart
                // Client's Workspace by those whose role allows Configure.
                SettingsLinkServer thingSettings = ThingSettingsHost.Start(_channel, _senders, Log);
                _thingSettings = thingSettings;

                // What clients are sent is the site with each point's kind of device worked in: the one chosen,
                // or a careful guess from its name.
                _site = new PointKindFeed(_hub, panel => thingSettings.Current.KindsFor(panel));
                Site = _site;
                thingSettings.Changed += (s, e) =>
                {
                    _site?.Refresh();
                    _motionTimer?.Change(TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(1));
                };
                _motionTimer = new Timer(_ => LogMotionDetectors(thingSettings), null, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1));

                // The panels' programming for the Workspace's tables: read and changed over the connections
                // already open, by roles that allow Configure, every edit written down with who made it.
                var gates = new Core.Programming.PanelWriteGates();
                _programming = ProgrammingHost.Start(_channel, _hub, thingSettings, _senders, _keys, Log, gates);

                // Programming shared across panels (people, access profiles, schedules, holiday calendars), kept here
                // and written to every panel it applies to, through the same one-at-a-time gate per panel. Off
                // unless the marker file is beside the plugin: then nothing saved before is written to any panel.
                if (Ids.MarkerPresent(Ids.SharedPagesMarkerFile))
                {
                    _shared = SharedProgrammingHost.Start(_channel, _hub, _senders, _keys, gates, Log);
                }
                else
                {
                    PluginLog.Info(nameof(IntrusionEventServerPlugin), "Shared programming is off: " + Ids.SharedPagesMarkerFile + " is not beside the plugin.");
                }

                // With hundreds of panels changes come several a second: they go out together, at most four times a second.
                _server = new SiteLinkServer(_site, _hub, _channel, Log, ledger, permissions: permissions, sendEvery: TimeSpan.FromMilliseconds(250));
                _server.Start();

                // The history of what happened: kept on this server, sent to clients, and raised in XProtect Access.
                var kept = new FileEventStore(System.IO.Path.Combine(DataFolder.Path, "events"));
                _kept = kept;
                var history = new EventHistory(kept, log: Log);

                // Days kept before there were indexes and rollups get them now, oldest first, out of the way of everything else.
                var indexing = new Thread(() =>
                {
                    try
                    {
                        int days = kept.IndexOldDays(() => !_closing);
                        PluginLog.Info(nameof(IntrusionEventServerPlugin), "History indexed: " + days + " day(s).");
                    }
                    catch (Exception ex)
                    {
                        PluginLog.Error("Indexing the history", ex);
                    }
                })
                { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Intrusion history index" };
                indexing.Start();

                // Reports are worked out here, for whichever client asks: from each day's rollup, not from every event.
                PanelHub hub = _hub;
                _reports = new ReportLinkServer(
                    (query, now) => Core.Reports.ReportBuilder.Build(query, kept.ReportFacts(query, now), hub.Current, now),
                    _channel, log: Log);
                _reports.Start();

                // Each panel's name and its parts' cameras, as its XProtect Access integration has them: the
                // integration's name, and the cameras associated with each unit in the Management Client.
                _directory = new AccessDirectoryReader(thingSettings);

                // For Alarm Tools in every Smart Client, by XProtect's unit ids: the same cameras (the Smart Client
                // cannot read an Access Control unit's associated cameras itself) and the Panel and Area columns.
                AccessDirectoryReader unitSource = _directory;
                PanelHub siteSource = _hub;
                _alarmTools = new AlarmToolsPublisher(() => unitSource.Latest, () => siteSource.Current, Access.IntrusionAccessPlugin.PluginId);

                // Each panel's XProtect alarm definitions, made when it comes online and kept in step with its units: from
                // then on XProtect raises those alarms itself, and the plugin's own alarms for the same kinds stay off.
                AccessDirectoryReader directory = _directory!;
                AlarmDefinitionKeeper? definitions = null;
                try
                {
                    definitions = new AlarmDefinitionKeeper(_hub, () => directory.Latest, Access.IntrusionAccessPlugin.PluginId, (text, ex) =>
                    {
                        if (ex != null) PluginLog.Error(nameof(AlarmDefinitionKeeper), new InvalidOperationException(text, ex));
                        else PluginLog.Info(nameof(AlarmDefinitionKeeper), text);
                    });
                    directory.UnitsChanged += (s, e) => definitions.Soon();
                    _definitions = definitions;
                }
                catch (Exception ex)
                {
                    PluginLog.Error("Alarm definitions could not be started; the plugin raises its own alarms", ex);
                }

                // XProtect's recording rules the Management Client's Recording Rules tab makes: one per kind of event, for every
                // Intrusion panel. Where one is on, XProtect records for itself and the plugin's own recording leaves it alone.
                RecordingRuleKeeper? recordingRules = null;
                try
                {
                    recordingRules = new RecordingRuleKeeper(() => directory.Latest, Access.IntrusionAccessPlugin.PluginId, (text, ex) =>
                    {
                        if (ex != null) PluginLog.Error(nameof(RecordingRuleKeeper), new InvalidOperationException(text, ex));
                        else PluginLog.Info(nameof(RecordingRuleKeeper), text);
                    });
                    directory.UnitsChanged += (s, e) => recordingRules.Soon();
                    _recordingRules = recordingRules;
                    RecordingRuleKeeper keeper = recordingRules;
                    _recordingLink = new RecordingLinkServer(_channel, keeper.SourcesNow, Log);
                }
                catch (Exception ex)
                {
                    PluginLog.Error("Recording rules could not be followed; the plugin records for itself", ex);
                }

                // Alarms and recording for each event, as responses.txt says (written with defaults the first time).
                ResponseKeeper responses = new ResponseKeeper(() => thingSettings.Current, Log, definitions == null ? null : (Func<PanelEvent, bool>)definitions.HandedOver,
                    recordingRules == null ? null : (Func<PanelEvent, bool>)recordingRules.RecordedByXProtect);
                _responses = responses;

                // A point's Faulted and Restored events are left out where they are not kept (motion detectors, unless
                // turned on in the Management Client), before they are recorded, sent to clients or raised in XProtect.
                _events = new EventLinkServer(_hub, history, _channel, log: Log, ledger: ledger, archive: kept,
                    filter: (found, before, after) => FaultedEvents.Filter(found, before, after, thingSettings.Current), raised: e =>
                {
                    responses.Handle(e);

                    // XProtect Access raises it on the panel part's own access control unit.
                    try
                    {
                        EventRaised?.Invoke(e);
                    }
                    catch (Exception ex)
                    {
                        PluginLog.Error("Access", ex);
                    }
                });
                _events.Start();

                List<PanelSource> panels = LoadPanels();
                _settings = Describe(panels);
                _hub.Configure(panels);

                // Reload when configuration changes. Several changes often arrive together, so wait a moment and reload once.
                _reloadTimer = new Timer(_ => Reload(), null, Timeout.Infinite, Timeout.Infinite);
                _configReceiver = EnvironmentManager.Instance.RegisterReceiver(OnConfigurationChanged, new MessageIdFilter(MessageId.Server.ConfigurationChangedIndication));

                // Panels set up as XProtect Access integrations come and go as their integrations are made,
                // changed and removed. Taken at once: the wizard is waiting for the panel to be read.
                Access.AccessPanels.Changed += OnAccessPanelsChanged;
                PluginLog.Info(nameof(IntrusionEventServerPlugin), "Started with " + _hub.Current.Panels.Count + " panel(s).");
            }
            catch (Exception ex)
            {
                // Never take the Event Server down with the plugin.
                PluginLog.Error(nameof(Init), ex);
            }
        }

        /// <summary>Writes the motion detectors' line to the log when it differs from the last one written. Only once a panel has been read.</summary>
        private void LogMotionDetectors(SettingsLinkServer settings)
        {
            try
            {
                SiteSnapshot? site = _hub?.Current;
                if (_closing || site == null || !site.Panels.Any(p => p.Connection == ConnectionState.Online)) return;
                string line = PointRecognition.Summary(site, settings.Current);
                if (line == _motionLine) return;
                _motionLine = line;
                PluginLog.Info(nameof(IntrusionEventServerPlugin), line + ".");
            }
            catch (Exception ex)
            {
                PluginLog.Error("Counting motion detectors", ex);
            }
        }

        public override void Close()
        {
            try
            {
                _closing = true;
                if (_configReceiver != null) EnvironmentManager.Instance.UnRegisterReceiver(_configReceiver);
                Access.AccessPanels.Changed -= OnAccessPanelsChanged;
                _reloadTimer?.Dispose();
                _motionTimer?.Dispose();
                _recordingLink?.Dispose();
                _recordingRules?.Dispose();
                _alarmTools?.Dispose();
                _directory?.Dispose();
                _server?.Dispose();
                _thingSettings?.Dispose();
                _programming?.Dispose();
                _shared?.Dispose();
                _site?.Dispose();
                _events?.Dispose();
                _responses?.Dispose();
                _definitions?.Dispose();
                _reports?.Dispose();

                // The open days' files are let go of, every line of them on disk.
                _kept?.Dispose();
                _senders?.Dispose();
                _channel?.Dispose();

                // Signs out of every panel, so their automation connections are free at once.
                _hub?.Dispose();
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(Close), ex);
            }
            finally
            {
                Current = null;
                Ledger = null;
                Site = null;
            }
        }

        private static void Log(string text, Exception? ex)
        {
            if (ex != null) PluginLog.Error("Link", new InvalidOperationException(text, ex));
            else PluginLog.Info("Link", text);
        }

        private void OnAccessPanelsChanged(object? sender, EventArgs e)
        {
            _reloadTimer?.Change(TimeSpan.FromMilliseconds(200), Timeout.InfiniteTimeSpan);
            _directory?.Soon();
        }

        private object? OnConfigurationChanged(Message message, FQID destination, FQID sender)
        {
            _reloadTimer?.Change(TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);

            // An integration may have been renamed, or cameras associated with its units.
            _directory?.Soon();
            return null;
        }

        private void Reload()
        {
            try
            {
                List<PanelSource> panels = LoadPanels();
                _hub?.Configure(panels);
                _site?.Refresh();

                // XProtect announces every configuration change, most of them about something else.
                // Only a change to the panels themselves is worth a line in the log.
                string settings = Describe(panels);
                if (settings != _settings)
                {
                    _settings = settings;
                    PluginLog.Info(nameof(IntrusionEventServerPlugin), "Panel settings changed. Now " + panels.Count + " panel(s).");
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(Reload), ex);
            }
        }

        /// <summary>Everything about the configured panels that matters, for telling a real change from none.</summary>
        private static string Describe(List<PanelSource> panels) =>
            string.Join("\n", panels.Select(p => p.Id.ToString("N") + "|" + p.Name + "|" + p.ConnectionKey + "|" + p.Problem));

        /// <summary>
        /// Every panel to watch: those set up as XProtect Access integrations (Management Client, Access
        /// Control, Intrusion Panels), and nothing else. Panels set up the older way, as items under Devices,
        /// are no longer read; OldItemsCleanup removes what is left of them.
        /// </summary>
        private static List<PanelSource> LoadPanels() => new List<PanelSource>(Access.AccessPanels.All);

        /// <summary>One line in the log each time a panel connects, disconnects or is first read. Counts and ids only: names stay out of it.</summary>
        private void OnSiteChanged(object? sender, SiteSnapshot snapshot)
        {
            var lines = new List<string>();
            foreach (PanelState panel in snapshot.Panels)
            {
                PanelProgramming? read = panel.Programming;
                if (read == null || !_setUpLogged.Add(panel.Id)) continue;

                string Count<T>(IReadOnlyList<T>? list, string what) => (list == null ? "no answer for" : list.Count.ToString()) + " " + what;
                lines.Add("Panel " + panel.Id.ToString("D") + ": set-up read. " + Count(read.Devices, "device(s)") + ", " + Count(read.UserGroups, "user group(s)") + ", "
                    + Count(read.Users, "user(s)") + ", " + Count(read.AuthorityLevels, "authority level(s)") + ", " + Count(read.Schedules, "schedule(s) set up") + ", "
                    + (panel.Doors == null ? "no answer for" : panel.Doors.Count.ToString()) + " door(s), " + (panel.Outputs == null ? "no answer for" : panel.Outputs.Count.ToString()) + " output(s)"
                    + (read.Firmware.Length > 0 ? ", firmware " + read.Firmware : string.Empty) + ".");
            }

            Dictionary<Guid, ConnectionState> now = snapshot.Panels.ToDictionary(p => p.Id, p => p.Connection);
            List<Guid> changed = now.Where(p => !_lastStates.TryGetValue(p.Key, out ConnectionState old) || old != p.Value).Select(p => p.Key).ToList();
            _lastStates = now;
            lines.AddRange(snapshot.Panels.Where(p => changed.Contains(p.Id))
                .Select(p => "Panel " + p.Id.ToString("D") + ": " + p.Connection
                    + (p.Connection == ConnectionState.Online
                        ? ", " + p.Model + ", " + p.Areas.Count + " area(s), " + p.Areas.Sum(a => a.PointCount) + " point(s)."
                        : p.Problem.Length > 0 ? ". " + p.Problem : ".")));

            // The hub raises this while it holds its lock: the log is written from another thread.
            if (lines.Count > 0) ThreadPool.QueueUserWorkItem(_ => { foreach (string line in lines) PluginLog.Info(nameof(IntrusionEventServerPlugin), line); });
        }
    }
}
