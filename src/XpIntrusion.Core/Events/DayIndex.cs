using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XpIntrusion.Core.Events
{
    /// <summary>
    /// One line of a day's history file as the index has it: enough to choose events without reading
    /// them (when, which panel, what kind, which area and point, and every name an operator could look for,
    /// by its number in the day's table of names), and where in the file the line is.
    /// </summary>
    internal struct IndexRecord
    {
        public const int Size = 52;

        /// <summary>The event's number. For a naming line: the number of the event it names.</summary>
        public long Number;

        /// <summary>When it happened, in universal time.</summary>
        public long Ticks;

        public int Offset;
        public int Length;

        /// <summary>The panel's id, as a name in the day's table.</summary>
        public int Panel;

        public byte Kind;

        /// <summary><see cref="AmendFlag"/> for a line that gives an earlier event its name.</summary>
        public byte Flags;

        public short Area;
        public int Point;
        public int PanelName;
        public int AreaName;
        public int PointName;
        public int By;

        public const byte AmendFlag = 1;

        public bool IsAmendment => (Flags & AmendFlag) != 0;

        public void Write(BinaryWriter w)
        {
            w.Write(Number);
            w.Write(Ticks);
            w.Write(Offset);
            w.Write(Length);
            w.Write(Panel);
            w.Write(Kind);
            w.Write(Flags);
            w.Write(Area);
            w.Write(Point);
            w.Write(PanelName);
            w.Write(AreaName);
            w.Write(PointName);
            w.Write(By);
        }

        public static IndexRecord Read(byte[] b, int at) => new IndexRecord
        {
            Number = BitConverter.ToInt64(b, at),
            Ticks = BitConverter.ToInt64(b, at + 8),
            Offset = BitConverter.ToInt32(b, at + 16),
            Length = BitConverter.ToInt32(b, at + 20),
            Panel = BitConverter.ToInt32(b, at + 24),
            Kind = b[at + 28],
            Flags = b[at + 29],
            Area = BitConverter.ToInt16(b, at + 30),
            Point = BitConverter.ToInt32(b, at + 32),
            PanelName = BitConverter.ToInt32(b, at + 36),
            AreaName = BitConverter.ToInt32(b, at + 40),
            PointName = BitConverter.ToInt32(b, at + 44),
            By = BitConverter.ToInt32(b, at + 48),
        };
    }

    /// <summary>
    /// A day's index as read: its records (event lines and naming lines, in file order), the day's table
    /// of names, and the names given afterwards, by event number.
    /// </summary>
    internal sealed class DayIndex
    {
        /// <summary>"XPIX" and the format's version, at the start of every index file.</summary>
        public static readonly byte[] Header = { (byte)'X', (byte)'P', (byte)'I', (byte)'X', 1, 0, 0, 0 };

        public DayIndex(IndexRecord[] records, int count, IReadOnlyList<string> names, long coveredBytes)
        {
            Records = records;
            Count = count;
            Names = names;
            CoveredBytes = coveredBytes;
            for (int i = 0; i < count; i++)
            {
                if (records[i].IsAmendment && !Amended.ContainsKey(records[i].Number)) Amended[records[i].Number] = records[i].By;
            }
        }

        public IndexRecord[] Records { get; }

        public int Count { get; }

        public IReadOnlyList<string> Names { get; }

        /// <summary>How much of the history file the index covers: the end of its last line.</summary>
        public long CoveredBytes { get; }

        /// <summary>Names given to events after they were written: event number to name id. The first naming wins, as an event is only ever named once.</summary>
        public Dictionary<long, int> Amended { get; } = new Dictionary<long, int>();

        public string Name(int id) => id >= 0 && id < Names.Count ? Names[id] : string.Empty;

        /// <summary>Who did it: the name on its line, else the name it was given afterwards.</summary>
        public int ByOf(in IndexRecord r) => r.By > 0 || !Amended.TryGetValue(r.Number, out int named) ? r.By : named;

        /// <summary>Reads a day's index and table of names, up to what is complete in both.</summary>
        public static DayIndex Read(string indexFile, string namesFile)
        {
            byte[] bytes = ReadShared(indexFile);
            int count = bytes.Length < Header.Length ? 0 : (bytes.Length - Header.Length) / IndexRecord.Size;
            var records = new IndexRecord[count];
            long covered = 0;
            for (int i = 0; i < count; i++)
            {
                records[i] = IndexRecord.Read(bytes, Header.Length + i * IndexRecord.Size);
                covered = Math.Max(covered, (long)records[i].Offset + records[i].Length);
            }

            return new DayIndex(records, count, ReadNames(namesFile), covered);
        }

        /// <summary>The day's names, one a line; the line's place is the name's id. Id 0 is the empty name.</summary>
        public static List<string> ReadNames(string namesFile)
        {
            var names = new List<string> { string.Empty };
            if (!File.Exists(namesFile)) return names;
            byte[] bytes = ReadShared(namesFile);
            string text = new UTF8Encoding(false).GetString(bytes);

            // A name cut short by a power loss is the last one, with no line end: it is left out.
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '\n') continue;
                names.Add(text.Substring(start, i - start));
                start = i + 1;
            }

            return names;
        }

        public static byte[] ReadShared(string file)
        {
            if (!File.Exists(file)) return Array.Empty<byte>();
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var bytes = new byte[stream.Length];
                int read = 0;
                while (read < bytes.Length)
                {
                    int n = stream.Read(bytes, read, bytes.Length - read);
                    if (n <= 0) break;
                    read += n;
                }

                if (read < bytes.Length) Array.Resize(ref bytes, read);
                return bytes;
            }
        }

        /// <summary>A name as kept in the table: one line, no line breaks or tabs.</summary>
        public static string Clean(string name) =>
            (name ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
    }
}
