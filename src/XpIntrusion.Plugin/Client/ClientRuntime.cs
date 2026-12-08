using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VideoOS.Platform;
using VideoOS.Platform.Util;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Model;
using XpIntrusion.Plugin.Link;

namespace XpIntrusion.Plugin.Client
{
    /// <summary>What the Smart Client side of the plugin shares between its parts.</summary>
    internal static class ClientRuntime
    {
        private static ISiteFeed? _feed;
        private static IEventFeed? _events;
        private static IReportSource? _reports;
        private static IEventSearch? _search;
        private static ISettingsSource? _settings;

        /// <summary>Each thing's settings (its cameras, a point's device type): the Event Server's, or made-up ones for the demo data.</summary>
        public static ISettingsSource Settings => _settings ?? throw new InvalidOperationException("The Intrusion plugin has not been started.");

        /// <summary>True while showing made-up data: settings then change only here, and the cameras offered are made up too.</summary>
        public static bool IsDemo { get; private set; }

        /// <summary>Finds events by date and time: in the Event Server's kept history, or in the made-up one for the demo data.</summary>
        public static IEventSearch EventSearch => _search ?? throw new InvalidOperationException("The Intrusion plugin has not been started.");

        /// <summary>Where reports are worked out: the Event Server, or on the spot for the demo data.</summary>
        public static IReportSource Reports => _reports ?? throw new InvalidOperationException("The Intrusion plugin has not been started.");

        /// <summary>
        /// Where the screens get panel state from: the Event Server. Made-up data is shown only when a
        /// developer has put the marker file beside the plugin, and the screens say so.
        /// </summary>
        public static ISiteFeed Feed => _feed ?? throw new InvalidOperationException("The Intrusion plugin has not been started.");

        /// <summary>The history for the Activity page, from the same place as <see cref="Feed"/>.</summary>
        public static IEventFeed Events => _events ?? throw new InvalidOperationException("The Intrusion plugin has not been started.");

        public static void Start()
        {
            if (_feed != null) return;

            string version = typeof(ClientRuntime).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
            if (DemoRequested)
            {
                var demo = new DemoSiteFeed();
                demo.Start();
                _feed = demo;

                // Three made-up months stand behind the demo site, so the reports have something to show.
                var made = new LocalEventFeed(demo, Core.Reports.DemoHistory.Events(demo.Current, DateTimeOffset.Now).Concat(DemoEvents.Build(demo.Current)).ToList());
                made.Start();
                _events = made;
                _search = new LocalEventSearch(made);
                _reports = new LocalReports(query => Core.Reports.ReportBuilder.Build(query, made.Events, demo.Current, DateTimeOffset.Now));
                _settings = new LocalSettings(DemoSettings.Build(demo.Current));
                IsDemo = true;
                PluginLog.Info(nameof(ClientRuntime), "Intrusion " + version + " started. Showing demo data, because " + Ids.DemoMarkerFile + " is beside the plugin.");
                return;
            }

            _feed = new GuardedFeed(ClientLink.Feed);
            _events = ClientLink.Events;
            _reports = ClientLink.Reports;
            _search = ClientLink.EventSearch;
            _settings = ClientLink.Settings;
            IsDemo = false;
            PluginLog.Info(nameof(ClientRuntime), "Intrusion " + version + " started. Showing what the Event Server reports.");
        }

        public static void Stop()
        {
            _events?.Dispose();
            _events = null;
            _reports = null;
            _search = null;
            _settings = null;
            _feed?.Dispose();
            _feed = null;
            ClientLink.Shutdown();
        }

        private static bool DemoRequested => Ids.MarkerPresent(Ids.DemoMarkerFile);

        /// <summary>People, Schedules, Permission Levels and Panel Groups: hidden unless <see cref="Ids.SharedPagesMarkerFile"/> is beside the plugin.</summary>
        public static bool SharedPagesShown => !IsDemo && Ids.MarkerPresent(Ids.SharedPagesMarkerFile);
    }

    /// <summary>
    /// The Event Server's site, with each action checked against the signed-in user's XProtect role
    /// before it is sent. Arming and disarming, bypassing points, controlling outputs and controlling
    /// doors are separate permissions, Intrusion's own (Roles, under Intrusion), for every panel.
    /// </summary>
    internal sealed class GuardedFeed : ISiteFeed, IPanelCommands
    {
        private readonly ISiteFeed _inner;
        private readonly IPanelCommands _commands;

        public GuardedFeed(Core.Link.RemoteSiteFeed inner)
        {
            _inner = inner;
            _commands = inner;
        }

        public SiteSnapshot Current => _inner.Current;

        public event EventHandler<SiteSnapshot>? Changed
        {
            add => _inner.Changed += value;
            remove => _inner.Changed -= value;
        }

        /// <summary>Nothing to do: the link to the Event Server starts when it is first used.</summary>
        public void Start()
        {
        }

        /// <summary>Nothing to do: the link is shared, and closes with the plugin.</summary>
        public void Dispose()
        {
        }

        public Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken)
        {
            // Each kind of action is its own permission, and arming over open points takes two. Which ones
            // is decided in one place, which the Event Server asks too when it checks for itself.
            // Intrusion's own permissions, the same for every panel: they do not depend on a panel item.
            foreach (string needed in PanelPermissions.Needed(request))
            {
                if (!IntrusionPermissions.SignedInUser(needed)) return Task.FromResult(PanelReply.Failed(PanelPermissions.Refusal(request, needed)));
            }

            return _commands.SendAsync(request, cancellationToken);
        }
    }
}
