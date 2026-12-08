using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using VideoOS.Platform;
using VideoOS.Platform.Login;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Text;

namespace XpIntrusion.Plugin.Link
{
    /// <summary>
    /// The one connection a Smart Client or Management Client has to the Event Server part of the plugin.
    /// Created the first time it is needed and shared by everything in that client.
    /// </summary>
    internal static class ClientLink
    {
        private static readonly object Gate = new object();
        private static readonly ConcurrentDictionary<string, TaskCompletionSource<string?>> KeyWaiters = new ConcurrentDictionary<string, TaskCompletionSource<string?>>();
        private static MipChannel? _channel;

        /// <summary>
        /// What everything sends through: the bus itself, or in the Management Client the bus used only from the window
        /// thread (<see cref="ManagementClientThread"/>).
        /// </summary>
        private static IRestorableChannel? _link;
        private static HostThreadChannel? _hostLink;
        private static int _uses;
        private static Timer? _idle;

        /// <summary>In the Management Client the link stops this long after the last Intrusion Events page or tree look let go of it.</summary>
        private static readonly TimeSpan IdleStop = TimeSpan.FromSeconds(60);

        private static RemoteSiteFeed? _feed;
        private static RemoteEventFeed? _events;
        private static RemoteReports? _reports;
        private static RemoteEventSearch? _search;
        private static RemoteSettings? _settings;
        private static RemoteProgramming? _programming;
        private static RemoteSharedProgramming? _shared;
        private static RemoteRecordingSources? _recording;

        /// <summary>
        /// Where XProtect recording rules can come from (the Intrusion Access Control systems and their units), asked of
        /// the Event Server by the Management Client's Recording Rules tab.
        /// </summary>
        public static RemoteRecordingSources RecordingSources
        {
            get
            {
                _ = Feed;
                lock (Gate)
                {
                    if (_recording == null) _recording = new RemoteRecordingSources(_link!);
                    return _recording;
                }
            }
        }

        /// <summary>
        /// The panels' programming for the Workspace's tables (IProgrammingService), over the Event Server.
        /// Changing it needs the Configure permission (administrators always); the Event Server checks again.
        /// Made the first time it is asked for.
        /// </summary>
        public static RemoteProgramming Programming
        {
            get
            {
                _ = Feed;
                lock (Gate)
                {
                    if (_programming == null)
                    {
                        _programming = new RemoteProgramming(_link!, () => UserName,
                            () => Client.ClientSettings.IsAdministrator() || IntrusionPermissions.SignedInUser(PanelPermissions.Configure));
                    }

                    return _programming;
                }
            }
        }

        /// <summary>
        /// Programming shared across panels (ISharedProgrammingService): people, access profiles, panel groups,
        /// shared schedules and holiday calendars, kept by the Event Server. Changing it needs Configure
        /// (administrators always); the Event Server checks again. Made the first time it is asked for.
        /// </summary>
        public static RemoteSharedProgramming SharedProgramming
        {
            get
            {
                _ = Feed;
                lock (Gate)
                {
                    if (_shared == null)
                    {
                        _shared = new RemoteSharedProgramming(_link!, () => UserName,
                            () => Client.ClientSettings.IsAdministrator() || IntrusionPermissions.SignedInUser(PanelPermissions.Configure));

                        // Read again whenever the Event Server is back after a restart, so how the panels stand is not left over.
                        _shared.Follow(_feed!);
                    }

                    return _shared;
                }
            }
        }

        /// <summary>Each thing's settings (cameras, device types), as the Event Server keeps them. Made the first time they are asked for.</summary>
        public static RemoteSettings Settings
        {
            get
            {
                _ = Feed;
                lock (Gate)
                {
                    if (_settings == null) _settings = new RemoteSettings(_link!, () => UserName);
                    return _settings;
                }
            }
        }

        /// <summary>Finds events by date and time in the Event Server's whole kept history. Made the first time it is asked for.</summary>
        public static RemoteEventSearch EventSearch
        {
            get
            {
                _ = Feed;
                lock (Gate)
                {
                    if (_search == null) _search = new RemoteEventSearch(_link!);
                    return _search;
                }
            }
        }

        /// <summary>Reports, worked out by the Event Server from what it has recorded. Made the first time they are asked for.</summary>
        public static RemoteReports Reports
        {
            get
            {
                _ = Feed;
                lock (Gate)
                {
                    if (_reports == null) _reports = new RemoteReports(_link!);
                    return _reports;
                }
            }
        }

        /// <summary>The site as the Event Server reports it. Says so on screen when the server is not answering.</summary>
        public static RemoteSiteFeed Feed
        {
            get
            {
                lock (Gate)
                {
                    if (_feed != null) return _feed;

                    var channel = new MipChannel(LinkIds.Snapshot, LinkIds.SitePanels, LinkIds.CommandReply, LinkIds.Events, Ids.KeyReply,
                        ReportLinkIds.Reply, LinkIds.OlderEvents, LinkIds.EventSearchReply, LinkIds.EventsNamed,
                        SettingsLinkIds.Settings, SettingsLinkIds.ChangeReply,
                        ProgrammingLinkIds.Sheet, ProgrammingLinkIds.SheetChanged, ProgrammingLinkIds.ChangeReply, ProgrammingLinkIds.Discovered,
                        SharedLinkIds.GetReply, SharedLinkIds.SaveReply, SharedLinkIds.PreviewReply, SharedLinkIds.SyncReply, SharedLinkIds.AnswerReply, SharedLinkIds.Changed,
                        RecordingLinkIds.Sources);
                    channel.Received += OnReceived;
                    IRestorableChannel link = channel;
                    if (ManagementClientThread.Applies)
                    {
                        // The Management Client: the bus is only ever used from its window thread, queued, so a refresh
                        // there can never be caught waiting for the plugin while the plugin waits for it.
                        ManagementClientThread.Capture();
                        _hostLink = new HostThreadChannel(channel, ManagementClientThread.Post, () => ManagementClientThread.Ready,
                            (text, ex) => PluginLog.Info(nameof(ClientLink), text + (ex == null ? string.Empty : " " + ex.GetBaseException().Message)));
                        link = _hostLink;
                        ManagementClientThread.Post(() => StartBus(channel));
                    }
                    else
                    {
                        StartBus(channel);
                    }

                    _link = link;
                    var feed = new RemoteSiteFeed(link, UserName)
                    {
                        // How long the Event Server's updates take to get here: a line when one is slow, and a summary now and then.
                        Log = text => PluginLog.Info(nameof(ClientLink), text),
                    };

                    // One line in the log each time the link changes state, so a support call can see what happened when.
                    // When it is down because sending itself fails, the line says what refused it.
                    string last = string.Empty;
                    feed.Changed += (s, snapshot) =>
                    {
                        string state = snapshot.Notice?.Title ?? "Live";
                        string why = snapshot.Notice == null ? string.Empty : feed.SendProblem;
                        string key = state + "|" + snapshot.Notice?.Detail;
                        if (key == last) return;
                        last = key;
                        PluginLog.Info(nameof(ClientLink), "Event Server link: " + state + " (" + snapshot.Panels.Count + " panels)."
                            + (ReferenceEquals(snapshot.Notice, RemoteSiteFeed.RefusedNotice) ? " XProtect is refusing this client's messages; signing in again is the remedy." : string.Empty)
                            + (why.Length > 0 ? " Sending fails: " + why : string.Empty));
                    };
                    feed.Start();
                    _channel = channel;
                    _feed = feed;
                    return feed;
                }
            }
        }

        /// <summary>
        /// The recent history as the Event Server keeps it. Made the first time it is asked for, so a
        /// Management Client, which never shows it, does not fetch it.
        /// </summary>
        public static RemoteEventFeed Events
        {
            get
            {
                _ = Feed;
                lock (Gate)
                {
                    if (_events != null) return _events;
                    // The latest events only, for what happens while the Activity page is open: every range it lists is searched on the Event Server.
                    var events = new RemoteEventFeed(_link!, keep: 5000, reach: TimeSpan.FromHours(1));
                    events.Start();
                    _events = events;
                    return events;
                }
            }
        }

        /// <summary>The XProtect user name, for the Event Server's log of actions.</summary>
        public static string UserName
        {
            get
            {
                try
                {
                    LoginSettings? login = LoginSettingsCache.GetLoginSettings(EnvironmentManager.Instance.MasterSite);
                    string? name = login?.FullyQualifiedUserName;
                    if (string.IsNullOrEmpty(name)) name = login?.UserName;
                    if (!string.IsNullOrEmpty(name)) return name!;
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(UserName), ex);
                }

                return Environment.UserDomainName + "\\" + Environment.UserName;
            }
        }

        /// <summary>The Event Server's public key for passcodes, or null when it does not answer in time.</summary>
        public static async Task<string?> GetServerKeyAsync(TimeSpan timeout)
        {
            _ = Feed;
            IRestorableChannel? channel = _link;
            if (channel == null) return null;

            string requestId = Guid.NewGuid().ToString("N");
            var waiter = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            KeyWaiters[requestId] = waiter;
            try
            {
                channel.Send(Ids.KeyRequest, Json.Obj().Set("requestId", requestId).ToString());
                Task finished = await Task.WhenAny(waiter.Task, Task.Delay(timeout)).ConfigureAwait(false);
                return finished == waiter.Task ? waiter.Task.Result : null;
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(GetServerKeyAsync), ex);
                return null;
            }
            finally
            {
                KeyWaiters.TryRemove(requestId, out _);
            }
        }

        /// <summary>
        /// Says the link is wanted, until the lease is let go of. In the Management Client the link runs only while an
        /// Intrusion Events page is open (or its tree is being listed), and stops a minute after the last lease ends;
        /// elsewhere a lease changes nothing.
        /// </summary>
        public static IDisposable Use()
        {
            Interlocked.Increment(ref _uses);
            Timer? idle = Interlocked.Exchange(ref _idle, null);
            idle?.Dispose();
            return new Lease();
        }

        private sealed class Lease : IDisposable
        {
            private int _done;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _done, 1) == 1) return;
                if (Interlocked.Decrement(ref _uses) > 0 || !ManagementClientThread.Applies) return;
                var idle = new Timer(_ => ManagementClientThread.Post(() =>
                {
                    if (Volatile.Read(ref _uses) == 0) ShutdownHere("no Intrusion Events page is open");
                }), null, IdleStop, Timeout.InfiniteTimeSpan);
                Interlocked.Exchange(ref _idle, idle)?.Dispose();
            }
        }

        /// <summary>Starts the bus, logging what stops it: the link then keeps trying and shows the server as not answering.</summary>
        private static void StartBus(MipChannel channel)
        {
            try
            {
                channel.Start();
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(ClientLink) + ".Start", ex);
            }
        }

        /// <summary>
        /// Stops the link. In the Management Client it lets go of the bus on the window thread (queued when called from
        /// elsewhere), so it never touches XProtect's connection from another thread.
        /// </summary>
        public static void Shutdown()
        {
            if (ManagementClientThread.Applies && !ManagementClientThread.IsOnIt)
            {
                // Stop sending at once; let go of the bus where it is safe.
                Volatile.Read(ref _hostLink)?.Dispose();
                ManagementClientThread.Post(() => ShutdownHere("the Management Client closed or reloaded the page"));
                return;
            }

            ShutdownHere(null);
        }

        private static void ShutdownHere(string? why)
        {
            lock (Gate)
            {
                if (_feed == null && _channel == null) return;
                if (why != null) PluginLog.Info(nameof(ClientLink), "Event Server link stopped: " + why + ".");
                _hostLink?.Dispose();
                _hostLink = null;
                _link = null;
                _feed?.Dispose();
                _feed = null;
                _events?.Dispose();
                _events = null;
                _reports?.Dispose();
                _reports = null;
                _search?.Dispose();
                _search = null;
                _settings?.Dispose();
                _settings = null;
                _programming?.Dispose();
                _programming = null;
                _shared?.Dispose();
                _shared = null;
                _recording?.Dispose();
                _recording = null;
                if (_channel != null)
                {
                    _channel.Received -= OnReceived;
                    _channel.Dispose();
                    _channel = null;
                }
            }
        }

        private static void OnReceived(object? sender, LinkMessage message)
        {
            if (message.Id != Ids.KeyReply) return;
            try
            {
                Json reply = Json.Parse(message.Text);
                string? id = reply["requestId"].Text;
                if (id != null && KeyWaiters.TryGetValue(id, out TaskCompletionSource<string?>? waiter)) waiter.TrySetResult(reply["key"].Text);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(ClientLink) + ".KeyReply", ex);
            }
        }
    }
}
