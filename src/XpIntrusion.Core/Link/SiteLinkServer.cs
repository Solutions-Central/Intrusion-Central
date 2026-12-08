using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Link
{
    /// <summary>
    /// The Event Server's end of the link. It sends what changed to every client whenever something
    /// changes, answers clients that ask with the whole site, and carries out the actions operators confirm.
    ///
    /// Built for hundreds of panels: what changed is worked out panel by panel (a panel that is the same
    /// object as last time is not even looked at), only the panels that changed are sent, and a burst of
    /// changes is gathered into one message at most every <c>sendEvery</c>.
    /// </summary>
    public sealed class SiteLinkServer : IDisposable
    {
        private static readonly TimeSpan RememberRequests = TimeSpan.FromMinutes(5);

        private readonly ISiteFeed _feed;
        private readonly IPanelCommands _commands;
        private readonly IMessageChannel _channel;
        private readonly Action<string, Exception?> _log;
        private readonly Events.ActionLedger? _ledger;
        private readonly Func<DateTimeOffset> _clock;
        private readonly PermissionGate? _permissions;
        private readonly object _gate = new object();
        private readonly Dictionary<string, DateTime> _seen = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly SiteChangeTracker _tracker = new SiteChangeTracker();
        private readonly TimeSpan _sendEvery;
        private readonly Timer _sendTimer;
        private SiteSnapshot _snapshot = SiteSnapshot.Empty;
        private SiteSnapshot? _latest;
        private DateTime _lastSent = DateTime.MinValue;
        private bool _sendScheduled;
        private long _version;
        private bool _started;
        private bool _disposed;

        /// <param name="log">Called with a line for the Event Server's log, and the exception when there was one.</param>
        /// <param name="ledger">Told what operators ask for, so the events that follow can say who asked. Without it nothing is told.</param>
        /// <param name="permissions">
        /// Checks, before an action is carried out, that whoever sent it is allowed to. Without it the
        /// client's own check is all there is, which trusts the client.
        /// </param>
        /// <param name="sendEvery">
        /// The least time between two messages about changes. Changes within it go out together in the
        /// next one. Zero (the default) sends each change at once; the Event Server uses a quarter of a second.
        /// </param>
        public SiteLinkServer(ISiteFeed feed, IPanelCommands commands, IMessageChannel channel, Action<string, Exception?>? log = null,
            Events.ActionLedger? ledger = null, Func<DateTimeOffset>? clock = null, PermissionGate? permissions = null, TimeSpan? sendEvery = null)
        {
            _sendEvery = sendEvery ?? TimeSpan.Zero;
            _sendTimer = new Timer(_ => SendScheduled(), null, Timeout.Infinite, Timeout.Infinite);
            _feed = feed ?? throw new ArgumentNullException(nameof(feed));
            _commands = commands ?? throw new ArgumentNullException(nameof(commands));
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _log = log ?? ((text, ex) => { });
            _ledger = ledger;
            _clock = clock ?? (() => DateTimeOffset.Now);
            _permissions = permissions;

            // Starting from the clock means a restarted server never repeats a number a client still holds,
            // which would make that client believe it was up to date.
            _version = DateTime.UtcNow.Ticks;
        }

        /// <summary>The number of the state last sent. Changes only when the site's content changes.</summary>
        public long Version
        {
            get
            {
                lock (_gate) return _version;
            }
        }

        /// <summary>
        /// Raised when a panel did not do what an operator asked: who asked, for what, and why not.
        /// Raised on a worker thread. What was done needs no telling here: the panel reports the change.
        /// </summary>
        public event Action<CommandMessage, PanelReply>? NotDone;

        public void Start()
        {
            lock (_gate)
            {
                if (_started) return;
                _started = true;
            }

            _channel.Received += OnReceived;
            _feed.Changed += OnFeedChanged;

            // Announce the starting state, so clients that were waiting for the server see it at once.
            OnFeedChanged(this, _feed.Current);
        }

        public void Dispose()
        {
            _stop.Cancel();
            _channel.Received -= OnReceived;
            _feed.Changed -= OnFeedChanged;
            lock (_gate) _disposed = true;
            _sendTimer.Dispose();
        }

        private void OnFeedChanged(object? sender, SiteSnapshot snapshot)
        {
            try
            {
                lock (_gate)
                {
                    if (_disposed) return;
                    _latest = snapshot;
                    if (_sendScheduled) return;

                    // The first change after a quiet spell goes out at once; the ones that follow it closely
                    // wait for the next turn and go out together.
                    TimeSpan since = DateTime.UtcNow - _lastSent;
                    if (since >= _sendEvery)
                    {
                        SendLatest();
                    }
                    else
                    {
                        _sendScheduled = true;
                        _sendTimer.Change(_sendEvery - since, Timeout.InfiniteTimeSpan);
                    }
                }
            }
            catch (Exception ex)
            {
                _log("Could not send the site to clients.", ex);
            }
        }

        private void SendScheduled()
        {
            try
            {
                lock (_gate)
                {
                    _sendScheduled = false;
                    if (!_disposed) SendLatest();
                }
            }
            catch (Exception ex)
            {
                _log("Could not send the site to clients.", ex);
            }
        }

        /// <summary>Sends what changed since the last message, if anything did. Call while holding the lock, so messages go out in order.</summary>
        private void SendLatest()
        {
            SiteSnapshot? latest = _latest;
            _latest = null;
            if (latest == null) return;

            // A panel is read again every half minute even when nothing happened. Only real changes go out.
            SiteChange change = _tracker.Take(latest);
            _snapshot = latest;
            if (!change.Any) return;

            long baseVersion = _version;
            _version++;
            _lastSent = DateTime.UtcNow;

            // When most panels changed at once (a server just started, a site reloaded), the whole site is no bigger.
            if (change.Changed.Count * 2 > latest.Panels.Count)
            {
                _channel.Send(LinkIds.Snapshot, LinkJson.Write(new SnapshotMessage(_version, latest) { SentAt = _clock() }));
                return;
            }

            var message = new SitePanelsMessage(baseVersion, _version, latest.TakenAt, latest.IsDemo, latest.Notice, change.Changed, change.Removed, change.Order) { SentAt = _clock() };
            _channel.Send(LinkIds.SitePanels, LinkJson.Write(message));
        }

        private void OnReceived(object? sender, LinkMessage message)
        {
            try
            {
                if (message.Id == LinkIds.SnapshotRequest) AnswerSnapshot(message);
                else if (message.Id == LinkIds.CommandRequest) TakeCommand(message);
            }
            catch (Exception ex)
            {
                _log("Could not handle a " + message.Id + " message.", ex);
            }
        }

        private void AnswerSnapshot(LinkMessage message)
        {
            long have = LinkJson.ReadSnapshotRequest(message.Text, out DateTimeOffset? askedAt);
            lock (_gate)
            {
                // "Nothing changed" is still an answer: it is how a client knows the server is there.
                // Sent and asked times let the client time the link; an older client ignores them.
                var answer = new SnapshotMessage(_version, have == _version ? null : _snapshot) { SentAt = _clock(), AskedAt = askedAt };
                _channel.Send(LinkIds.Snapshot, LinkJson.Write(answer), message.From);
            }
        }

        private void TakeCommand(LinkMessage message)
        {
            CommandMessage command = LinkJson.ReadCommand(message.Text);

            lock (_seen)
            {
                DateTime now = DateTime.UtcNow;
                foreach (string old in _seen.Where(s => now - s.Value > RememberRequests).Select(s => s.Key).ToList()) _seen.Remove(old);

                // The bus can deliver a message more than once. An action must only ever be carried out once.
                if (_seen.ContainsKey(command.RequestId)) return;
                _seen[command.RequestId] = now;
            }

            PanelRequest request = command.Request;
            string what = request.Action + (request.BypassOpen ? " over open points" : string.Empty) + " on panel " + request.PanelId.ToString("D")
                + (request.Areas.Count > 0 ? ", areas " + string.Join(" ", request.Areas) : string.Empty)
                + (request.Points.Count > 0 ? ", points " + string.Join(" ", request.Points) : string.Empty);

            PermissionGate? permissions = _permissions;
            PermissionCheckMode mode = permissions?.Mode ?? PermissionCheckMode.Off;
            if (permissions == null || mode == PermissionCheckMode.Off)
            {
                CarryOut(command, what, message);
                return;
            }

            if (mode == PermissionCheckMode.Observe)
            {
                // Only observing: the action goes ahead at once, exactly as without the check, and the
                // check runs beside it for the log. Nothing it finds, and no time it takes, touches the action.
                CarryOut(command, what, message);
                Task.Run(() =>
                {
                    try
                    {
                        permissions.Decide(message, request, command.User, mode);
                    }
                    catch (Exception ex)
                    {
                        _log("The permission check for " + what + " failed.", ex);
                    }
                });
                return;
            }

            // The check asks XProtect who the sender is and what their role allows, which takes a moment
            // and must not hold up the thread that receives messages.
            Task.Run(() =>
            {
                CommandDecision decision;
                try
                {
                    decision = permissions.Decide(message, request, command.User, mode);
                }
                catch (Exception ex)
                {
                    // The gate answers for its own failures. Should it not, the check must not be what stops the work.
                    _log("The permission check for " + what + " failed.", ex);
                    decision = CommandDecision.Go(command.User);
                }

                // From here on the request goes under the name the check settled on.
                CommandMessage settled = decision.User == command.User ? command : new CommandMessage(command.RequestId, decision.User, request);
                if (decision.CarryOut) CarryOut(settled, what, message);
                else Refuse(settled, what, decision.Refusal, message);
            });
        }

        /// <summary>The Event Server's own check said no. The operator is told why, and nothing is sent to the panel.</summary>
        private void Refuse(CommandMessage command, string what, string why, LinkMessage message)
        {
            PanelReply reply = PanelReply.Failed(why);
            _log(what + " was not sent to the panel: " + why, null);
            try
            {
                NotDone?.Invoke(command, reply);
            }
            catch (Exception ex)
            {
                _log("Could not record that " + what + " was not done.", ex);
            }

            try
            {
                _channel.Send(LinkIds.CommandReply, LinkJson.WriteReply(command.RequestId, reply), message.From);
            }
            catch (Exception ex)
            {
                _log("Could not send the answer for " + what + ".", ex);
            }
        }

        private void CarryOut(CommandMessage command, string what, LinkMessage message)
        {
            PanelRequest request = command.Request;
            string who = command.User.Length > 0 ? command.User : "an unnamed user";
            _log(what + " requested by " + who + ".", null);

            // Remembered before it is sent: a panel may report the change before it answers.
            _ledger?.Asked(command.RequestId, request, command.User, _clock());

            Task.Run(async () =>
            {
                PanelReply reply;
                bool unknown = false;
                try
                {
                    reply = await _commands.SendAsync(request, _stop.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log("Could not carry out " + what + ".", ex);
                    reply = PanelReply.Failed("The Event Server could not carry out the request, so it is not known whether this was done. " + ex.Message);
                    unknown = true;
                }

                _log(what + (reply.Succeeded ? " was done." : " was not done: " + reply.Message), null);
                if (!reply.Succeeded)
                {
                    // A refusal is certain, so nothing that follows is its doing. After a failure on the
                    // way it may still have been done, and the change, if it comes, keeps the name.
                    if (!unknown) _ledger?.NotDone(command.RequestId);
                    try
                    {
                        NotDone?.Invoke(command, reply);
                    }
                    catch (Exception ex)
                    {
                        _log("Could not record that " + what + " was not done.", ex);
                    }
                }

                try
                {
                    _channel.Send(LinkIds.CommandReply, LinkJson.WriteReply(command.RequestId, reply), message.From);
                }
                catch (Exception ex)
                {
                    _log("Could not send the answer for " + what + ".", ex);
                }
            });
        }
    }
}
