using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Feed;

namespace XpIntrusion.Core.Events
{
    /// <summary>
    /// Remembers, for a minute, what operators asked panels to do from XProtect, so that when a panel
    /// then reports the change, the event can say who asked for it. A panel says that an area was
    /// disarmed, not by whom. What was done at a keypad, by a schedule or by another system is never
    /// put down to anyone here.
    /// </summary>
    public sealed class ActionLedger
    {
        /// <summary>How long after it was asked a change still counts as the answer to it.</summary>
        public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

        /// <summary>Clocks are read at slightly different moments on the way, so a change may seem to come this much before it was asked for.</summary>
        private static readonly TimeSpan Slack = TimeSpan.FromSeconds(2);

        private readonly object _gate = new object();
        private readonly List<Asking> _asked = new List<Asking>();

        /// <summary>An operator asked for something. It is remembered before it is sent, because a panel may report the change before it answers.</summary>
        public void Asked(string requestId, PanelRequest request, string user, DateTimeOffset at)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));

            // Without a name there is nobody to put the change down to.
            string who = (user ?? string.Empty).Trim();
            PanelEventKind? result = Result(request.Action);
            if (who.Length == 0 || result == null) return;

            // What the change will be reported about: the areas, points, outputs or doors that were named.
            var numbers = new HashSet<int>(
                request.IsAboutOutputs ? request.OutputNumbers
                : request.IsAboutDoors ? request.DoorNumbers
                : IsAboutAreas(result.Value) ? request.Areas
                : request.Points);
            if (numbers.Count == 0) return;

            lock (_gate)
            {
                Forget(at);
                _asked.Add(new Asking(requestId ?? string.Empty, request.PanelId, result.Value, numbers, who, at));

                // Arming over open points: the panel bypasses them, and those bypasses are the operator's doing too.
                if (request.BypassOpen && request.IsArming)
                {
                    _asked.Add(new Asking(requestId ?? string.Empty, request.PanelId, PanelEventKind.PointBypassed, new HashSet<int>(request.Areas), who, at, wholeArea: true));
                }
            }
        }

        /// <summary>The panel refused, or could not be told. Nothing that follows is the answer to this.</summary>
        public void NotDone(string requestId)
        {
            lock (_gate) _asked.RemoveAll(a => a.RequestId == requestId);
        }

        /// <summary>
        /// The event with the name of who asked for it, when someone did. Each thing asked for is
        /// answered once: the same area disarmed again a moment later is not put down to the same request.
        /// </summary>
        public PanelEvent Name(PanelEvent e)
        {
            if (e is null) throw new ArgumentNullException(nameof(e));

            lock (_gate)
            {
                Forget(e.At);
                int number = IsAboutAreas(e.Kind) ? e.AreaNumber : e.PointNumber;
                Asking? asking = _asked.FirstOrDefault(a =>
                    !a.WholeArea && a.PanelId == e.PanelId && a.Result == e.Kind && a.Numbers.Contains(number) && e.At >= a.At - Slack);
                if (asking != null)
                {
                    asking.Numbers.Remove(number);
                    if (asking.Numbers.Count == 0) _asked.Remove(asking);
                    return e with { By = asking.User };
                }

                // Any number of points in the area may be bypassed by one such request, so it stays until its minute is up.
                Asking? area = _asked.FirstOrDefault(a =>
                    a.WholeArea && a.PanelId == e.PanelId && a.Result == e.Kind && a.Numbers.Contains(e.AreaNumber) && e.At >= a.At - Slack);
                return area == null ? e : e with { By = area.User };
            }
        }

        /// <summary>What a panel reports once it has done what was asked.</summary>
        private static PanelEventKind? Result(PanelAction action)
        {
            switch (action)
            {
                case PanelAction.AllOnDelay:
                case PanelAction.AllOnInstant: return PanelEventKind.AreaAllOn;
                case PanelAction.PartOnDelay:
                case PanelAction.PartOnInstant: return PanelEventKind.AreaPartOn;
                case PanelAction.Disarm: return PanelEventKind.AreaDisarmed;
                case PanelAction.Bypass: return PanelEventKind.PointBypassed;
                case PanelAction.Unbypass: return PanelEventKind.PointUnbypassed;
                case PanelAction.OutputOn: return PanelEventKind.OutputOn;
                case PanelAction.OutputOff: return PanelEventKind.OutputOff;
                case PanelAction.DoorCycle: return PanelEventKind.DoorCycled;
                case PanelAction.DoorUnlock: return PanelEventKind.DoorUnlocked;
                case PanelAction.DoorSecure: return PanelEventKind.DoorSecured;
                case PanelAction.DoorLock:
                case PanelAction.DoorUnsecure: return PanelEventKind.DoorLocked;

                // Silencing bells and resetting sensors change nothing a panel reports, so there is no event to name.
                default: return null;
            }
        }

        private static bool IsAboutAreas(PanelEventKind kind) =>
            kind == PanelEventKind.AreaAllOn || kind == PanelEventKind.AreaPartOn || kind == PanelEventKind.AreaDisarmed;

        private void Forget(DateTimeOffset now) => _asked.RemoveAll(a => now - a.At > Window);

        private sealed class Asking
        {
            public Asking(string requestId, Guid panelId, PanelEventKind result, HashSet<int> numbers, string user, DateTimeOffset at, bool wholeArea = false)
            {
                RequestId = requestId;
                PanelId = panelId;
                Result = result;
                Numbers = numbers;
                User = user;
                At = at;
                WholeArea = wholeArea;
            }

            /// <summary>True when the numbers are areas and the answer is whatever happens to points in them.</summary>
            public bool WholeArea { get; }

            public string RequestId { get; }

            public Guid PanelId { get; }

            public PanelEventKind Result { get; }

            /// <summary>The areas or points asked about that have not reported the change yet.</summary>
            public HashSet<int> Numbers { get; }

            public string User { get; }

            public DateTimeOffset At { get; }
        }
    }

    /// <summary>
    /// Commands that are remembered in a ledger on their way to a panel. For where no Event Server
    /// stands between the screens and the panel, which is the demo data and the preview tool: there
    /// too, a change the operator asked for is shown with the operator's name.
    /// </summary>
    public sealed class LedgerCommands : IPanelCommands
    {
        private readonly IPanelCommands _inner;
        private readonly ActionLedger _ledger;
        private readonly Func<string> _user;
        private readonly Func<DateTimeOffset> _clock;

        public LedgerCommands(IPanelCommands inner, ActionLedger ledger, Func<string> user, Func<DateTimeOffset>? clock = null)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
            _user = user ?? throw new ArgumentNullException(nameof(user));
            _clock = clock ?? (() => DateTimeOffset.Now);
        }

        public async Task<PanelReply> SendAsync(PanelRequest request, CancellationToken cancellationToken)
        {
            string id = Guid.NewGuid().ToString("N");
            _ledger.Asked(id, request, _user(), _clock());
            PanelReply reply = await _inner.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!reply.Succeeded) _ledger.NotDone(id);
            return reply;
        }
    }
}
