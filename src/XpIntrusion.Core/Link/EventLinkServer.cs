using System;
using System.Collections.Generic;
using XpIntrusion.Core.Events;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;

namespace XpIntrusion.Core.Link
{
    /// <summary>
    /// The Event Server's end of the history. It watches the site, turns each change into events, keeps
    /// them, sends them to every client as they happen, and answers clients that ask for what they missed.
    /// </summary>
    public sealed class EventLinkServer : IDisposable
    {
        private readonly ISiteFeed _feed;
        private readonly EventHistory _history;
        private readonly IMessageChannel _channel;
        private readonly Func<DateTimeOffset> _clock;
        private readonly Action<PanelEvent> _raised;
        private readonly Action<string, Exception?> _log;
        private readonly ActionLedger? _ledger;
        private readonly IEventArchive? _archive;
        private readonly Action<PanelEvent> _named;
        private readonly Func<IReadOnlyList<PanelEvent>, SiteSnapshot, SiteSnapshot, IReadOnlyList<PanelEvent>>? _filter;
        private readonly List<KeyValuePair<NamedEvent, DateTimeOffset>> _lately = new List<KeyValuePair<NamedEvent, DateTimeOffset>>();
        private readonly object _gate = new object();
        private SiteSnapshot _before = SiteSnapshot.Empty;
        private bool _started;

        /// <summary>However far back a client asks to go, it is not given more than this. The Events page looks back a week.</summary>
        public static readonly TimeSpan MostReach = TimeSpan.FromDays(8);

        /// <summary>Set by tests to answer a request for older events on the calling thread, so there is nothing to wait for.</summary>
        public bool Inline { get; set; }

        /// <param name="raised">Called once for each new event, in order, after it has its number. Must return quickly.</param>
        /// <param name="ledger">What operators asked for, so the events that answer it can say who asked. Without it no event names anyone.</param>
        /// <param name="archive">The whole kept history, for clients that ask for events older than the recent ones held in memory. Without it there are none to give.</param>
        /// <param name="named">Called for an event that was given the name of who did it after it was recorded, with the event as it now is. Must return quickly.</param>
        /// <param name="filter">
        /// Takes the events worked out between two readings (with both readings) and gives back those to keep,
        /// before anything is recorded, sent or raised, so every part agrees: see <see cref="FaultedEvents.Filter"/>.
        /// Must answer from memory. Without it every event is kept.
        /// </param>
        public EventLinkServer(ISiteFeed feed, EventHistory history, IMessageChannel channel, Func<DateTimeOffset>? clock = null,
            Action<PanelEvent>? raised = null, Action<string, Exception?>? log = null, ActionLedger? ledger = null, IEventArchive? archive = null,
            Action<PanelEvent>? named = null, Func<IReadOnlyList<PanelEvent>, SiteSnapshot, SiteSnapshot, IReadOnlyList<PanelEvent>>? filter = null)
        {
            _filter = filter;
            _archive = archive;
            _named = named ?? (e => { });
            _feed = feed ?? throw new ArgumentNullException(nameof(feed));
            _history = history ?? throw new ArgumentNullException(nameof(history));
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _clock = clock ?? (() => DateTimeOffset.Now);
            _raised = raised ?? (e => { });
            _log = log ?? ((text, ex) => { });
            _ledger = ledger;
        }

        public void Start()
        {
            lock (_gate)
            {
                if (_started) return;
                _started = true;

                // How things stand when the server starts is not something that just happened.
                _before = _feed.Current;
            }

            _channel.Received += OnReceived;
            _feed.Changed += OnFeedChanged;
        }

        public void Dispose()
        {
            _channel.Received -= OnReceived;
            _feed.Changed -= OnFeedChanged;
        }

        private void OnFeedChanged(object? sender, SiteSnapshot snapshot)
        {
            try
            {
                IReadOnlyList<PanelEvent> numbered;
                lock (_gate)
                {
                    IReadOnlyList<PanelEvent> events = EventDeriver.Between(_before, snapshot, _clock());
                    if (_filter != null && events.Count > 0)
                    {
                        try
                        {
                            events = _filter(events, _before, snapshot);
                        }
                        catch (Exception ex)
                        {
                            // Keeping too much is better than losing an event: whatever goes wrong here, all of them are kept.
                            _log("Could not work out which events to leave out; all are kept.", ex);
                        }
                    }

                    IReadOnlyList<EventNaming> names = EventDeriver.Names(_before, snapshot);
                    _before = snapshot;
                    if (names.Count > 0) Name(names);
                    if (events.Count == 0) return;

                    // A change an operator asked for a moment ago is kept with that operator's name.
                    if (_ledger != null)
                    {
                        var named = new List<PanelEvent>(events.Count);
                        foreach (PanelEvent e in events) named.Add(_ledger.Name(e));
                        events = named;
                    }

                    numbered = _history.Add(events);

                    // Sent while holding the lock, so clients receive events in the order they happened.
                    try
                    {
                        _channel.Send(LinkIds.Events, LinkJson.Write(new EventsMessage(numbered[0].Number - 1, _history.Last, numbered)));
                    }
                    catch (Exception ex)
                    {
                        // The events are kept. Clients pick them up the next time they ask.
                        _log("Could not send new events to clients.", ex);
                    }

                    foreach (PanelEvent e in numbered)
                    {
                        try
                        {
                            _raised(e);
                        }
                        catch (Exception ex)
                        {
                            _log("Could not pass on event " + e.Number + ".", ex);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _log("Could not work out what changed on the site.", ex);
            }
        }

        /// <summary>How long a naming is still handed to clients that ask for news, in case one of them missed it when it was sent.</summary>
        private static readonly TimeSpan TellNamesFor = TimeSpan.FromMinutes(15);

        /// <summary>
        /// Puts names that came late on the events they are for: keeps them, tells every client, and
        /// passes each event on as it now is. Called while holding the lock, so namings and new events
        /// reach clients in the order they happened.
        /// </summary>
        private void Name(IReadOnlyList<EventNaming> names)
        {
            DateTimeOffset now = _clock();
            var named = new List<PanelEvent>();
            foreach (EventNaming name in names)
            {
                PanelEvent? e = _history.Name(name, now);
                if (e != null) named.Add(e);
            }

            if (named.Count == 0) return;

            var tell = new List<NamedEvent>();
            foreach (PanelEvent e in named) tell.Add(new NamedEvent(e.Number, e.By));
            _lately.RemoveAll(n => now - n.Value > TellNamesFor);
            foreach (NamedEvent n in tell) _lately.Add(new KeyValuePair<NamedEvent, DateTimeOffset>(n, now));
            if (_lately.Count > 200) _lately.RemoveRange(0, _lately.Count - 200);

            try
            {
                _channel.Send(LinkIds.EventsNamed, LinkJson.WriteEventsNamed(tell));
            }
            catch (Exception ex)
            {
                // The names are kept. A client takes them from the answer the next time it asks for news.
                _log("Could not tell clients who an event was done by.", ex);
            }

            foreach (PanelEvent e in named)
            {
                try
                {
                    _named(e);
                }
                catch (Exception ex)
                {
                    _log("Could not pass on the name for event " + e.Number + ".", ex);
                }
            }
        }

        /// <summary>The events that were given a name a little while ago.</summary>
        private IReadOnlyList<NamedEvent> NamedLately()
        {
            DateTimeOffset now = _clock();
            var named = new List<NamedEvent>();
            lock (_gate)
            {
                foreach (KeyValuePair<NamedEvent, DateTimeOffset> n in _lately)
                {
                    if (now - n.Value <= TellNamesFor) named.Add(n.Key);
                }
            }

            return named;
        }

        /// <summary>
        /// Answers a client that wants events from before the oldest one it holds. They come from the
        /// history files, a page at a time, so no message is larger than the ones already exchanged.
        /// </summary>
        private void AnswerOlder(LinkMessage message)
        {
            long before;
            DateTimeOffset? from;
            int max;
            try
            {
                LinkJson.ReadOlderEventsRequest(message.Text, out before, out from, out max);
            }
            catch (Exception ex)
            {
                _log("Could not read a request for older events.", ex);
                return;
            }

            DateTimeOffset now = _clock();
            DateTimeOffset earliest = now - MostReach;
            DateTimeOffset start = from == null || from.Value < earliest ? earliest : from.Value;

            void Answer()
            {
                try
                {
                    var older = new List<PanelEvent>();
                    if (_archive is IEventIndex index)
                    {
                        // One more than a page, to know whether there are more.
                        older.AddRange(index.Before(before, start, max + 1));
                    }
                    else if (_archive != null)
                    {
                        foreach (PanelEvent e in _archive.Load(start, now))
                        {
                            if (e.Number < before) older.Add(e);
                        }
                    }

                    // The newest of them: the page that joins on to what the client already has.
                    bool more = older.Count > max;
                    if (more) older = older.GetRange(older.Count - max, max);
                    _channel.Send(LinkIds.OlderEvents, LinkJson.WriteOlderEvents(before, more, older), message.From);
                }
                catch (Exception ex)
                {
                    _log("Could not answer a request for older events.", ex);
                }
            }

            // Reading the files can take a moment. Never on the thread messages arrive on.
            if (Inline) Answer();
            else System.Threading.Tasks.Task.Run(Answer);
        }

        /// <summary>
        /// Answers a search by date and time. It looks through the history files, as far back as they
        /// are kept, and hands back how many events match and the newest of them.
        /// </summary>
        private void AnswerSearch(LinkMessage message)
        {
            string requestId;
            EventQuery query;
            try
            {
                query = LinkJson.ReadEventSearchRequest(message.Text, out requestId);
            }
            catch (Exception ex)
            {
                _log("Could not read a search for events.", ex);
                return;
            }

            void Answer()
            {
                EventSearchResult? result = null;
                string problem = string.Empty;
                try
                {
                    // From the days' indexes when the history has them: only what matches is read.
                    result = _archive is IEventIndex index ? index.Search(query)
                        : EventSearch.Run(_archive?.Load(query.From, query.To) ?? Array.Empty<PanelEvent>(), query);
                }
                catch (Exception ex)
                {
                    _log("Could not search the kept events.", ex);
                    problem = "The Event Server could not look through its history. Its log says why.";
                }

                try
                {
                    _channel.Send(LinkIds.EventSearchReply, LinkJson.WriteEventSearchReply(requestId, result, problem), message.From);
                }
                catch (Exception ex)
                {
                    _log("Could not send what a search for events found.", ex);
                }
            }

            if (Inline) Answer();
            else System.Threading.Tasks.Task.Run(Answer);
        }

        private void OnReceived(object? sender, LinkMessage message)
        {
            if (message.Id == LinkIds.OlderEventsRequest)
            {
                AnswerOlder(message);
                return;
            }

            if (message.Id == LinkIds.EventSearchRequest)
            {
                AnswerSearch(message);
                return;
            }

            if (message.Id != LinkIds.EventsRequest) return;
            try
            {
                KeyValuePair<long, int> asked = LinkJson.ReadEventsRequest(message.Text);
                var answer = new EventsMessage(asked.Key, _history.Last, _history.After(asked.Key, asked.Value), NamedLately());
                _channel.Send(LinkIds.Events, LinkJson.Write(answer), message.From);
            }
            catch (Exception ex)
            {
                _log("Could not handle a " + message.Id + " message.", ex);
            }
        }
    }
}
