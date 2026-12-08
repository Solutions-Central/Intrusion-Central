using System;
using System.Threading;
using System.Windows.Forms;
using VideoOS.Platform;
using VideoOS.Platform.Messaging;

namespace XpIntrusion.Plugin.Link
{
    /// <summary>
    /// The Management Client's window thread, where the plugin does everything it does with XProtect's message bus
    /// there (see <see cref="XpIntrusion.Core.Link.HostThreadChannel"/> for why: on 2026-12-08 a refresh froze the
    /// Management Client for good, the window thread and one of the plugin's timer threads each waiting for the
    /// other inside XProtect's own code). Work posted here runs between the window's other work, never at the same
    /// time as XProtect rebuilding its connection; while XProtect signs out and in again, nothing is posted.
    /// </summary>
    internal static class ManagementClientThread
    {
        /// <summary>After XProtect says it signed out (a refresh does it), the bus is left alone this long.</summary>
        private static readonly TimeSpan AfterSignOut = TimeSpan.FromSeconds(15);

        /// <summary>After XProtect says it signed in again, a moment more for it to finish setting itself up.</summary>
        private static readonly TimeSpan AfterSignIn = TimeSpan.FromSeconds(3);

        private static readonly object Gate = new object();
        private static SynchronizationContext? _context;
        private static int _threadId;
        private static long _quietUntil;
        private static object? _signedOff;
        private static object? _signedOn;

        /// <summary>True in the Management Client, where all of this applies.</summary>
        public static bool Applies
        {
            get
            {
                try
                {
                    return EnvironmentManager.Instance.EnvironmentType == EnvironmentType.Administration;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        /// <summary>Takes note of the window thread. Call from code XProtect runs on it (a page, the tree); elsewhere it does nothing.</summary>
        public static void Capture()
        {
            if (!(SynchronizationContext.Current is WindowsFormsSynchronizationContext current)) return;
            lock (Gate)
            {
                if (_context != null) return;
                _context = current;
                _threadId = Thread.CurrentThread.ManagedThreadId;
            }

            try
            {
                _signedOff = EnvironmentManager.Instance.RegisterReceiver(OnSignedOff, new MessageIdFilter(MessageId.System.ApplicationLoggedOffIndication));
                _signedOn = EnvironmentManager.Instance.RegisterReceiver(OnSignedOn, new MessageIdFilter(MessageId.System.ApplicationLoggedOnIndication));
            }
            catch (Exception ex)
            {
                // Without them the plugin still only uses the bus on this thread; it just does not pause while signing in.
                PluginLog.Error(nameof(ManagementClientThread) + ".Capture", ex);
            }
        }

        /// <summary>True when called on the window thread.</summary>
        public static bool IsOnIt => _context != null && Thread.CurrentThread.ManagedThreadId == _threadId;

        /// <summary>
        /// Whether the bus may be used now: the window thread is known, XProtect is signed in, and it has not signed out
        /// or in a moment ago.
        /// </summary>
        public static bool Ready
        {
            get
            {
                if (_context == null || DateTime.UtcNow.Ticks < Interlocked.Read(ref _quietUntil)) return false;
                try
                {
                    return EnvironmentManager.Instance.ApplicationLoggedOn;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Runs the work on the window thread: at once when already on it, otherwise queued there and not waited for.
        /// Before the window thread is known, the work is left undone (the link tries again a second later).
        /// </summary>
        public static void Post(Action work)
        {
            if (work is null) throw new ArgumentNullException(nameof(work));
            if (IsOnIt)
            {
                Run(work);
                return;
            }

            SynchronizationContext? context = _context;
            if (context == null) return;
            try
            {
                context.Post(_ => Run(work), null);
            }
            catch (Exception ex)
            {
                // The window is closing.
                PluginLog.Error(nameof(ManagementClientThread) + ".Post", ex);
            }
        }

        private static void Run(Action work)
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(ManagementClientThread), ex);
            }
        }

        private static void Quiet(TimeSpan time) => Interlocked.Exchange(ref _quietUntil, DateTime.UtcNow.Add(time).Ticks);

        private static object? OnSignedOff(VideoOS.Platform.Messaging.Message message, FQID destination, FQID sender)
        {
            Quiet(AfterSignOut);
            return null;
        }

        private static object? OnSignedOn(VideoOS.Platform.Messaging.Message message, FQID destination, FQID sender)
        {
            Quiet(AfterSignIn);
            return null;
        }
    }
}
