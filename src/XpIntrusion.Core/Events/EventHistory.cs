using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using XpIntrusion.Core.Link;

namespace XpIntrusion.Core.Events
{
    /// <summary>Where the history is kept between restarts.</summary>
    public interface IEventStore
    {
        /// <summary>The most recent events, oldest first.</summary>
        IReadOnlyList<PanelEvent> LoadRecent(int max);

        void Append(IReadOnlyList<PanelEvent> events);
    }

    /// <summary>
    /// A store that can also keep the name an event was given after it was written: a panel says who
    /// armed an area only once the exit delay has run out, by which time the event is on file.
    /// </summary>
    public interface IEventAmendments
    {
        /// <param name="named">The event as it is now, with its name. Its number and time say which one it is.</param>
        void Amend(PanelEvent named);
    }

    /// <summary>
    /// The Event Server's record of what happened. It numbers events as they come in, keeps the recent
    /// ones in memory for clients, and hands every one to the store. Numbers carry on across restarts,
    /// so a client that asks for "everything after 812" gets a true answer from a restarted server.
    /// </summary>
    public sealed class EventHistory
    {
        private readonly IEventStore? _store;
        private readonly int _capacity;
        private readonly Action<string, Exception?> _log;
        private readonly List<PanelEvent> _events = new List<PanelEvent>();
        private readonly object _gate = new object();
        private long _last;

        public EventHistory(IEventStore? store = null, int capacity = 2000, Action<string, Exception?>? log = null)
        {
            _store = store;
            _capacity = Math.Max(1, capacity);
            _log = log ?? ((text, ex) => { });

            if (store == null) return;
            try
            {
                _events.AddRange(store.LoadRecent(_capacity));
                if (_events.Count > 0) _last = _events[_events.Count - 1].Number;
            }
            catch (Exception ex)
            {
                // Better to start with an empty history than not to start. The clock keeps the new numbers
                // above anything a client may still hold from before.
                _events.Clear();
                _last = DateTime.UtcNow.Ticks;
                _log("The saved event history could not be read. Starting a new one.", ex);
            }
        }

        /// <summary>The number of the newest event, or zero when there are none.</summary>
        public long Last
        {
            get
            {
                lock (_gate) return _last;
            }
        }

        /// <summary>Takes events in and returns them with their numbers.</summary>
        public IReadOnlyList<PanelEvent> Add(IReadOnlyList<PanelEvent> events)
        {
            if (events is null) throw new ArgumentNullException(nameof(events));
            if (events.Count == 0) return Array.Empty<PanelEvent>();

            var numbered = new List<PanelEvent>(events.Count);
            lock (_gate)
            {
                foreach (PanelEvent e in events) numbered.Add(e with { Number = ++_last });
                _events.AddRange(numbered);
                if (_events.Count > _capacity) _events.RemoveRange(0, _events.Count - _capacity);

                // Saved while holding the lock, so the file is in the same order as the numbers.
                try
                {
                    _store?.Append(numbered);
                }
                catch (Exception ex)
                {
                    _log("An event could not be saved. It is still shown until the Event Server restarts.", ex);
                }
            }

            return numbered;
        }

        /// <summary>How long after it happened an event can still be given the name of who did it. Longer than any exit delay.</summary>
        public static readonly TimeSpan NameWithin = TimeSpan.FromMinutes(15);

        /// <summary>
        /// Puts a name that came late on the event it is for, and returns that event as it now is.
        /// Null when there is nothing to name: the newest thing that happened to that area, point or
        /// door is not the change the name is for, is too long ago, or already has a name. An event
        /// that has a name is never given another: when an operator asked for the change from here,
        /// that operator's name is on it and stays on it.
        /// </summary>
        public PanelEvent? Name(EventNaming naming, DateTimeOffset now)
        {
            if (naming is null) throw new ArgumentNullException(nameof(naming));
            string by = (naming.By ?? string.Empty).Trim();
            if (by.Length == 0) return null;

            lock (_gate)
            {
                for (int i = _events.Count - 1; i >= 0; i--)
                {
                    PanelEvent e = _events[i];
                    if (!naming.IsAbout(e)) continue;

                    // The newest event about it is the change it is in now. No earlier one can be meant.
                    if (e.Kind != naming.Kind || e.By.Length > 0 || now - e.At > NameWithin) return null;

                    PanelEvent named = e with { By = by };
                    _events[i] = named;
                    try
                    {
                        (_store as IEventAmendments)?.Amend(named);
                    }
                    catch (Exception ex)
                    {
                        _log("The name for an event could not be saved. It is still shown until the Event Server restarts.", ex);
                    }

                    return named;
                }
            }

            return null;
        }

        /// <summary>Events newer than <paramref name="number"/>, oldest first. When there are more than <paramref name="max"/>, the newest are returned.</summary>
        public IReadOnlyList<PanelEvent> After(long number, int max)
        {
            lock (_gate)
            {
                List<PanelEvent> newer = _events.Where(e => e.Number > number).ToList();
                return newer.Count > max ? newer.GetRange(newer.Count - max, max) : newer;
            }
        }
    }

    /// <summary>The whole history that is kept, for what looks further back than the recent events held in memory: the reports.</summary>
    public interface IEventArchive
    {
        /// <summary>Every kept event from <paramref name="from"/> to <paramref name="to"/>, oldest first.</summary>
        IReadOnlyList<PanelEvent> Load(DateTimeOffset from, DateTimeOffset to);
    }
}
