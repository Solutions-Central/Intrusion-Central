using System;
using System.Threading;

namespace XpIntrusion.Core.Link
{
    /// <summary>
    /// A channel whose every use of the real one (sending, and following a replaced connection) happens on one
    /// thread the host chooses, queued and never waited for. Made for the Management Client, where XProtect's
    /// message bus must only be used from the window's own thread.
    ///
    /// Why (proven 2026-12-08 with a stack snapshot of a frozen Management Client): when the operator refreshes it,
    /// the window's thread rebuilds XProtect's connection to the Event Server and waits for exclusive use of that
    /// connection. A message the plugin was sending from a timer thread held the connection, and XProtect, deep
    /// inside sending it, asked the window's thread to look something up and waited for it. Each waited for the
    /// other, and the Management Client never answered again. On the window's own thread the lookup runs at once,
    /// and the rebuild cannot start while a message is being sent, so neither can wait for the other.
    /// </summary>
    public sealed class HostThreadChannel : IRestorableChannel, IRepliesToAllChannel, IDisposable
    {
        private readonly IMessageChannel _inner;
        private readonly Action<Action> _post;
        private readonly Func<bool> _ready;
        private readonly Action<string, Exception?>? _log;
        private int _restoreQueued;
        private int _moved;
        private int _disposed;

        /// <param name="inner">The real channel.</param>
        /// <param name="post">Queues work to the host's thread (or runs it at once when already on it). Must not wait for it.</param>
        /// <param name="ready">
        /// Whether the host can use the bus now: signed in, and not rebuilding its connection. While it says no,
        /// nothing is sent or followed; the link's own checks try again a second later.
        /// </param>
        public HostThreadChannel(IMessageChannel inner, Action<Action> post, Func<bool> ready, Action<string, Exception?>? log = null)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _post = post ?? throw new ArgumentNullException(nameof(post));
            _ready = ready ?? throw new ArgumentNullException(nameof(ready));
            _log = log;
        }

        public event EventHandler<LinkMessage>? Received
        {
            add => _inner.Received += value;
            remove => _inner.Received -= value;
        }

        /// <summary>
        /// Queues the message. A message that cannot be sent is reported to the log, not to the caller: the link
        /// already treats a server that does not answer as not answering, and asks again.
        /// </summary>
        /// <exception cref="InvalidOperationException">The host cannot use the bus right now: nothing was queued.</exception>
        public void Send(string id, string text, object? to = null)
        {
            if (Volatile.Read(ref _disposed) == 1) throw new ObjectDisposedException(nameof(HostThreadChannel));
            if (!_ready()) throw new InvalidOperationException("XProtect is signing in or reconnecting; the message was not sent.");
            _post(() =>
            {
                if (Volatile.Read(ref _disposed) == 1 || !_ready()) return;
                try
                {
                    _inner.Send(id, text, to);
                }
                catch (Exception ex)
                {
                    _log?.Invoke("A message to the Event Server could not be sent (" + id + ").", ex);
                }
            });
        }

        /// <summary>
        /// Queues one look at whether the connection was replaced (never more than one waiting). Returns true when
        /// an earlier look found it had moved, so the link asks for everything again.
        /// </summary>
        /// <summary>Passed on to the channel underneath, when it can.</summary>
        public bool RepliesToAll
        {
            get => _inner is IRepliesToAllChannel all && all.RepliesToAll;
            set
            {
                if (_inner is IRepliesToAllChannel all) all.RepliesToAll = value;
            }
        }

        public bool Restore()
        {
            bool moved = Interlocked.Exchange(ref _moved, 0) == 1;
            if (Volatile.Read(ref _disposed) == 1 || !_ready() || !(_inner is IRestorableChannel restorable)) return moved;
            if (Interlocked.CompareExchange(ref _restoreQueued, 1, 0) != 0) return moved;
            _post(() =>
            {
                Interlocked.Exchange(ref _restoreQueued, 0);
                if (Volatile.Read(ref _disposed) == 1 || !_ready()) return;
                try
                {
                    if (restorable.Restore()) Interlocked.Exchange(ref _moved, 1);
                }
                catch (Exception ex)
                {
                    _log?.Invoke("XProtect's connection to the Event Server could not be followed.", ex);
                }
            });
            return moved;
        }

        /// <summary>Stops queuing. The real channel is let go of by its owner, on the host's thread.</summary>
        public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
    }
}
