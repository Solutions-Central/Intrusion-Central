using System;
using System.Threading;
using System.Windows.Threading;

namespace XpIntrusion.Ui.Views
{
    /// <summary>
    /// Lets a stream of changes reach the screens no more often than a few times a second. With hundreds
    /// of panels something changes many times a second; drawing each one would keep the screen's thread
    /// busy all the time. Whatever arrives meanwhile is folded into the next update, which reads the
    /// newest state, so nothing is lost and the screen is never more than one gap behind. The first change
    /// after a quiet spell goes through at once.
    /// </summary>
    internal sealed class UpdateGate
    {
        private readonly Dispatcher _dispatcher;
        private readonly Action _apply;
        private readonly TimeSpan _gap;
        private readonly DispatcherTimer _timer;
        private int _pending;
        private DateTime _last = DateTime.MinValue;

        /// <param name="gap">The least time between two updates.</param>
        /// <param name="apply">Brings the screens up to date with the newest state. Runs on the screen's thread.</param>
        public UpdateGate(Dispatcher dispatcher, TimeSpan gap, Action apply)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _apply = apply ?? throw new ArgumentNullException(nameof(apply));
            _gap = gap;
            _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
            _timer.Tick += (s, e) =>
            {
                _timer.Stop();
                Run();
            };
        }

        /// <summary>Something changed. May be called on any thread, as often as it likes.</summary>
        public void Signal()
        {
            if (Interlocked.Exchange(ref _pending, 1) == 1) return;
            _dispatcher.BeginInvoke(new Action(Schedule), DispatcherPriority.Normal);
        }

        /// <summary>Forgets a change still waiting, when the source has gone.</summary>
        public void Cancel()
        {
            _timer.Stop();
            Interlocked.Exchange(ref _pending, 0);
        }

        private void Schedule()
        {
            if (Volatile.Read(ref _pending) == 0) return;
            TimeSpan wait = _gap - (DateTime.UtcNow - _last);
            if (wait <= TimeSpan.Zero)
            {
                Run();
                return;
            }

            _timer.Interval = wait;
            _timer.Start();
        }

        private void Run()
        {
            // Cleared first, so a change that arrives while this runs is taken in the next update.
            if (Interlocked.Exchange(ref _pending, 0) == 0) return;
            _last = DateTime.UtcNow;
            _apply();
        }
    }
}
