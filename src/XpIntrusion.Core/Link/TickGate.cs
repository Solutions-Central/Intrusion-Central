using System.Threading;

namespace XpIntrusion.Core.Link
{
    /// <summary>
    /// Lets one timer callback run at a time: a tick that comes while the last one is still running is skipped,
    /// not queued. Found on 2026-12-08 in a frozen Management Client: the link's once-a-second check kept starting
    /// while earlier ones were stuck behind a lock, and dozens of timer threads piled up waiting for it. A check is
    /// repeated a second later anyway, so skipping one loses nothing.
    /// </summary>
    public sealed class TickGate
    {
        private int _running;

        /// <summary>True when the caller may run now; it must then call <see cref="Exit"/>.</summary>
        public bool TryEnter() => Interlocked.CompareExchange(ref _running, 1, 0) == 0;

        public void Exit() => Interlocked.Exchange(ref _running, 0);

        /// <summary>Whether a tick is running now.</summary>
        public bool IsRunning => Volatile.Read(ref _running) == 1;
    }
}
