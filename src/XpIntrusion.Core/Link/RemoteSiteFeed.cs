using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Link
{
    /// <summary>
    /// A client's end of the link: the site as the Event Server reports it, and a way to send it actions.
    /// The server sends changes as they happen. This also asks every few seconds, which catches anything
    /// missed and is how it notices that the server has stopped answering. When that happens the last
    /// known state stays on screen, marked as out of date, and nothing can be sent.
    /// </summary>
    public sealed class RemoteSiteFeed : ISiteFeed, IPanelCommands
    {
        public static readonly SiteNotice ConnectingNotice = new SiteNotice("Connecting", "Connecting to the Event Server.");
        public static readonly SiteNotice NeverAnsweredNotice = new SiteNotice("Not Connected", "The Event Server is not answering. Check that the Intrusion plugin is installed on it.");
        public static readonly SiteNotice StoppedAnsweringNotice = new SiteNotice("Out of Date", "The Event Server stopped answering. What is shown may be out of date.");
        // What to do comes first: the header shows one line and cuts off the end when the window is narrow.
        public static readonly SiteNotice RefusedNotice = new SiteNotice("Out of Date", "Sign out of XProtect and sign in again. It is refusing this client, so what is shown is out of date.");
        public static readonly SiteNotice NoPanelsNotice =new SiteNotice("No Panels Yet", "No panels have been added yet. Add one in the Management Client under Access Control, as an Intrusion Panels integration.");

        /// <summary>True when a site with this notice came from an Event Server that is answering (with or without panels).</summary>
        public static bool IsAnswering(SiteNotice? notice) => notice == null || ReferenceEquals(notice, NoPanelsNotice);

        private readonly IMessageChannel _channel;
        private readonly string _user;
        private readonly TimeSpan _askEvery;
        private readonly TimeSpan _commandTimeout;
        private readonly Func<DateTimeOffset> _clock;
        private readonly object _gate = new object();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<PanelReply>> _pending = new ConcurrentDictionary<string, TaskCompletionSource<PanelReply>>();
        private Timer? _timer;
        private SiteSnapshot? _received;
        private long _version;
        private DateTimeOffset _startedAt;
        private DateTimeOffset? _lastHeard;

        // The last answer to one of this client's questions, and the last message the server sent everyone. Answers
        // carry the time they were asked; what the server sends on its own does not.
        private DateTimeOffset? _lastAnswer;
        private DateTimeOffset? _lastPushed;
        private DateTimeOffset _lastAsked = DateTimeOffset.MinValue;
        private string _shown = string.Empty;
        private string _sendProblem = string.Empty;
        private bool _refused;
        private bool _needWhole;
        private bool _started;
        private bool _disposed;
        private readonly LinkTiming _timing;

        /// <param name="user">Who is signed in, for the Event Server's log of actions.</param>
        /// <param name="askEvery">How often to ask the server. It counts as not answering after three times this long.</param>
        /// <param name="commandTimeout">How long to wait for the result of an action.</param>
        public RemoteSiteFeed(IMessageChannel channel, string user, TimeSpan? askEvery = null, TimeSpan? commandTimeout = null, Func<DateTimeOffset>? clock = null)
        {
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _user = user ?? string.Empty;
            _askEvery = askEvery ?? TimeSpan.FromSeconds(5);
            _commandTimeout = commandTimeout ?? TimeSpan.FromSeconds(40);
            _clock = clock ?? (() => DateTimeOffset.Now);
            _timing = new LinkTiming(clock: _clock);
        }

        /// <summary>
        /// Told, for the log, how long the Event Server's updates take to arrive: at once when one is slow,
        /// and every quarter of an hour how long they usually take. May be called on any thread.
        /// </summary>
        public Action<string>? Log { get; set; }

        /// <summary>How the link is timed.</summary>
        public LinkTiming Timing => _timing;

        public SiteSnapshot Current { get; private set; } = new SiteSnapshot(Array.Empty<PanelState>(), DateTimeOffset.MinValue, false, ConnectingNotice);

        public event EventHandler<SiteSnapshot>? Changed;

        /// <summary>True while the Event Server has been heard from recently.</summary>
        public bool ServerAnswering
        {
            get
            {
                lock (_gate) return Answering(_clock());
            }
        }

        /// <summary>
        /// Why the last question to the server could not be sent, in the words of whatever refused it,
        /// or empty when it was sent. For the log: a link that is out of date because sending fails is
        /// a different fault from one where the questions go out and no answer comes back.
        /// </summary>
        public string SendProblem
        {
            get
            {
                lock (_gate) return _sendProblem;
            }
        }

        public void Start() => Start(true);

        // One check at a time from the timer: a tick while the last is still running is skipped (see TickGate).
        private readonly TickGate _tick = new TickGate();

        private void OnTick()
        {
            if (!_tick.TryEnter()) return;
            try
            {
                Check();
            }
            finally
            {
                _tick.Exit();
            }
        }

        /// <param name="withTimer">False lets a test drive time itself by calling <see cref="Check"/>.</param>
        public void Start(bool withTimer)
        {
            lock (_gate)
            {
                if (_started || _disposed) return;
                _started = true;
                _startedAt = _clock();
            }

            _channel.Received += OnReceived;
            Check();
            if (withTimer) _timer = new Timer(_ => OnTick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }

        /// <summary>Asks the server when it is time to, and works out whether it is still answering. Called once a second.</summary>
        public void Check()
        {
            lock (_gate)
            {
                if (!_started || _disposed) return;
            }

            // The connection can be replaced while the program keeps running. Following it here means the
            // link recovers within a second instead of staying silent until the program is restarted.
            bool moved = false;
            if (_channel is IRestorableChannel restorable)
            {
                try
                {
                    moved = restorable.Restore();
                }
                catch (Exception)
                {
                    // Not possible right now. It is tried again on the next check.
                }
            }

            AskForAnswersToAllWhenNeeded();

            bool ask;
            long have;
            lock (_gate)
            {
                if (!_started || _disposed) return;
                DateTimeOffset now = _clock();

                // On a new connection, ask straight away instead of waiting out the interval.
                if (moved) _lastAsked = DateTimeOffset.MinValue;

                // Until the first answer, ask often: the bus may not have been ready for the first tries.
                TimeSpan every = _lastHeard == null ? TimeSpan.FromSeconds(2) : _askEvery;
                ask = now - _lastAsked >= every;
                if (ask) _lastAsked = now;
                have = _received == null || _needWhole ? 0 : _version;
            }

            if (ask)
            {
                string problem = string.Empty;
                bool refused = false;
                try
                {
                    _channel.Send(LinkIds.SnapshotRequest, LinkJson.WriteSnapshotRequest(have, _clock()));
                }
                catch (Exception ex)
                {
                    // The bus is not available, or the server refuses this client. Either way no answer
                    // comes, which shows as the server not answering. A refusal is also said as one,
                    // because it has a different remedy.
                    problem = Describe(ex);
                    refused = ex is LinkRefusedException;
                }

                lock (_gate)
                {
                    _sendProblem = problem;
                    _refused = refused;
                }
            }

            Publish();
        }

        /// <summary>
        /// When the server is plainly there (it keeps sending everyone its changes) but no answer to this client's own
        /// questions has come for three asking intervals, while the questions go out without trouble, its answers by
        /// address are being lost on XProtect's message bus. From then on this client asks for its answers to be sent to
        /// everyone, marked for it. Never on a healthy system, and not while a server is merely restarting (it sends
        /// nothing then). It stays that way for as long as this client runs.
        /// </summary>
        private void AskForAnswersToAllWhenNeeded()
        {
            if (!(_channel is IRepliesToAllChannel all) || all.RepliesToAll) return;
            lock (_gate)
            {
                DateTimeOffset now = _clock();
                DateTimeOffset since = _lastAnswer ?? _startedAt;
                bool unanswered = now - since > TimeSpan.FromTicks(_askEvery.Ticks * 3) && _lastAsked > since;
                bool serverThere = _lastPushed != null && _lastPushed.Value > since;
                if (!unanswered || !serverThere || _sendProblem.Length > 0) return;
                _lastAsked = DateTimeOffset.MinValue;
            }

            all.RepliesToAll = true;
            Log?.Invoke("The Event Server's answers to this client are not arriving, though its updates to everyone are. "
                + "Asking it to send its answers to everyone, marked for this client.");
        }

        /// <summary>The messages of an error and of what caused it, in one line of limited length.</summary>
        private static string Describe(Exception ex)
        {
            var parts = new List<string>();
            for (Exception? e = ex; e != null && parts.Count < 4; e = e.InnerException)
            {
                string message = (e.Message ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (message.Length > 0 && !parts.Contains(message)) parts.Add(message);
            }

            string text = parts.Count == 0 ? ex.GetType().Name : string.Join(" ", parts);
            return text.Length <= 300 ? text : text.Substring(0, 300) + "...";
        }

        public async Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));
            if (!ServerAnswering) return PanelReply.Failed("The Event Server is not answering. Nothing was sent.");

            string requestId = Guid.NewGuid().ToString("N");
            var waiter = new TaskCompletionSource<PanelReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[requestId] = waiter;
            try
            {
                try
                {
                    _channel.Send(LinkIds.CommandRequest, LinkJson.Write(new CommandMessage(requestId, _user, request)));
                }
                catch (Exception ex)
                {
                    return PanelReply.Failed("The request could not be sent to the Event Server. " + ex.Message);
                }

                Task finished = await Task.WhenAny(waiter.Task, Task.Delay(_commandTimeout, cancellationToken)).ConfigureAwait(false);
                if (finished == waiter.Task) return waiter.Task.Result;
                cancellationToken.ThrowIfCancellationRequested();
                return PanelReply.Failed("The Event Server did not answer, so it is not known whether this was done.");
            }
            finally
            {
                _pending.TryRemove(requestId, out _);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }

            _timer?.Dispose();
            _channel.Received -= OnReceived;
            Changed = null;
        }

        private void OnReceived(object? sender, LinkMessage message)
        {
            try
            {
                if (message.Id == LinkIds.Snapshot)
                {
                    SnapshotMessage answer = LinkJson.ReadSnapshot(message.Text);
                    Time(answer.SentAt, answer.AskedAt);
                    lock (_gate)
                    {
                        _lastHeard = _clock();
                        if (answer.AskedAt != null) _lastAnswer = _lastHeard;
                        else _lastPushed = _lastHeard;
                        if (answer.Snapshot != null)
                        {
                            _received = answer.Snapshot;
                            _version = answer.Version;
                            _needWhole = false;
                        }
                        else if (_received == null || answer.Version != _version)
                        {
                            // "Nothing changed" about a state this client does not hold: something was missed.
                            // Keep showing what there is, and ask for the whole site on the next check.
                            _needWhole = true;
                            _lastAsked = DateTimeOffset.MinValue;
                        }
                    }

                    Publish();
                }
                else if (message.Id == LinkIds.SitePanels)
                {
                    // Only the panels that changed. They apply to the version they were made from; a client
                    // that holds any other (it missed one, or has nothing yet) asks for the whole site at once.
                    SitePanelsMessage change = LinkJson.ReadSitePanels(message.Text);
                    Time(change.SentAt, null);
                    lock (_gate)
                    {
                        _lastHeard = _clock();
                        _lastPushed = _lastHeard;
                        if (_received != null && !_needWhole && change.Base == _version)
                        {
                            _received = change.ApplyTo(_received);
                            _version = change.Version;
                        }
                        else if (change.Version != _version)
                        {
                            _needWhole = true;
                            _lastAsked = DateTimeOffset.MinValue;
                        }
                    }

                    Publish();
                }
                else if (message.Id == LinkIds.CommandReply)
                {
                    KeyValuePair<string, PanelReply> reply = LinkJson.ReadReply(message.Text);
                    if (_pending.TryGetValue(reply.Key, out TaskCompletionSource<PanelReply>? waiter)) waiter.TrySetResult(reply.Value);
                }
            }
            catch (Exception)
            {
                // A message that cannot be read is ignored. If the server keeps sending those, it shows as not answering.
            }
        }

        /// <summary>
        /// An answer matches the two clocks; an update the server sent on its own is timed with them.
        /// Messages from a server that does not stamp them are not timed.
        /// </summary>
        private void Time(DateTimeOffset? sentAt, DateTimeOffset? askedAt)
        {
            if (sentAt == null) return;
            DateTimeOffset now = _clock();
            if (askedAt != null)
            {
                _timing.Answered(askedAt.Value, sentAt.Value, now);
                return;
            }

            Action<string>? log = Log;
            foreach (string line in _timing.Pushed(sentAt.Value, now)) log?.Invoke(line);
        }

        /// <summary>Call while holding the lock.</summary>
        private bool Answering(DateTimeOffset now)
        {
            TimeSpan limit = TimeSpan.FromTicks(_askEvery.Ticks * 3);
            return _lastHeard != null && now - _lastHeard.Value < limit;
        }

        private void Publish()
        {
            lock (_gate)
            {
                if (_disposed) return;
                DateTimeOffset now = _clock();
                SiteSnapshot next;
                string shown;

                if (_received != null && Answering(now))
                {
                    next = _received.Panels.Count == 0 && _received.Notice == null ? _received with { Notice = NoPanelsNotice } : _received;
                    shown = "live:" + _version;
                }
                else if (_received != null)
                {
                    // Keep what was last known, but say plainly that it is no longer being kept up to date.
                    // A panel that cannot be reached shows as offline, which also takes its actions away.
                    // A server that refuses this client is said to be refusing, with what to do about it.
                    SiteNotice notice = _refused ? RefusedNotice : StoppedAnsweringNotice;
                    var panels = _received.Panels
                        .Select(p => p with { Connection = ConnectionState.Offline, Problem = notice.Detail })
                        .ToList();
                    next = _received with { Panels = panels, Notice = notice };
                    shown = (_refused ? "refused:" : "lost:") + _version;
                }
                else
                {
                    bool waiting = _lastHeard != null || now - _startedAt < TimeSpan.FromSeconds(6);
                    next = new SiteSnapshot(Array.Empty<PanelState>(), now, false, waiting ? ConnectingNotice : NeverAnsweredNotice);
                    shown = waiting ? "connecting" : "silent";
                }

                if (shown == _shown) return;
                _shown = shown;
                Current = next;

                // Raised while holding the lock, so snapshots reach the screens in order.
                Changed?.Invoke(this, next);
            }
        }
    }
}
