using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using XpIntrusion.Core.Events;

namespace XpIntrusion.Core.Reports
{
    /// <summary>
    /// What a day's history comes to for reports, counted by the hour in universal time: far fewer lines
    /// than the day's events, so a report over 90 days reads 90 small files instead of millions of events.
    ///
    /// It keeps exactly what the reports read, in four parts:
    /// <list type="bullet">
    /// <item>Places: alarms, troubles, bypasses, arming and doors, counted per hour, panel, kind and point,
    /// with the names the newest of them had (a report labels a point with the name it had last).</item>
    /// <item>People: everything a person can do, counted per hour, panel, kind and the name it carries, with
    /// the number of the first (a report spells a person as the first event did).</item>
    /// <item>Seen: each panel's first event in each hour, whatever it was, for which panels the history
    /// names and when it begins.</item>
    /// <item>Connection: every panel offline and online as it happened, since a report measures the time between.</item>
    /// </list>
    /// Doors and windows opening and closing (points faulted and restored), most of a day's events, are
    /// in no report and are only seen.
    /// </summary>
    public static class ReportRollup
    {
        internal const byte Places = 0;
        internal const byte People = 1;
        internal const byte Seen = 2;
        internal const byte Connection = 3;

        private static readonly byte[] Header = { (byte)'X', (byte)'P', (byte)'R', (byte)'U' };
        private const int Version = 1;

        internal static bool IsPlace(PanelEventKind kind)
        {
            switch (kind)
            {
                case PanelEventKind.PointAlarm:
                case PanelEventKind.PointBypassed:
                case PanelEventKind.PointTrouble:
                case PanelEventKind.AreaAllOn:
                case PanelEventKind.AreaPartOn:
                case PanelEventKind.AreaDisarmed:
                case PanelEventKind.DoorCycled:
                case PanelEventKind.DoorUnlocked:
                case PanelEventKind.DoorSecured:
                case PanelEventKind.DoorTrouble:
                    return true;
                default:
                    return false;
            }
        }

        internal static bool IsPersonal(PanelEventKind kind)
        {
            switch (kind)
            {
                case PanelEventKind.AreaAllOn:
                case PanelEventKind.AreaPartOn:
                case PanelEventKind.AreaDisarmed:
                case PanelEventKind.PointBypassed:
                case PanelEventKind.PointUnbypassed:
                case PanelEventKind.DoorCycled:
                case PanelEventKind.DoorUnlocked:
                case PanelEventKind.DoorLocked:
                case PanelEventKind.DoorSecured:
                case PanelEventKind.OutputOn:
                case PanelEventKind.OutputOff:
                    return true;
                default:
                    return false;
            }
        }

        internal static bool IsConnection(PanelEventKind kind) => kind == PanelEventKind.PanelOnline || kind == PanelEventKind.PanelOffline;

        /// <summary>False for the reports on how a panel is set up now, which read no history.</summary>
        public static bool FromHistory(ReportKind kind) =>
            kind != ReportKind.UsersByGroup && kind != ReportKind.Devices && kind != ReportKind.Schedules;

        /// <summary>The parts of a day's rollup a report reads: places, people, seen, connection.</summary>
        internal static bool[] PartsFor(ReportKind kind) =>
            kind == ReportKind.ActivityByPerson ? new[] { false, true, true, false }
            : kind == ReportKind.PanelConnection ? new[] { false, false, true, true }
            : new[] { true, false, true, false };

        /// <summary>
        /// Whether a report counts this kind of event at all. Each report counts only a few kinds, and
        /// leaving out the rest (most are doors and arming) is most of what makes a long report quick.
        /// </summary>
        internal static bool Counts(ReportKind report, PanelEventKind kind)
        {
            switch (report)
            {
                case ReportKind.AlarmSummary:
                case ReportKind.AlarmsByPoint:
                case ReportKind.AlarmsByTimeOfDay:
                    return kind == PanelEventKind.PointAlarm;
                case ReportKind.ArmingActivity:
                    return kind == PanelEventKind.AreaAllOn || kind == PanelEventKind.AreaPartOn || kind == PanelEventKind.AreaDisarmed;
                case ReportKind.BypassedPoints:
                    return kind == PanelEventKind.PointBypassed;
                case ReportKind.Troubles:
                    return kind == PanelEventKind.PointTrouble;
                case ReportKind.DoorActivity:
                    return kind == PanelEventKind.DoorCycled || kind == PanelEventKind.DoorUnlocked || kind == PanelEventKind.DoorSecured || kind == PanelEventKind.DoorTrouble;
                case ReportKind.ActivityByPerson:
                    return IsPersonal(kind);
                case ReportKind.PanelConnection:
                    return IsConnection(kind);
                default:
                    return false;
            }
        }

        /// <summary>Saves a day's rollup: a header, the names, then each part's lines, so a report reads only the parts it needs.</summary>
        internal static void WriteFile(string file, DayRollup day)
        {
            string temporary = file + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var w = new BinaryWriter(stream, new UTF8Encoding(false)))
            {
                w.Write(Header);
                w.Write(Version);
                w.Write(day.Day.Ticks);
                w.Write(day.Names.Count);
                foreach (string name in day.Names) w.Write(name);

                List<RollupRow>[] parts = Enumerable.Range(0, 4).Select(_ => new List<RollupRow>()).ToArray();
                foreach (RollupRow row in day.Rows) parts[row.Part].Add(row);
                foreach (List<RollupRow> part in parts) w.Write(part.Count);
                foreach (List<RollupRow> part in parts)
                {
                    foreach (RollupRow row in part) row.Write(w);
                }
            }

            if (File.Exists(file)) File.Delete(file);
            File.Move(temporary, file);
        }

        /// <summary>Reads a day's rollup, only the parts asked for.</summary>
        /// <exception cref="FormatException">The file is not a rollup this version can read.</exception>
        internal static DayRollup ReadFile(string file, bool[]? parts = null)
        {
            byte[] bytes = DayIndex.ReadShared(file);
            using (var r = new BinaryReader(new MemoryStream(bytes, false), new UTF8Encoding(false)))
            {
                try
                {
                    byte[] header = r.ReadBytes(Header.Length);
                    if (!header.SequenceEqual(Header) || r.ReadInt32() != Version) throw new FormatException("Not a rollup.");
                    var day = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
                    int nameCount = r.ReadInt32();
                    var names = new string[nameCount];
                    for (int i = 0; i < nameCount; i++) names[i] = r.ReadString();

                    var counts = new int[4];
                    for (int i = 0; i < 4; i++) counts[i] = r.ReadInt32();
                    long at = r.BaseStream.Position;
                    if (counts.Any(c => c < 0) || at + counts.Sum(c => (long)c) * RollupRow.Size > bytes.Length) throw new FormatException("The rollup is cut short.");

                    // The lines straight from the bytes: a long report reads millions of them.
                    var rows = new List<RollupRow>();
                    for (int part = 0; part < 4; part++)
                    {
                        if (parts == null || parts[part])
                        {
                            for (int i = 0; i < counts[part]; i++) rows.Add(RollupRow.Read(bytes, (int)at + i * RollupRow.Size, (byte)part));
                        }

                        at += (long)counts[part] * RollupRow.Size;
                    }

                    return new DayRollup(day, names, rows);
                }
                catch (EndOfStreamException ex)
                {
                    throw new FormatException("The rollup is cut short.", ex);
                }
            }
        }

        /// <summary>
        /// The events a report is worked out from, out of the days' rollups: one for each thing counted on
        /// each of the reader's days (each hour, for alarms), standing for as many events as it counts
        /// (<see cref="PanelEvent.Weight"/>). Built for the report asked for: the same report from these
        /// as from every event, for a reader whose offset from universal time is in whole hours.
        /// </summary>
        public static IReadOnlyList<PanelEvent> Facts(ReportQuery query, IEnumerable<DayRollup> days, DateTimeOffset now)
        {
            if (query is null) throw new ArgumentNullException(nameof(query));
            if (days is null) throw new ArgumentNullException(nameof(days));
            if (!FromHistory(query.Kind)) return Array.Empty<PanelEvent>();

            var tally = new Tally(query, now);
            foreach (DayRollup day in days) tally.Add(day);
            return tally.Facts();
        }

        /// <summary>
        /// What the days' rollups come to for one report, so far. Each day can be counted on its own and the
        /// counts put together after, in any order: a long report counts its days side by side.
        /// </summary>
        internal sealed class Tally
        {
            private readonly ReportQuery _query;
            private readonly bool _people;
            private readonly long _first;
            private readonly long _last;
            private readonly TimeSpan _offset;
            private readonly Dictionary<(DateTime Slot, PanelEventKind Kind, Guid Panel, int Point), Counted> _places = new Dictionary<(DateTime, PanelEventKind, Guid, int), Counted>();
            private readonly Dictionary<(DateTime Slot, PanelEventKind Kind, Guid Panel, string By), Counted> _persons = new Dictionary<(DateTime, PanelEventKind, Guid, string), Counted>();
            private readonly Dictionary<Guid, Counted> _seen = new Dictionary<Guid, Counted>();
            private readonly List<PanelEvent> _exact = new List<PanelEvent>();

            public Tally(ReportQuery query, DateTimeOffset now)
            {
                _query = query;
                _people = query.Kind == ReportKind.ActivityByPerson;
                _first = ReportBuilder.LoadFrom(query.Range, now).UtcTicks;
                _last = now.UtcTicks;
                _offset = now.Offset;
            }

            public void Add(DayRollup day)
            {
                var panels = new Guid?[day.Names.Count];
                Guid? PanelOf(int id)
                {
                    if (id <= 0 || id >= panels.Length) return null;
                    if (panels[id] == null) panels[id] = Guid.TryParse(day.Names[id], out Guid g) ? g : Guid.Empty;
                    return panels[id] == Guid.Empty ? null : panels[id];
                }

                foreach (RollupRow row in day.Rows)
                {
                    long hour = day.Day.Ticks + row.Hour * TimeSpan.TicksPerHour;
                    if (hour + TimeSpan.TicksPerHour <= _first || hour > _last) continue;
                    if (_people ? row.Part == Places || row.Part == Connection : row.Part == People) continue;
                    if (row.Part != Seen && !Counts(_query.Kind, (PanelEventKind)row.Kind)) continue;
                    Guid? panel = PanelOf(row.Panel);
                    if (panel == null || (_query.PanelId != null && panel.Value != _query.PanelId.Value)) continue;

                    var kind = (PanelEventKind)row.Kind;
                    switch (row.Part)
                    {
                        case Places:
                        {
                            // Alarms keep their hour, for the report by time of day; the rest are counted by the reader's day.
                            DateTime slot = kind == PanelEventKind.PointAlarm
                                ? new DateTime(hour, DateTimeKind.Utc)
                                : new DateTimeOffset(hour, TimeSpan.Zero).ToOffset(_offset).Date;
                            Place((slot, kind, panel.Value, row.Point), new Counted { Count = row.Count, Ticks = row.Ticks, Number = row.Number, Name = day.Name(row.Name), PanelName = day.Name(row.PanelName) });
                            break;
                        }

                        case People:
                        {
                            DateTime slot = new DateTimeOffset(hour, TimeSpan.Zero).ToOffset(_offset).Date;
                            Person((slot, kind, _query.PanelId == null ? Guid.Empty : panel.Value, day.Name(row.Name)), new Counted { Count = row.Count, Ticks = row.Ticks, Number = row.Number });
                            break;
                        }

                        case Seen:
                            See(panel.Value, new Counted { Count = 1, Ticks = row.Ticks, Number = row.Number, PanelName = day.Name(row.PanelName) });
                            break;

                        default:
                            if (row.Ticks >= _first && row.Ticks <= _last)
                            {
                                _exact.Add(new PanelEvent(row.Number, new DateTimeOffset(row.Ticks, TimeSpan.Zero), kind, panel.Value, day.Name(row.PanelName), 0, string.Empty, 0, string.Empty));
                            }

                            break;
                    }
                }
            }

            /// <summary>Puts another day's counts in with these.</summary>
            public void Add(Tally other)
            {
                foreach (var place in other._places) Place(place.Key, place.Value);
                foreach (var person in other._persons) Person(person.Key, person.Value);
                foreach (var panel in other._seen) See(panel.Key, panel.Value);
                _exact.AddRange(other._exact);
            }

            /// <summary>A place keeps the names of the newest event it counts.</summary>
            private void Place((DateTime, PanelEventKind, Guid, int) key, Counted add)
            {
                if (_places.TryGetValue(key, out Counted c))
                {
                    if (add.Ticks > c.Ticks || (add.Ticks == c.Ticks && add.Number > c.Number))
                    {
                        add.Count += c.Count;
                        c = add;
                    }
                    else
                    {
                        c.Count += add.Count;
                    }
                }
                else
                {
                    c = add;
                }

                _places[key] = c;
            }

            /// <summary>A person is spelled as the first event that names them.</summary>
            private void Person((DateTime, PanelEventKind, Guid, string) key, Counted add)
            {
                if (_persons.TryGetValue(key, out Counted c))
                {
                    if (add.Number < c.Number)
                    {
                        c.Number = add.Number;
                        c.Ticks = add.Ticks;
                    }

                    c.Count += add.Count;
                }
                else
                {
                    c = add;
                }

                _persons[key] = c;
            }

            /// <summary>A panel is named as its first event names it; its history begins with its earliest.</summary>
            private void See(Guid panel, Counted add)
            {
                if (_seen.TryGetValue(panel, out Counted c))
                {
                    if (add.Number < c.Number)
                    {
                        c.Number = add.Number;
                        c.PanelName = add.PanelName;
                    }

                    c.Ticks = Math.Min(c.Ticks, add.Ticks);
                }
                else
                {
                    c = add;
                }

                _seen[panel] = c;
            }

            public IReadOnlyList<PanelEvent> Facts()
            {
                var facts = new List<PanelEvent>(_exact.Count + _seen.Count + _places.Count + _persons.Count);
                facts.AddRange(_exact);

                // Which panels the history names, by the name of the first event of each, and when it begins: in no count of their own.
                foreach (KeyValuePair<Guid, Counted> panel in _seen)
                {
                    facts.Add(new PanelEvent(panel.Value.Number, new DateTimeOffset(panel.Value.Ticks, TimeSpan.Zero), PanelEventKind.PointFaulted, panel.Key,
                        panel.Value.PanelName ?? string.Empty, 0, string.Empty, 0, string.Empty) { Weight = 0 });
                }

                foreach (KeyValuePair<(DateTime Slot, PanelEventKind Kind, Guid Panel, int Point), Counted> place in _places)
                {
                    Counted c = place.Value;
                    facts.Add(new PanelEvent(c.Number, new DateTimeOffset(c.Ticks, TimeSpan.Zero), place.Key.Kind, place.Key.Panel, c.PanelName ?? string.Empty,
                        0, string.Empty, place.Key.Point, c.Name ?? string.Empty) { Weight = c.Count });
                }

                foreach (KeyValuePair<(DateTime Slot, PanelEventKind Kind, Guid Panel, string By), Counted> person in _persons)
                {
                    Counted c = person.Value;
                    facts.Add(new PanelEvent(c.Number, new DateTimeOffset(c.Ticks, TimeSpan.Zero), person.Key.Kind, person.Key.Panel, string.Empty,
                        0, string.Empty, 0, string.Empty, person.Key.By) { Weight = c.Count });
                }

                // In the order the events were numbered, as the history is read.
                facts.Sort((a, b) => a.Number.CompareTo(b.Number));
                return facts;
            }
        }

        private struct Counted
        {
            public int Count;
            public long Ticks;
            public long Number;
            public string? Name;
            public string? PanelName;
        }
    }

    /// <summary>One line of a day's rollup. Names are by their number in the day's table.</summary>
    internal struct RollupRow
    {
        /// <summary>The bytes of a line in the file: the part it is in is known from where it is.</summary>
        public const int Size = 1 + 1 + 4 * 5 + 8 + 8;

        public byte Part;
        public byte Kind;

        /// <summary>The hour of the day, in universal time.</summary>
        public byte Hour;

        public int Panel;
        public int Point;

        /// <summary>Places: the point's name. People: the name the events carry.</summary>
        public int Name;

        public int PanelName;
        public int Count;

        /// <summary>Places: the newest event's number. People and seen: the first's. Connection: its own.</summary>
        public long Number;

        /// <summary>When that one happened. Seen: the earliest in the hour.</summary>
        public long Ticks;

        public void Write(BinaryWriter w)
        {
            w.Write(Kind);
            w.Write(Hour);
            w.Write(Panel);
            w.Write(Point);
            w.Write(Name);
            w.Write(PanelName);
            w.Write(Count);
            w.Write(Number);
            w.Write(Ticks);
        }

        /// <summary>A line as <see cref="Write"/> wrote it, from the bytes at a place in the file.</summary>
        public static RollupRow Read(byte[] b, int at, byte part) => new RollupRow
        {
            Part = part,
            Kind = b[at],
            Hour = b[at + 1],
            Panel = BitConverter.ToInt32(b, at + 2),
            Point = BitConverter.ToInt32(b, at + 6),
            Name = BitConverter.ToInt32(b, at + 10),
            PanelName = BitConverter.ToInt32(b, at + 14),
            Count = BitConverter.ToInt32(b, at + 18),
            Number = BitConverter.ToInt64(b, at + 22),
            Ticks = BitConverter.ToInt64(b, at + 30),
        };
    }

    /// <summary>A day's rollup: the day (midnight, universal time), its names (id 0 is the empty name) and its lines.</summary>
    public sealed class DayRollup
    {
        internal DayRollup(DateTime day, IReadOnlyList<string> names, IReadOnlyList<RollupRow> rows)
        {
            Day = day;
            Names = names;
            Rows = rows;
        }

        public DateTime Day { get; }

        internal IReadOnlyList<string> Names { get; }

        internal IReadOnlyList<RollupRow> Rows { get; }

        /// <summary>How many lines it has: how much a report over this day reads.</summary>
        public int Lines => Rows.Count;

        internal string Name(int id) => id > 0 && id < Names.Count ? Names[id] : string.Empty;
    }

    /// <summary>
    /// Counts a day's events into its rollup as they come, in the order they were written. A name given
    /// to an event afterwards moves it from the unnamed to the name.
    /// </summary>
    internal sealed class RollupBuilder
    {
        private readonly DateTime _day;
        private readonly List<string> _names = new List<string> { string.Empty };
        private readonly Dictionary<string, int> _ids = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<(byte Part, byte Kind, byte Hour, int Panel, int Point, int Name), int> _keys =
            new Dictionary<(byte, byte, byte, int, int, int), int>();
        private readonly Dictionary<long, (byte Kind, byte Hour, int Panel, long Ticks)> _unnamed = new Dictionary<long, (byte, byte, int, long)>();

        // A plain array, not a list, so a line can be changed where it is.
        private RollupRow[] _rows = new RollupRow[256];
        private int _count;

        public RollupBuilder(DateTime utcDay)
        {
            _day = DateTime.SpecifyKind(utcDay.Date, DateTimeKind.Utc);
        }

        private int Id(string name)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            if (_ids.TryGetValue(name, out int id)) return id;
            id = _names.Count;
            _names.Add(name);
            _ids[name] = id;
            return id;
        }

        private ref RollupRow Row(byte part, byte kind, byte hour, int panel, int point, int name, out bool made)
        {
            var key = (part, kind, hour, panel, point, name);
            made = !_keys.TryGetValue(key, out int at);
            if (made)
            {
                at = NewRow(new RollupRow { Part = part, Kind = kind, Hour = hour, Panel = panel, Point = point, Name = name });
                _keys[key] = at;
            }

            return ref _rows[at];
        }

        /// <summary>Adds a line. A line held by reference before this may have moved: it is finished with first.</summary>
        private int NewRow(RollupRow row)
        {
            if (_count == _rows.Length) Array.Resize(ref _rows, _rows.Length * 2);
            _rows[_count] = row;
            return _count++;
        }

        public void Add(long number, long ticks, PanelEventKind kind, string panelId, string panelName, int point, string pointName, string by)
        {
            if (number <= 0) return;
            var hour = (byte)Math.Max(0, Math.Min(23, (ticks - _day.Ticks) / TimeSpan.TicksPerHour));
            int panel = Id(panelId), panelNameId = Id(panelName);

            ref RollupRow seen = ref Row(ReportRollup.Seen, 0, hour, panel, 0, 0, out bool first);
            if (first || number < seen.Number)
            {
                seen.Number = number;
                seen.PanelName = panelNameId;
            }

            seen.Ticks = first ? ticks : Math.Min(seen.Ticks, ticks);
            seen.Count = 1;

            if (ReportRollup.IsConnection(kind))
            {
                NewRow(new RollupRow { Part = ReportRollup.Connection, Kind = (byte)kind, Hour = hour, Panel = panel, PanelName = panelNameId, Count = 1, Number = number, Ticks = ticks });
            }

            if (ReportRollup.IsPlace(kind))
            {
                ref RollupRow place = ref Row(ReportRollup.Places, (byte)kind, hour, panel, point, 0, out bool made);
                if (made || ticks > place.Ticks || (ticks == place.Ticks && number > place.Number))
                {
                    place.Ticks = ticks;
                    place.Number = number;
                    place.Name = Id(pointName);
                    place.PanelName = panelNameId;
                }

                place.Count++;
            }

            if (ReportRollup.IsPersonal(kind))
            {
                CountPerson((byte)kind, hour, panel, Id(by), number, ticks);
                if (string.IsNullOrEmpty(by)) _unnamed[number] = ((byte)kind, hour, panel, ticks);
            }
        }

        private void CountPerson(byte kind, byte hour, int panel, int by, long number, long ticks, int count = 1)
        {
            ref RollupRow person = ref Row(ReportRollup.People, kind, hour, panel, 0, by, out bool made);
            if (made || number < person.Number)
            {
                person.Number = number;
                person.Ticks = ticks;
            }

            person.Count += count;
        }

        /// <summary>An event given its name afterwards: counted under the name from now on.</summary>
        public void Named(long number, string by)
        {
            if (string.IsNullOrEmpty(by) || !_unnamed.TryGetValue(number, out var e)) return;
            _unnamed.Remove(number);
            ref RollupRow unnamed = ref Row(ReportRollup.People, e.Kind, e.Hour, e.Panel, 0, 0, out _);
            unnamed.Count--;
            CountPerson(e.Kind, e.Hour, e.Panel, Id(by), number, e.Ticks);
        }

        public DayRollup Build()
        {
            var rows = new List<RollupRow>(_count);
            for (int i = 0; i < _count; i++)
            {
                if (_rows[i].Count > 0) rows.Add(_rows[i]);
            }

            return new DayRollup(_day, _names.ToArray(), rows);
        }
    }
}
