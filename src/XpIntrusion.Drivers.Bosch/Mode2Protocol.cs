using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XpIntrusion.Drivers.Bosch
{
    public enum Mode2ResponseKind
    {
        Ack,
        Nak,
        Data,
    }

    /// <summary>One reply from the panel, already split into its kind and payload.</summary>
    public sealed class Mode2Response
    {
        public Mode2Response(Mode2ResponseKind kind, byte[] data, byte code)
        {
            Kind = kind;
            Data = data;
            Code = code;
        }

        public Mode2ResponseKind Kind { get; }

        /// <summary>The payload after the response byte. Empty for an acknowledgement.</summary>
        public byte[] Data { get; }

        /// <summary>The status of an acknowledgement or the error code of a refusal.</summary>
        public byte Code { get; }
    }

    /// <summary>The connection or the conversation with the panel went wrong.</summary>
    public class Mode2Exception : Exception
    {
        public Mode2Exception(string message, Exception? inner = null) : base(message, inner)
        {
        }
    }

    /// <summary>The panel understood the command and refused it.</summary>
    public sealed class Mode2RefusedException : Mode2Exception
    {
        public Mode2RefusedException(byte command, byte code)
            : base("The panel refused command 0x" + command.ToString("X2") + ": " + Describe(code) + ".")
        {
            Command = command;
            Code = code;
        }

        public byte Command { get; }

        public byte Code { get; }

        public bool IsUnsupported => Code == 0x03 || Code == 0x07 || Code == 0x0E;

        private static string Describe(byte code)
        {
            switch (code)
            {
                case 0x02: return "invalid length";
                case 0x03: return "invalid command";
                case 0x04: return "not allowed in the current connection state";
                case 0x05: return "data out of range";
                case 0x06: return "no authority";
                case 0x07: return "unsupported command";
                case 0x08: return "cannot arm";
                case 0x0E: return "unsupported command format";
                case 0x11: return "firmware update in progress";
                default: return "error 0x" + code.ToString("X2");
            }
        }
    }

    /// <summary>Anything that can carry one command to the panel and bring back its reply.</summary>
    public interface IMode2Transport : IDisposable
    {
        Task<Mode2Response> SendAsync(byte command, byte[] data, CancellationToken cancellationToken);
    }

    /// <summary>
    /// A transport that can also carry the panel's longer kind of command, whose length takes two bytes.
    /// A few commands exist only in that form. Not every panel or connection has it.
    /// </summary>
    public interface IMode2LongTransport
    {
        Task<Mode2Response> SendLongAsync(byte command, byte[] data, CancellationToken cancellationToken);
    }

    /// <summary>
    /// A transport that also passes on the messages the panel sends by itself when something changes.
    /// Each message is the raw list of status items, ready for <see cref="Mode2Status.Parse"/>.
    /// </summary>
    public interface IMode2StatusSource
    {
        event EventHandler<byte[]>? StatusReceived;
    }

    /// <summary>The kinds of change the panel can announce by itself.</summary>
    public static class Mode2StatusType
    {
        public const byte Confidence = 0;
        public const byte AlarmMemory = 1;
        public const byte EventLog = 2;
        public const byte ConfigurationChange = 3;
        public const byte AreaOnOff = 4;
        public const byte AreaReady = 5;
        public const byte Output = 6;
        public const byte Point = 7;
        public const byte Door = 8;
        public const byte WalkTest = 9;
        public const byte PanelSystem = 10;
        public const byte WirelessLearn = 11;
        public const byte PointExtended = 12;
        public const byte AreaDelay = 13;
        public const byte Pif = 14;
        public const byte ExtendedAlarmMemory = 15;
    }

    /// <summary>One kind of change and the entries that came with it.</summary>
    public sealed class Mode2StatusItem
    {
        public Mode2StatusItem(byte type, IReadOnlyList<byte[]> entries)
        {
            Type = type;
            Entries = entries;
        }

        public byte Type { get; }

        public IReadOnlyList<byte[]> Entries { get; }
    }

    /// <summary>Splits a message the panel sent by itself into its items.</summary>
    public static class Mode2Status
    {
        /// <summary>
        /// Reads as many items as can be understood. <paramref name="complete"/> is false when the message
        /// held something this version cannot size, in which case the caller should read the panel afresh.
        /// </summary>
        public static IReadOnlyList<Mode2StatusItem> Parse(byte[] items, out bool complete)
        {
            if (items is null) throw new ArgumentNullException(nameof(items));

            var result = new List<Mode2StatusItem>();
            complete = true;
            int i = 0;
            while (i < items.Length && complete)
            {
                if (i + 2 > items.Length)
                {
                    complete = false;
                    break;
                }

                byte type = items[i];
                int count = items[i + 1];
                i += 2;

                var entries = new List<byte[]>(count);
                for (int n = 0; n < count; n++)
                {
                    int size = EntrySize(type, items, i);
                    if (size < 0 || i + size > items.Length)
                    {
                        complete = false;
                        break;
                    }

                    var entry = new byte[size];
                    Buffer.BlockCopy(items, i, entry, 0, size);
                    entries.Add(entry);
                    i += size;
                }

                result.Add(new Mode2StatusItem(type, entries));
            }

            return result;
        }

        /// <summary>Bytes in one entry of the given kind, or -1 when that is not known.</summary>
        private static int EntrySize(byte type, byte[] items, int offset)
        {
            switch (type)
            {
                case Mode2StatusType.Confidence: return 0;
                case Mode2StatusType.AlarmMemory: return 3;
                case Mode2StatusType.EventLog:
                    // A fixed part, then a two-byte text length, then the text.
                    const int fixedPart = 23;
                    if (offset + fixedPart + 2 > items.Length) return -1;
                    return fixedPart + 2 + Mode2Frame.ReadUInt16(items, offset + fixedPart);
                case Mode2StatusType.ConfigurationChange: return 4;
                case Mode2StatusType.AreaOnOff: return 3;
                case Mode2StatusType.AreaReady: return 5;
                case Mode2StatusType.Output: return 3;
                case Mode2StatusType.Point: return 3;
                case Mode2StatusType.Door: return 3;
                case Mode2StatusType.WalkTest: return 5;
                case Mode2StatusType.PanelSystem: return 5;
                case Mode2StatusType.WirelessLearn: return 6;
                case Mode2StatusType.PointExtended: return 10;
                case Mode2StatusType.AreaDelay: return 4;
                case Mode2StatusType.Pif: return 8;
                case Mode2StatusType.ExtendedAlarmMemory: return 3;
                default: return -1;
            }
        }
    }

    /// <summary>Builds and reads the packets that travel inside the TLS session.</summary>
    public static class Mode2Frame
    {
        public const byte CommandProtocol = 0x01;

        /// <summary>Marks a message the panel sends by itself. Its length is two bytes, not one.</summary>
        public const byte StatusProtocol = 0x02;

        /// <summary>Marks a command or reply whose length is two bytes, not one.</summary>
        public const byte LongProtocol = 0x04;

        public const int MaxPacketLength = 236;
        public const int MaxStatusLength = 477;
        public const int MaxLongLength = 1460;

        private const byte Ack = 0xFC;
        private const byte Nak = 0xFD;
        private const byte Data = 0xFE;
        private const byte TypedData = 0xFF;

        /// <summary>Protocol identifier, length, command, then the command's data.</summary>
        public static byte[] Encode(byte command, byte[] data)
        {
            if (data is null) throw new ArgumentNullException(nameof(data));
            if (data.Length + 1 > MaxPacketLength) throw new ArgumentException("The command is longer than the panel accepts.", nameof(data));

            var frame = new byte[data.Length + 3];
            frame[0] = CommandProtocol;
            frame[1] = (byte)(data.Length + 1);
            frame[2] = command;
            Buffer.BlockCopy(data, 0, frame, 3, data.Length);
            return frame;
        }

        /// <summary>The longer form: protocol identifier, a two-byte length, command, then the command's data.</summary>
        public static byte[] EncodeLong(byte command, byte[] data)
        {
            if (data is null) throw new ArgumentNullException(nameof(data));
            if (data.Length + 1 > MaxLongLength) throw new ArgumentException("The command is longer than the panel accepts.", nameof(data));

            int length = data.Length + 1;
            var frame = new byte[data.Length + 4];
            frame[0] = LongProtocol;
            frame[1] = (byte)(length >> 8);
            frame[2] = (byte)length;
            frame[3] = command;
            Buffer.BlockCopy(data, 0, frame, 4, data.Length);
            return frame;
        }

        /// <summary>Reads the bytes that follow the length byte of a reply.</summary>
        public static Mode2Response Decode(byte[] packet)
        {
            if (packet is null || packet.Length == 0) throw new Mode2Exception("The panel sent an empty reply.");

            switch (packet[0])
            {
                case Ack:
                    return new Mode2Response(Mode2ResponseKind.Ack, Array.Empty<byte>(), packet.Length > 1 ? packet[1] : (byte)0);
                case Nak:
                    return new Mode2Response(Mode2ResponseKind.Nak, Array.Empty<byte>(), packet.Length > 1 ? packet[1] : (byte)0);
                case Data:
                    return new Mode2Response(Mode2ResponseKind.Data, Slice(packet, 1), 0);
                case TypedData:
                    return new Mode2Response(Mode2ResponseKind.Data, Slice(packet, 2), packet.Length > 1 ? packet[1] : (byte)0);
                default:
                    throw new Mode2Exception("The panel sent a reply this version does not understand (0x" + packet[0].ToString("X2") + ").");
            }
        }

        /// <summary>Numbers whose bit is set. The first byte's top bit is item 1.</summary>
        public static List<int> MaskToNumbers(byte[] mask)
        {
            var numbers = new List<int>();
            for (int i = 0; i < mask.Length; i++)
            {
                for (int bit = 0; bit < 8; bit++)
                {
                    if ((mask[i] & (0x80 >> bit)) != 0) numbers.Add(i * 8 + bit + 1);
                }
            }

            return numbers;
        }

        /// <summary>The reverse of <see cref="MaskToNumbers"/>, just long enough to hold the highest number.</summary>
        public static byte[] NumbersToMask(IEnumerable<int> numbers)
        {
            if (numbers is null) throw new ArgumentNullException(nameof(numbers));

            var list = new List<int>(numbers);
            if (list.Count == 0) throw new ArgumentException("At least one number is required.", nameof(numbers));

            int highest = 0;
            foreach (int n in list)
            {
                if (n < 1) throw new ArgumentOutOfRangeException(nameof(numbers), "Numbers start at 1.");
                if (n > highest) highest = n;
            }

            var mask = new byte[(highest + 7) / 8];
            foreach (int n in list) mask[(n - 1) / 8] |= (byte)(0x80 >> ((n - 1) % 8));
            return mask;
        }

        public static int ReadUInt16(byte[] data, int offset) => (data[offset] << 8) | data[offset + 1];

        public static byte[] UInt16List(IEnumerable<int> numbers)
        {
            var bytes = new List<byte>();
            foreach (int n in numbers)
            {
                bytes.Add((byte)(n >> 8));
                bytes.Add((byte)n);
            }

            return bytes.ToArray();
        }

        /// <summary>Reads repeated "number, null-terminated text" records.</summary>
        public static List<KeyValuePair<int, string>> ReadNumberedTexts(byte[] data)
        {
            var result = new List<KeyValuePair<int, string>>();
            int i = 0;
            while (i + 2 < data.Length)
            {
                int number = ReadUInt16(data, i);
                i += 2;
                int end = Array.IndexOf(data, (byte)0, i);
                if (end < 0) end = data.Length;
                result.Add(new KeyValuePair<int, string>(number, Encoding.UTF8.GetString(data, i, end - i).Trim()));
                i = end + 1;
            }

            return result;
        }

        /// <summary>Reads one text that ends in a zero, or at the end of the data.</summary>
        public static string ReadText(byte[] data, int offset)
        {
            if (data is null || offset >= data.Length) return string.Empty;
            int end = Array.IndexOf(data, (byte)0, offset);
            if (end < 0) end = data.Length;
            return Encoding.UTF8.GetString(data, offset, end - offset).Trim();
        }

        private static byte[] Slice(byte[] source, int start)
        {
            if (start >= source.Length) return Array.Empty<byte>();
            var result = new byte[source.Length - start];
            Buffer.BlockCopy(source, start, result, 0, result.Length);
            return result;
        }
    }
}
