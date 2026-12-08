using System;
using System.Collections.Generic;
using System.Threading;
using XpIntrusion.Core.Events;

namespace XpIntrusion.Core.Link
{
    /// <summary>
    /// A client's copy of the history, as far back as the Events page looks. The server sends events
    /// as they happen; this also asks now and then for anything newer than it holds, which fills in
    /// whatever was missed. Once it has the newest, it fetches what came before a page at a time,
    /// until it reaches back a week or holds as many as it keeps.
    /// </summary>
    public sealed class RemoteEventFeed : IEventFeed
    {
        /// <summary>The most events in one message. The same size the newest events have always arrived in.</summary>
        private readonly int _page;

        /// <summary>An older page that does not arrive is asked for again after this long.</summary>
        private static readonly TimeSpan OlderPatience = TimeSpan.FromSeconds(10);

        private readonly IMessageChannel _channel;
        private readonly int _keep;
        private readonly TimeSpan _askEvery;
        private readonly TimeSpan _reach;
        private readonly Func<DateTimeOffset> _clock;
        private readonly object _gate = new object();
        private readonly List<PanelEvent> _events = new List<PanelEvent>();
        private IReadOnlyList<PanelEvent> _shown = Array.Empty<PanelEvent>();
        private Timer? _timer;
        private long _last;
        private bool _heard;
        private DateTimeOffset _lastAsked = DateTimeOffset.MinValue;
        private DateTimeOffset _olderAsked = DateTimeOffset.MinValue;
        private bool _olderDone;
        private bool _cutShort;
        private bool _started;
        private bool _disposed;

        /// <param name="keep">How many events to hold. Older ones are dropped.</param>
        /// <param name="askEvery">How often to ask for anything missed, once the server has answered.</param>
        /// <param name="reach">How far back to fetch older events. A week, which is as far as the Events page looks.</param>
        /// <param name="page">The most events to ask for in one message.</param>
        public RemoteEventFeed(IMessageChannel channel, int keep = 20000, TimeSpan? askEvery = null, Func<DateTimeOffset>? clock = null, TimeSpan? reach = null,
            int page = 2000)
        {
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _keep = Math.Max(1, keep);
            _page = Math.Max(1, Math.Min(page, _keep));
            _askEvery = askEvery ?? TimeSpan.FromSeconds(30);
            _reach = reach ?? TimeSpan.FromDays(7);
            _clock = clock ?? (() => DateTimeOffset.Now);
        }

        public IReadOnlyList<PanelEvent> Events
        {
            get
            {
                lock (_gate) return _shown;
            }
        }

        /// <summary>True while events from further back are still being fetched: what is held does not yet reach back the whole week.</summary>
        public bool IsFetchingOlder
        {
            get
            {
                lock (_gate) return _heard && !_olderDone && _events.Count > 0;
            }
        }

        /// <summary>True when there were more events in the week than are kept here, so the oldest of them are not held.</summary>
        public bool IsCutShort
        {
            get
            {
                lock (_gate) return _cutShort;
            }
        }

        /// <summary>
        /// What the Events page says beside its count while the list may not be everything: that older
        /// events are on their way, or that only so many are held. Empty when the whole week is here.
        /// </summary>
        public string Note
        {
            get
            {
                lock (_gate)
                {
                    return _cutShort ? "Only the Newest " + _keep.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " Are Held Here"
                        : _heard && !_olderDone && _events.Count > 0 ? "Fetching Older Events"
                        : string.Empty;
                }
            }
        }

        public event EventHandler? Changed;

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
            }

            _channel.Received += OnReceived;
            Check();
            if (withTimer) _timer = new Timer(_ => OnTick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }

        /// <summary>Asks the server when it is time to. Called once a second.</summary>
        public void Check()
        {
            long after = -1, before = -1;
            DateTimeOffset from = default;
            bool finished = false;
            lock (_gate)
            {
                if (!_started || _disposed) return;
                DateTimeOffset now = _clock();

                // Until the first answer, ask often: the bus may not have been ready for the first tries.
                TimeSpan every = _heard ? _askEvery : TimeSpan.FromSeconds(2);
                if (now - _lastAsked >= every)
                {
                    _lastAsked = now;
                    after = _last;
                }
                else if (_heard && !_olderDone && _events.Count > 0 && now - _olderAsked >= OlderPatience)
                {
                    // The newest are here. Now what came before them, one page for each answer.
                    if (_events[0].At <= now - _reach)
                    {
                        _olderDone = true;
                        finished = true;
                    }
                    else if (_events.Count >= _keep)
                    {
                        _olderDone = true;
                        _cutShort = true;
                        finished = true;
                    }
                    else
                    {
                        _olderAsked = now;
                        before = _events[0].Number;
                        from = now - _reach;
                    }
                }
            }

            try
            {
                if (after >= 0) _channel.Send(LinkIds.EventsRequest, LinkJson.WriteEventsRequest(after, _page));
                else if (before >= 0) _channel.Send(LinkIds.OlderEventsRequest, LinkJson.WriteOlderEventsRequest(before, from, _page));
            }
            catch (Exception)
            {
                // The bus is not available. It is tried again on the next check.
            }

            // Listeners hear that fetching has ended, so they stop saying more is on its way.
            if (finished) Changed?.Invoke(this, EventArgs.Empty);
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

        /// <summary>Takes a page of events from before the oldest one held, and puts it in front.</summary>
        private void OnOlder(LinkMessage message)
        {
            bool changed = false;
            try
            {
                IReadOnlyList<PanelEvent> older = LinkJson.ReadOlderEvents(message.Text, out long before, out bool more);
                lock (_gate)
                {
                    // An answer to a question that no longer stands: the history was started again, or it was asked twice.
                    if (_disposed || _events.Count == 0 || before != _events[0].Number) return;

                    var page = new List<PanelEvent>();
                    foreach (PanelEvent e in older)
                    {
                        if (e.Number < before && (page.Count == 0 || e.Number > page[page.Count - 1].Number)) page.Add(e);
                    }

                    // Never more than is kept: the newest of the page are the ones that join on.
                    int room = _keep - _events.Count;
                    if (page.Count > room)
                    {
                        page.RemoveRange(0, page.Count - Math.Max(0, room));
                        _cutShort = true;
                        more = false;
                    }

                    if (page.Count > 0)
                    {
                        _events.InsertRange(0, page);
                        _shown = _events.ToArray();
                        changed = true;
                    }

                    // No more before these, or nothing came: that is as far back as there is to go.
                    // Listeners hear of it even when nothing was added, so they stop saying more is on its way.
                    if (!more || page.Count == 0)
                    {
                        _olderDone = true;
                        changed = true;
                    }

                    // The next page is asked for at the next check, not after the wait a lost answer gets.
                    _olderAsked = DateTimeOffset.MinValue;
                }
            }
            catch (Exception)
            {
                // A page that cannot be read is asked for again.
            }

            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Puts names on events that are held without one. An event that has a name keeps it. Called
        /// while holding the lock; true when something held here changed.
        /// </summary>
        private bool TakeNames(IReadOnlyList<NamedEvent> named)
        {
            bool changed = false;
            foreach (NamedEvent name in named)
            {
                // Held in order of their numbers, and a name is for something recent: look from the newest back.
                for (int i = _events.Count - 1; i >= 0 && _events[i].Number >= name.Number; i--)
                {
                    if (_events[i].Number != name.Number) continue;
                    if (_events[i].By.Length == 0 && name.By.Length > 0)
                    {
                        _events[i] = _events[i] with { By = name.By };
                        changed = true;
                    }

                    break;
                }
            }

            return changed;
        }

        /// <summary>The server says who did something that is already listed here.</summary>
        private void OnNamed(LinkMessage message)
        {
            bool changed = false;
            try
            {
                IReadOnlyList<NamedEvent> named = LinkJson.ReadEventsNamed(message.Text);
                lock (_gate)
                {
                    if (_disposed) return;
                    changed = TakeNames(named);
                    if (changed) _shown = _events.ToArray();
                }
            }
            catch (Exception)
            {
                // A message that cannot be read is ignored. The names come again with the next answer.
            }

            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        private void OnReceived(object? sender, LinkMessage message)
        {
            if (message.Id == LinkIds.OlderEvents)
            {
                OnOlder(message);
                return;
            }

            if (message.Id == LinkIds.EventsNamed)
            {
                OnNamed(message);
                return;
            }

            if (message.Id != LinkIds.Events) return;

            bool changed = false;
            try
            {
                EventsMessage answer = LinkJson.ReadEvents(message.Text);
                lock (_gate)
                {
                    if (_disposed) return;
                    _heard = true;

                    if (answer.Last < _last)
                    {
                        // The server's history was started again. What is held here no longer lines up with it.
                        _events.Clear();
                        _last = 0;
                        _lastAsked = DateTimeOffset.MinValue;
                        _olderAsked = DateTimeOffset.MinValue;
                        _olderDone = false;
                        _cutShort = false;
                        changed = true;
                    }

                    if (answer.After > _last)
                    {
                        // News about events later than the next one expected: something was missed. Ask for it.
                        _lastAsked = DateTimeOffset.MinValue;
                    }
                    else
                    {
                        foreach (PanelEvent e in answer.Events)
                        {
                            if (e.Number <= _last) continue;
                            _events.Add(e);
                            _last = e.Number;
                            changed = true;
                        }

                        if (_events.Count > _keep) _events.RemoveRange(0, _events.Count - _keep);
                    }

                    // Names given lately to events held here, in case the message that said so was missed.
                    if (TakeNames(answer.Named)) changed = true;

                    if (changed) _shown = _events.ToArray();
                }
            }
            catch (Exception)
            {
                // A message that cannot be read is ignored. The next request asks for the same events again.
            }

            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
