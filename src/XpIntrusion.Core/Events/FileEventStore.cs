using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using XpIntrusion.Core.Link;
using XpIntrusion.Core.Reports;

namespace XpIntrusion.Core.Events
{
    /// <summary>What the Event Server can answer from its whole history without holding it in memory.</summary>
    public interface IEventIndex
    {
        /// <summary>The events a query asks for: how many match in all, and the newest of them, oldest first.</summary>
        EventSearchResult Search(EventQuery query);

        /// <summary>The newest <paramref name="max"/> events numbered below <paramref name="number"/>, none before <paramref name="from"/>, oldest first.</summary>
        IReadOnlyList<PanelEvent> Before(long number, DateTimeOffset from, int max);

        /// <summary>What a report is worked out from: the days' rollups, as events that each stand for several. See <see cref="ReportRollup.Facts"/>.</summary>
        IReadOnlyList<PanelEvent> ReportFacts(ReportQuery query, DateTimeOffset now);
    }

    /// <summary>
    /// Keeps the history in plain text files, one event per line and one file per day in universal
    /// time, and deletes days older than the retention period. The files hold area and point names, so
    /// they belong on the Event Server only.
    ///
    /// Beside each day's file it keeps an index (where each line is, when it happened, which panel, kind,
    /// area and point, and its names by number in the day's table of names) and, once the day is over,
    /// its rollup for reports. Nothing is held in memory but the open days' indexes and a few more, so a
    /// history of tens of millions of events is searched and reported on without being read. The day
    /// files themselves are as they always were: a day without an index (written before there were
    /// indexes, or by an older version) gets one the first time it is looked at.
    /// </summary>
    public sealed class FileEventStore : IEventStore, IEventArchive, IEventAmendments, IEventIndex, IDisposable
    {
        private const string Prefix = "events-";
        private const string Suffix = ".jsonl";

        /// <summary>Where the indexes and rollups are, inside the history's folder, so the day files are on their own as they always were.</summary>
        private const string IndexFolder = "index";

        /// <summary>Indexes of days that are over, kept after they are read: a search of the last day or two reads none.</summary>
        private const int IndexesHeld = 3;

        /// <summary>
        /// Seconds a day that is over keeps its writer after it was last written to: a panel sending a backlog
        /// of old events writes them a few at a time, and each few must not mean reading the day's index again.
        /// </summary>
        private const long WriterIdle = 300;

        /// <summary>The most days that are over to keep writers for at once.</summary>
        private const int ClosedWritersHeld = 2;

        private readonly string _folder;
        private readonly int _keepDays;
        private readonly Func<DateTime> _utcNow;

        // Held while writing and while handing out what is in memory; never while reading or indexing a day that is over.
        private readonly object _gate = new object();
        private readonly object _rollupGate = new object();
        private readonly Dictionary<string, DayWriter> _writers = new Dictionary<string, DayWriter>(StringComparer.Ordinal);
        private readonly LinkedList<KeyValuePair<string, DayIndex>> _held = new LinkedList<KeyValuePair<string, DayIndex>>();
        private readonly Dictionary<string, OpenRollup> _openRollups = new Dictionary<string, OpenRollup>(StringComparer.Ordinal);
        private readonly HashSet<string> _indexing = new HashSet<string>(StringComparer.Ordinal);
        private DateTime _cleaned = DateTime.MinValue;

        public FileEventStore(string folder, int keepDays = 90, Func<DateTime>? utcNow = null)
        {
            _folder = folder ?? throw new ArgumentNullException(nameof(folder));
            _keepDays = Math.Max(1, keepDays);
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        // ---- Writing ----

        /// <summary>Adds the events to their days' files and indexes, as one write to each.</summary>
        public void Append(IReadOnlyList<PanelEvent> events)
        {
            if (events is null) throw new ArgumentNullException(nameof(events));
            if (events.Count == 0) return;

            lock (_gate)
            {
                foreach (IGrouping<string, PanelEvent> day in events.GroupBy(e => Stamp(e.At.UtcDateTime)))
                {
                    DayWriter writer = Writer(day.Key);
                    foreach (PanelEvent e in day) writer.Append(e);
                    writer.Flush();

                    // A day that was over has changed: its rollup is made again when a report next needs it.
                    if (IsClosed(day.Key)) Delete(RollupFile(day.Key));
                }

                Housekeep();
            }
        }

        /// <summary>
        /// Keeps the name an event was given after it was written, as a line of its own at the end of
        /// the file the event is in. The event's own line is left as it is: the files are only ever added to.
        /// </summary>
        public void Amend(PanelEvent named)
        {
            if (named is null) throw new ArgumentNullException(nameof(named));
            if (named.Number <= 0 || named.By.Length == 0) return;

            lock (_gate)
            {
                string stamp = Stamp(named.At.UtcDateTime);
                DayWriter writer = Writer(stamp);
                writer.Amend(named);
                writer.Flush();
                if (IsClosed(stamp)) Delete(RollupFile(stamp));
            }
        }

        /// <summary>
        /// Indexes every day that has no index yet and writes the rollup of every day that is over and has
        /// none, oldest first. Meant for a background thread at start-up, so the first search or report
        /// does not wait for days written before there were indexes. Stops early when <paramref name="keepGoing"/> says so.
        /// </summary>
        /// <returns>How many days were looked at.</returns>
        public int IndexOldDays(Func<bool>? keepGoing = null)
        {
            int done = 0;
            foreach (string stamp in Stamps().OrderBy(s => s, StringComparer.Ordinal))
            {
                if (keepGoing != null && !keepGoing()) break;
                if (IsClosed(stamp)) ClosedRollup(stamp, null);
                else Index(stamp);
                done++;
            }

            return done;
        }

        /// <summary>The day's writer, opened when it is first needed. Called while holding the lock.</summary>
        private DayWriter Writer(string stamp)
        {
            if (_writers.TryGetValue(stamp, out DayWriter? writer)) return writer;

            // A day that is being indexed by a reader is waited for: two never write one index.
            while (_indexing.Contains(stamp)) Monitor.Wait(_gate);
            if (_writers.TryGetValue(stamp, out writer)) return writer;

            Directory.CreateDirectory(Path.Combine(_folder, IndexFolder));

            // A day written to again after it was over (a panel's late events) has its index taken over by the writer, and its rollup made again.
            Forget(stamp);
            if (IsClosed(stamp)) Delete(RollupFile(stamp));
            writer = DayWriter.Open(LinesFile(stamp), IndexFile(stamp), NamesFile(stamp));
            _writers[stamp] = writer;
            return writer;
        }

        /// <summary>
        /// Closes the writers of days that are over, writing their rollups, and deletes days past the
        /// retention period. Called while holding the lock.
        /// </summary>
        private void Housekeep()
        {
            DateTime today = _utcNow().Date;
            long idle = System.Diagnostics.Stopwatch.GetTimestamp() - WriterIdle * System.Diagnostics.Stopwatch.Frequency;
            // Closed when idle, and never more than a couple at once: each holds its day's index in memory.
            List<string> closing = _writers.Where(w => IsClosed(w.Key)).OrderByDescending(w => w.Value.LastWritten)
                .Where((w, i) => i >= ClosedWritersHeld || w.Value.LastWritten < idle).Select(w => w.Key).ToList();
            foreach (string stamp in closing)
            {
                DayIndex index = _writers[stamp].Snapshot();
                _writers[stamp].Dispose();
                _writers.Remove(stamp);
                Hold(stamp, index);

                // Written as the day closes, carrying on from what reports already counted of it, so no report
                // over the days that are over ever waits for one to be made.
                try
                {
                    ReportRollup.WriteFile(RollupFile(stamp), RollupFrom(stamp, index));
                }
                catch (IOException)
                {
                    // Made when a report first needs it.
                }
                catch (UnauthorizedAccessException)
                {
                    // Made when a report first needs it.
                }

                _openRollups.Remove(stamp);
            }

            if (today == _cleaned) return;
            _cleaned = today;

            // Yesterday became a day that is over without a writer (the server was restarted since): its rollup is saved now and let go of.
            foreach (string stamp in _openRollups.Keys.Where(s => IsClosed(s) && !_writers.ContainsKey(s)).ToList())
            {
                try
                {
                    DayIndex? index = Index(stamp);
                    if (index != null && !File.Exists(RollupFile(stamp))) ReportRollup.WriteFile(RollupFile(stamp), RollupFrom(stamp, index));
                }
                catch (IOException)
                {
                    // Made when a report first needs it.
                }
                catch (UnauthorizedAccessException)
                {
                    // Made when a report first needs it.
                }

                _openRollups.Remove(stamp);
            }

            foreach (string stamp in Stamps())
            {
                if (!DateTime.TryParseExact(stamp, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date) || date >= today.AddDays(-_keepDays)) continue;
                if (_indexing.Contains(stamp)) continue;
                if (_writers.TryGetValue(stamp, out DayWriter? open))
                {
                    open.Dispose();
                    _writers.Remove(stamp);
                }

                foreach (string file in new[] { LinesFile(stamp), IndexFile(stamp), NamesFile(stamp), RollupFile(stamp), RollupFile(stamp) + ".tmp" }) Delete(file);
                _openRollups.Remove(stamp);
                Forget(stamp);
            }
        }

        private static void Delete(string file)
        {
            try
            {
                if (File.Exists(file)) File.Delete(file);
            }
            catch (IOException)
            {
                // Tried again tomorrow.
            }
            catch (UnauthorizedAccessException)
            {
                // Tried again tomorrow.
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                foreach (DayWriter writer in _writers.Values) writer.Dispose();
                _writers.Clear();
            }
        }

        // ---- Reading ----

        /// <summary>The most recent events, oldest first, read through the newest days' indexes.</summary>
        public IReadOnlyList<PanelEvent> LoadRecent(int max)
        {
            var top = new TopPicks(Math.Max(1, max), byTime: false);
            int days = 0;
            foreach (string stamp in Stamps().OrderByDescending(s => s, StringComparer.Ordinal))
            {
                // A late event can be in the day before, with a higher number than today's first; two days are always looked at.
                if (top.Full && days >= 2) break;
                DayIndex? index = Index(stamp);
                if (index == null) continue;
                days++;
                for (int i = index.Count - 1; i >= 0; i--)
                {
                    if (!index.Records[i].IsAmendment && index.Records[i].Number > 0) top.Offer(new Pick(stamp, index, i));
                }
            }

            List<PanelEvent> events = ReadEvents(top.Picks());
            events.Sort((a, b) => a.Number.CompareTo(b.Number));
            return events;
        }

        /// <summary>Every kept event from <paramref name="from"/> to <paramref name="to"/>, oldest first. Reads each one: for short stretches only.</summary>
        public IReadOnlyList<PanelEvent> Load(DateTimeOffset from, DateTimeOffset to)
        {
            var picks = new List<Pick>();
            long a = from.UtcTicks, b = to.UtcTicks;
            foreach (string stamp in StampsBetween(from, to))
            {
                DayIndex? index = Index(stamp);
                if (index == null) continue;
                for (int i = 0; i < index.Count; i++)
                {
                    IndexRecord r = index.Records[i];
                    if (!r.IsAmendment && r.Number > 0 && r.Ticks >= a && r.Ticks <= b) picks.Add(new Pick(stamp, index, i));
                }
            }

            List<PanelEvent> events = ReadEvents(picks);
            events.Sort((x, y) => x.Number.CompareTo(y.Number));
            return events;
        }

        /// <summary>
        /// Answers a search from the days' indexes: every line is checked against the filters without being
        /// read, and only the newest that match (no more than asked for) are read from the files.
        /// The same answer as <see cref="EventSearch.Run"/> over every event.
        /// </summary>
        public EventSearchResult Search(EventQuery query)
        {
            if (query is null) throw new ArgumentNullException(nameof(query));

            var top = new TopPicks(Math.Max(1, query.Max), byTime: true);
            int total = 0;
            long a = query.From.UtcTicks, b = query.To.UtcTicks;
            var kindWanted = new bool[256];
            foreach (PanelEventKind kind in Enum.GetValues(typeof(PanelEventKind))) kindWanted[(int)kind] = EventList.Matches(query.Type, kind);

            foreach (string stamp in StampsBetween(query.From, query.To).OrderByDescending(s => s, StringComparer.Ordinal))
            {
                DayIndex? index = Index(stamp);
                if (index == null) continue;
                var matcher = new Matcher(index, query.PanelId, query.Find);
                if (matcher.Impossible) continue;

                for (int i = index.Count - 1; i >= 0; i--)
                {
                    IndexRecord r = index.Records[i];
                    if (r.IsAmendment || r.Number <= 0 || r.Ticks < a || r.Ticks > b || !kindWanted[r.Kind] || !matcher.Matches(r)) continue;
                    total++;
                    top.Offer(new Pick(stamp, index, i));
                }
            }

            List<PanelEvent> events = ReadEvents(top.Picks());
            events.Sort((x, y) => x.At != y.At ? x.At.CompareTo(y.At) : x.Number.CompareTo(y.Number));
            return new EventSearchResult(total, events);
        }

        public IReadOnlyList<PanelEvent> Before(long number, DateTimeOffset from, int max)
        {
            var top = new TopPicks(Math.Max(1, max), byTime: false);
            long a = from.UtcTicks;
            foreach (string stamp in Stamps().Where(s => DayOverlaps(s, from, DateTimeOffset.MaxValue)).OrderByDescending(s => s, StringComparer.Ordinal))
            {
                DayIndex? index = Index(stamp);
                if (index == null) continue;
                for (int i = index.Count - 1; i >= 0; i--)
                {
                    IndexRecord r = index.Records[i];
                    if (!r.IsAmendment && r.Number > 0 && r.Number < number && r.Ticks >= a) top.Offer(new Pick(stamp, index, i));
                }
            }

            List<PanelEvent> events = ReadEvents(top.Picks());
            events.Sort((x, y) => x.Number.CompareTo(y.Number));
            return events;
        }

        public IReadOnlyList<PanelEvent> ReportFacts(ReportQuery query, DateTimeOffset now)
        {
            if (query is null) throw new ArgumentNullException(nameof(query));
            if (!ReportRollup.FromHistory(query.Kind)) return Array.Empty<PanelEvent>();

            // Each report reads only the parts of the rollups it counts from, and counts a few days side by
            // side: only those few days' lines are in memory at once, and what they come to is small.
            bool[] parts = ReportRollup.PartsFor(query.Kind);
            List<string> stamps = StampsBetween(ReportBuilder.LoadFrom(query.Range, now), now).OrderBy(s => s, StringComparer.Ordinal).ToList();
            var tallies = new ReportRollup.Tally?[stamps.Count];
            var options = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2)) };
            System.Threading.Tasks.Parallel.For(0, stamps.Count, options, i =>
            {
                DayRollup? day = IsClosed(stamps[i]) ? ClosedRollup(stamps[i], parts) : OpenDayRollup(stamps[i]);
                if (day == null) return;
                var tally = new ReportRollup.Tally(query, now);
                tally.Add(day);
                tallies[i] = tally;
            });

            var all = new ReportRollup.Tally(query, now);
            foreach (ReportRollup.Tally? tally in tallies)
            {
                if (tally != null) all.Add(tally);
            }

            return all.Facts();
        }

        // ---- Rollups ----

        /// <summary>
        /// Days before yesterday are over: a late event can still belong to yesterday. Their rollups are
        /// saved; yesterday's and today's are counted as they are asked for.
        /// </summary>
        private bool IsClosed(string stamp) => string.CompareOrdinal(stamp, Stamp(_utcNow().AddDays(-1))) < 0;

        /// <summary>A day that is over: its rollup from its file, else made from its index and saved.</summary>
        private DayRollup? ClosedRollup(string stamp, bool[]? parts)
        {
            string file = RollupFile(stamp);
            try
            {
                if (File.Exists(file)) return ReportRollup.ReadFile(file, parts);
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException)
            {
                // Being made again by another report, or to be made below.
            }

            // One at a time, so a day is made once however many reports want it.
            lock (_rollupGate)
            {
                try
                {
                    if (File.Exists(file)) return ReportRollup.ReadFile(file, parts);
                }
                catch (Exception ex) when (ex is IOException || ex is FormatException)
                {
                    // Made again below.
                }

                DayIndex? index = Index(stamp);
                if (index == null) return null;
                DayRollup day = RollupFrom(stamp, index);
                try
                {
                    ReportRollup.WriteFile(file, day);
                }
                catch (IOException)
                {
                    // Made again next time.
                }
                catch (UnauthorizedAccessException)
                {
                    // Made again next time.
                }

                return day;
            }
        }

        /// <summary>Yesterday's or today's rollup, brought up to date with what was written since it was last asked for.</summary>
        private DayRollup? OpenDayRollup(string stamp)
        {
            DayIndex? index = Index(stamp);
            return index == null ? null : RollupFrom(stamp, index);
        }

        /// <summary>A day's rollup from its index, carrying on from what was counted of it before.</summary>
        private DayRollup RollupFrom(string stamp, DayIndex index)
        {
            OpenRollup? open;
            lock (_gate)
            {
                if (!_openRollups.TryGetValue(stamp, out open) || open.Fed > index.Count)
                {
                    open = new OpenRollup(new RollupBuilder(DayOf(stamp)));
                    if (!IsClosed(stamp)) _openRollups[stamp] = open;
                }
            }

            lock (open)
            {
                for (int i = open.Fed; i < index.Count; i++)
                {
                    IndexRecord r = index.Records[i];
                    if (r.IsAmendment) open.Builder.Named(r.Number, index.Name(r.By));
                    else open.Builder.Add(r.Number, r.Ticks, (PanelEventKind)r.Kind, index.Name(r.Panel), index.Name(r.PanelName), r.Point, index.Name(r.PointName), index.Name(r.By));
                }

                open.Fed = Math.Max(open.Fed, index.Count);
                return open.Builder.Build();
            }
        }

        private sealed class OpenRollup
        {
            public OpenRollup(RollupBuilder builder)
            {
                Builder = builder;
            }

            public RollupBuilder Builder { get; }

            /// <summary>How many of the day's index records it has counted.</summary>
            public int Fed { get; set; }
        }

        // ---- Days, indexes and lines ----

        /// <summary>
        /// A day's index, up to date with its file. Made, or completed, when it is missing or behind:
        /// a day written before there were indexes, or one the server was writing when it stopped.
        /// The days being written are in memory as they are written; a few others are kept after they are read.
        /// </summary>
        private DayIndex? Index(string stamp)
        {
            lock (_gate)
            {
                while (true)
                {
                    if (_writers.TryGetValue(stamp, out DayWriter? writer)) return writer.Snapshot();
                    for (LinkedListNode<KeyValuePair<string, DayIndex>>? n = _held.First; n != null; n = n.Next)
                    {
                        if (n.Value.Key != stamp) continue;
                        _held.Remove(n);
                        _held.AddFirst(n);
                        return n.Value.Value;
                    }

                    if (!_indexing.Contains(stamp)) break;
                    Monitor.Wait(_gate);
                }

                _indexing.Add(stamp);
            }

            // Read, and made if need be, without holding up the writing of new events.
            DayIndex? index = null;
            try
            {
                string lines = LinesFile(stamp);
                if (File.Exists(lines))
                {
                    index = DayIndex.Read(IndexFile(stamp), NamesFile(stamp));
                    if (index.Count == 0 || index.CoveredBytes < new FileInfo(lines).Length - 2)
                    {
                        // Missing or behind: the writer completes it as it opens, and is closed again at once.
                    Directory.CreateDirectory(Path.Combine(_folder, IndexFolder));
                        using (DayWriter made = DayWriter.Open(lines, IndexFile(stamp), NamesFile(stamp)))
                        {
                            index = made.Snapshot();
                        }
                    }
                }
            }
            finally
            {
                lock (_gate)
                {
                    _indexing.Remove(stamp);
                    if (index != null) Hold(stamp, index);
                    Monitor.PulseAll(_gate);
                }
            }

            return index;
        }

        /// <summary>Called while holding the lock.</summary>
        private void Hold(string stamp, DayIndex index)
        {
            Forget(stamp);
            _held.AddFirst(new KeyValuePair<string, DayIndex>(stamp, index));
            while (_held.Count > IndexesHeld) _held.RemoveLast();
        }

        /// <summary>Called while holding the lock.</summary>
        private void Forget(string stamp)
        {
            for (LinkedListNode<KeyValuePair<string, DayIndex>>? n = _held.First; n != null; n = n.Next)
            {
                if (n.Value.Key != stamp) continue;
                _held.Remove(n);
                return;
            }
        }

        /// <summary>The events picked, read from their lines, with the names they were given afterwards.</summary>
        private List<PanelEvent> ReadEvents(IEnumerable<Pick> picks)
        {
            var events = new List<PanelEvent>();
            foreach (IGrouping<string, Pick> day in picks.GroupBy(p => p.Stamp))
            {
                string file = LinesFile(day.Key);
                if (!File.Exists(file)) continue;
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    foreach (Pick pick in day.OrderBy(p => p.Index.Records[p.At].Offset))
                    {
                        IndexRecord r = pick.Index.Records[pick.At];
                        var bytes = new byte[r.Length];
                        stream.Position = r.Offset;
                        int read = 0;
                        while (read < bytes.Length)
                        {
                            int n = stream.Read(bytes, read, bytes.Length - read);
                            if (n <= 0) break;
                            read += n;
                        }

                        if (read < bytes.Length || !LinkJson.TryReadEvent(Encoding.UTF8.GetString(bytes, 0, read).TrimEnd('\r'), out PanelEvent? e) || e == null) continue;
                        if (e.By.Length == 0 && pick.Index.Amended.TryGetValue(e.Number, out int named)) e = e with { By = pick.Index.Name(named) };
                        events.Add(e);
                    }
                }
            }

            return events;
        }

        private List<string> Stamps()
        {
            var stamps = new List<string>();
            if (!Directory.Exists(_folder)) return stamps;
            foreach (string file in Directory.GetFiles(_folder, Prefix + "*" + Suffix))
            {
                string name = Path.GetFileName(file);
                string stamp = name.Substring(Prefix.Length, Math.Max(0, name.Length - Prefix.Length - Suffix.Length));
                if (stamp.Length == 8 && stamp.All(char.IsDigit)) stamps.Add(stamp);
            }

            return stamps;
        }

        private IEnumerable<string> StampsBetween(DateTimeOffset from, DateTimeOffset to) =>
            Stamps().Where(s => DayOverlaps(s, from, to));

        private static bool DayOverlaps(string stamp, DateTimeOffset from, DateTimeOffset to)
        {
            if (!DateTime.TryParseExact(stamp, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day)) return false;
            return day.AddDays(1).Ticks > from.UtcTicks && day.Ticks <= to.UtcTicks;
        }

        private static DateTime DayOf(string stamp) =>
            DateTime.SpecifyKind(DateTime.ParseExact(stamp, "yyyyMMdd", CultureInfo.InvariantCulture), DateTimeKind.Utc);

        private static string Stamp(DateTime utc) => utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        private string LinesFile(string stamp) => Path.Combine(_folder, Prefix + stamp + Suffix);

        private string IndexFile(string stamp) => Path.Combine(_folder, IndexFolder, Prefix + stamp + ".idx");

        private string NamesFile(string stamp) => Path.Combine(_folder, IndexFolder, Prefix + stamp + ".names");

        private string RollupFile(string stamp) => Path.Combine(_folder, IndexFolder, Prefix + stamp + ".rollup");

        /// <summary>One event chosen from a day's index, by its place in the index.</summary>
        private readonly struct Pick
        {
            public Pick(string stamp, DayIndex index, int at)
            {
                Stamp = stamp;
                Index = index;
                At = at;
            }

            public string Stamp { get; }

            public DayIndex Index { get; }

            public int At { get; }

            public long Ticks => Index.Records[At].Ticks;

            public long Number => Index.Records[At].Number;
        }

        /// <summary>Keeps the newest few of what is offered, by time then number, or by number alone: a small heap, never all of it.</summary>
        private sealed class TopPicks
        {
            private readonly int _max;
            private readonly bool _byTime;
            private readonly List<Pick> _heap = new List<Pick>();

            public TopPicks(int max, bool byTime)
            {
                _max = max;
                _byTime = byTime;
            }

            public bool Full => _heap.Count >= _max;

            private int Compare(Pick a, Pick b)
            {
                if (_byTime && a.Ticks != b.Ticks) return a.Ticks.CompareTo(b.Ticks);
                return a.Number.CompareTo(b.Number);
            }

            public void Offer(Pick pick)
            {
                if (_heap.Count < _max)
                {
                    _heap.Add(pick);
                    int i = _heap.Count - 1;
                    while (i > 0)
                    {
                        int parent = (i - 1) / 2;
                        if (Compare(_heap[i], _heap[parent]) >= 0) break;
                        (_heap[i], _heap[parent]) = (_heap[parent], _heap[i]);
                        i = parent;
                    }

                    return;
                }

                if (Compare(pick, _heap[0]) <= 0) return;
                _heap[0] = pick;
                int at = 0;
                while (true)
                {
                    int left = 2 * at + 1, right = left + 1, smallest = at;
                    if (left < _heap.Count && Compare(_heap[left], _heap[smallest]) < 0) smallest = left;
                    if (right < _heap.Count && Compare(_heap[right], _heap[smallest]) < 0) smallest = right;
                    if (smallest == at) break;
                    (_heap[at], _heap[smallest]) = (_heap[smallest], _heap[at]);
                    at = smallest;
                }
            }

            public IReadOnlyList<Pick> Picks() => _heap;
        }

        /// <summary>
        /// Whether an indexed line matches a panel and the words the operator typed, as
        /// <see cref="EventList.Finds"/> decides it for an event, worked out once per day against the
        /// day's table of names, so no line has to be read to know.
        /// </summary>
        private sealed class Matcher
        {
            private readonly DayIndex _index;
            private readonly int _panel = -1;
            private readonly List<(HashSet<int> Names, bool[] Kinds, int? Number)> _words = new List<(HashSet<int>, bool[], int?)>();

            public Matcher(DayIndex index, Guid? panel, string? find)
            {
                _index = index;
                if (panel != null)
                {
                    string wanted = panel.Value.ToString("D");
                    _panel = -2;
                    for (int i = 1; i < index.Names.Count; i++)
                    {
                        if (string.Equals(index.Names[i], wanted, StringComparison.OrdinalIgnoreCase))
                        {
                            _panel = i;
                            break;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(find)) return;
                foreach (string word in find!.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var names = new HashSet<int>();
                    for (int i = 1; i < index.Names.Count; i++)
                    {
                        if (index.Names[i].IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) names.Add(i);
                    }

                    var kinds = new bool[256];
                    foreach (PanelEventKind kind in Enum.GetValues(typeof(PanelEventKind)))
                    {
                        kinds[(int)kind] = EventList.Label(kind).IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0
                            || EventCatalog.Of(kind).Name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
                    }

                    int? number = int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : (int?)null;
                    _words.Add((names, kinds, number));
                }
            }

            /// <summary>The panel asked for is not in this day at all.</summary>
            public bool Impossible => _panel == -2;

            public bool Matches(in IndexRecord r)
            {
                if (_panel >= 0 && r.Panel != _panel) return false;
                if (_words.Count == 0) return true;

                int by = _index.ByOf(r);
                foreach ((HashSet<int> names, bool[] kinds, int? number) in _words)
                {
                    bool found = (number != null && (r.Point == number.Value || r.Area == number.Value))
                        || names.Contains(r.PointName) || names.Contains(r.AreaName) || names.Contains(r.PanelName) || names.Contains(by)
                        || kinds[r.Kind];
                    if (!found) return false;
                }

                return true;
            }
        }

        /// <summary>
        /// Writes one day: its lines, its index and its table of names, each only ever added to, and holds
        /// the day's index in memory as it grows. Nothing is held open between writes: each write opens
        /// the files, adds to their ends and closes them again, so anything else may read them at any time.
        /// Opening it completes an index that is missing or behind its file, so every line is indexed.
        /// </summary>
        private sealed class DayWriter : IDisposable
        {
            private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

            private readonly string _linesFile;
            private readonly string _indexFile;
            private readonly string _namesFile;
            private readonly Dictionary<string, int> _nameIds = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly MemoryStream _pendingLines = new MemoryStream();
            private readonly MemoryStream _pendingNames = new MemoryStream();

            // Grown by copying, never changed in place once written: a snapshot handed out stays as it was.
            private IndexRecord[] _held;
            private int _count;
            private int _written;
            private string[] _nameList;
            private int _nameCount;
            private long _covered;

            /// <summary>Where the file ends, as far as this writer knows: where the next line goes.</summary>
            private long _end;

            /// <summary>When it last wrote, as <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> counts.</summary>
            public long LastWritten { get; private set; } = System.Diagnostics.Stopwatch.GetTimestamp();

            private DayWriter(string linesFile, string indexFile, string namesFile, DayIndex existing, long end)
            {
                _linesFile = linesFile;
                _indexFile = indexFile;
                _namesFile = namesFile;
                _held = new IndexRecord[Math.Max(1024, existing.Count * 2)];
                Array.Copy(existing.Records, _held, existing.Count);
                _count = _written = existing.Count;
                _covered = existing.CoveredBytes;
                _end = end;
                _nameList = new string[Math.Max(256, existing.Names.Count * 2)];
                _nameList[0] = string.Empty;
                for (int i = 1; i < existing.Names.Count; i++)
                {
                    _nameList[i] = existing.Names[i];
                    if (!_nameIds.ContainsKey(existing.Names[i])) _nameIds[existing.Names[i]] = i;
                }

                _nameCount = Math.Max(1, existing.Names.Count);
            }

            public static DayWriter Open(string linesFile, string indexFile, string namesFile)
            {
                // A table of names that ends part way through a name lost that name: it is cut back to the last whole one.
                TrimToLastLine(namesFile);
                DayIndex existing = DayIndex.Read(indexFile, namesFile);
                long length = File.Exists(linesFile) ? new FileInfo(linesFile).Length : 0;

                // Whole records only, after the header. An index that is not this version's, or names a name the
                // table lost, or a line the file does not have, is made again from the start.
                bool sound = existing.Count > 0 && HeaderIs(indexFile)
                    && existing.Records.Take(existing.Count).All(r => Within(r, existing.Names.Count) && r.Offset + (long)r.Length <= length);
                using (var index = new FileStream(indexFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (sound)
                    {
                        index.SetLength(DayIndex.Header.Length + (long)existing.Count * IndexRecord.Size);
                    }
                    else
                    {
                        index.SetLength(0);
                        index.Write(DayIndex.Header, 0, DayIndex.Header.Length);
                        existing = new DayIndex(Array.Empty<IndexRecord>(), 0, existing.Names, 0);
                    }
                }

                var writer = new DayWriter(linesFile, indexFile, namesFile, existing, length);
                writer.IndexFrom(existing.Count == 0 ? 0 : existing.CoveredBytes + 1);
                writer.Flush();
                return writer;
            }

            private static bool HeaderIs(string indexFile)
            {
                using (var index = new FileStream(indexFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var header = new byte[DayIndex.Header.Length];
                    int read = index.Read(header, 0, header.Length);
                    return read == header.Length && header.SequenceEqual(DayIndex.Header);
                }
            }

            private static bool Within(IndexRecord r, int names) =>
                r.Panel < names && r.PanelName < names && r.AreaName < names && r.PointName < names && r.By < names;

            private static void TrimToLastLine(string file)
            {
                if (!File.Exists(file)) return;
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                {
                    long end = stream.Length;
                    while (end > 0)
                    {
                        stream.Position = end - 1;
                        if (stream.ReadByte() == '\n') break;
                        end--;
                    }

                    if (end != stream.Length) stream.SetLength(end);
                }
            }

            /// <summary>Indexes the lines from the start of a line to the end of the file: what was written without being indexed.</summary>
            private void IndexFrom(long start)
            {
                if (start >= _end) return;

                bool cutShort;
                using (var lines = new FileStream(_linesFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    lines.Position = start;
                    var buffer = new byte[1 << 16];
                    var line = new MemoryStream();
                    long lineStart = start, position = start;
                    int read;
                    while (position < _end && (read = lines.Read(buffer, 0, (int)Math.Min(buffer.Length, _end - position))) > 0)
                    {
                        for (int i = 0; i < read; i++)
                        {
                            position++;
                            if (buffer[i] != (byte)'\n')
                            {
                                line.WriteByte(buffer[i]);
                                continue;
                            }

                            IndexLine(line, lineStart);
                            line.SetLength(0);
                            lineStart = position;
                        }
                    }

                    cutShort = line.Length > 0;
                }

                // A last line without its end was cut short by a power loss: it is not indexed, and the next line starts after it.
                if (cutShort) _pendingLines.WriteByte((byte)'\n');
            }

            private void IndexLine(MemoryStream line, long start)
            {
                int length = (int)line.Length;
                string text = Utf8.GetString(line.GetBuffer(), 0, length).TrimEnd('\r');
                if (LinkJson.TryReadEvent(text, out PanelEvent? e) && e != null)
                {
                    if (e.Number > 0) Record(e, start, length, false);
                }
                else if (LinkJson.TryReadEventName(text, out long number, out string by))
                {
                    Record(new PanelEvent(number, DateTimeOffset.MinValue, PanelEventKind.PanelOnline, Guid.Empty, string.Empty, 0, string.Empty, 0, string.Empty, by), start, length, true);
                }
            }

            public void Append(PanelEvent e)
            {
                byte[] bytes = Utf8.GetBytes(LinkJson.WriteEvent(e) + "\n");
                long start = _end + _pendingLines.Length;
                _pendingLines.Write(bytes, 0, bytes.Length);
                Record(e, start, bytes.Length - 1, false);
            }

            public void Amend(PanelEvent named)
            {
                byte[] bytes = Utf8.GetBytes(LinkJson.WriteEventName(named.Number, named.By) + "\n");
                long start = _end + _pendingLines.Length;
                _pendingLines.Write(bytes, 0, bytes.Length);
                Record(named, start, bytes.Length - 1, true);
            }

            private void Record(PanelEvent e, long start, int length, bool amendment)
            {
                var r = new IndexRecord
                {
                    Number = e.Number,
                    Ticks = amendment ? 0 : e.At.UtcTicks,
                    Offset = (int)start,
                    Length = length,
                    Flags = amendment ? IndexRecord.AmendFlag : (byte)0,
                    By = NameId(e.By),
                };

                if (!amendment)
                {
                    r.Panel = NameId(e.PanelId.ToString("D"));
                    r.Kind = (byte)e.Kind;
                    r.Area = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, e.AreaNumber));
                    r.Point = e.PointNumber;
                    r.PanelName = NameId(e.PanelName);
                    r.AreaName = NameId(e.AreaName);
                    r.PointName = NameId(e.PointName);
                }

                if (_count == _held.Length)
                {
                    var grown = new IndexRecord[_held.Length * 2];
                    Array.Copy(_held, grown, _count);
                    _held = grown;
                }

                _held[_count++] = r;
            }

            private int NameId(string name)
            {
                string clean = DayIndex.Clean(name);
                if (clean.Length == 0) return 0;
                if (_nameIds.TryGetValue(clean, out int id)) return id;

                id = _nameCount;
                if (_nameCount == _nameList.Length)
                {
                    var grown = new string[_nameList.Length * 2];
                    Array.Copy(_nameList, grown, _nameCount);
                    _nameList = grown;
                }

                _nameList[_nameCount++] = clean;
                _nameIds[clean] = id;
                byte[] bytes = Utf8.GetBytes(clean + "\n");
                _pendingNames.Write(bytes, 0, bytes.Length);
                return id;
            }

            /// <summary>The index as it is now, up to the last write. Later writes do not change it.</summary>
            public DayIndex Snapshot() => new DayIndex(_held, _written, new ArraySegment<string>(_nameList, 0, _nameCount), _covered);

            /// <summary>
            /// Writes what was added since the last time, one write to each file: names first, then lines,
            /// then the index, so an index record never points at what is not yet on disk. Something else
            /// that added to the day's file in the meantime is left where it is, and the lines go after it.
            /// </summary>
            public void Flush()
            {
                if (_pendingLines.Length > 0) LastWritten = System.Diagnostics.Stopwatch.GetTimestamp();
                if (_pendingNames.Length > 0)
                {
                    using (var names = new FileStream(_namesFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    {
                        _pendingNames.WriteTo(names);
                    }

                    _pendingNames.SetLength(0);
                }

                if (_pendingLines.Length > 0)
                {
                    using (var lines = new FileStream(_linesFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    {
                        long shift = lines.Length - _end;
                        if (shift != 0)
                        {
                            for (int i = _written; i < _count; i++)
                            {
                                if (_held[i].Offset >= _end) _held[i].Offset = (int)(_held[i].Offset + shift);
                            }
                        }

                        _pendingLines.WriteTo(lines);
                        _end = lines.Length;
                    }

                    _pendingLines.SetLength(0);
                }

                if (_count > _written)
                {
                    var bytes = new MemoryStream((_count - _written) * IndexRecord.Size);
                    using (var w = new BinaryWriter(bytes, Utf8, leaveOpen: true))
                    {
                        for (int i = _written; i < _count; i++)
                        {
                            _held[i].Write(w);
                            _covered = Math.Max(_covered, (long)_held[i].Offset + _held[i].Length);
                        }
                    }

                    using (var index = new FileStream(_indexFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    {
                        bytes.WriteTo(index);
                    }

                    _written = _count;
                }
            }

            public void Dispose() => Flush();
        }
    }
}
