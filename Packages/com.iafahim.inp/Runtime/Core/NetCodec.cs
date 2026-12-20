namespace Inp
{
    public enum NetResult : byte
    {
        Ok,
        InvalidArgument,
        InvalidPacket,
        UnsupportedVersion,
        WrongSession,
        WrongSchema,
        UnauthorizedSeat,
        WrongGeneration,
        InvalidSample,
        TooManySamples,
        BufferTooSmall,
        TooOld,
        TooFarAhead,
        HistoryFull,
        WrongTick,
        RewindRequired,
        Duplicate,
        StaleRevision,
        Conflict,
        Missing
    }

    public struct NetHeader
    {
        public ulong Session;
        public ulong Schema;
        public long Tick;
        public ushort Seat;
        public uint Generation;
        public uint Revision;
    }

    public static unsafe class NetCodec
    {
        public const int HeaderBytes = 44;
        public const int SampleBytes = 24;
        public const ushort Version = 1;
        const uint Magic = 0x46504E49;

        public static int Bytes(int count)
        {
            if (count < 0 || count > ushort.MaxValue) return 0;
            return HeaderBytes + count * SampleBytes;
        }

        internal static bool Valid(NetHeader header)
        {
            return header.Seat < World.MaxSeats && header.Generation != 0 && header.Tick >= 0 && header.Tick < long.MaxValue;
        }

        public static NetResult Write(NetHeader header, Sample* ordered, int count,
            byte* output, int capacity, out int written)
        {
            written = 0;
            if (!Valid(header) || count < 0 || (count != 0 && ordered == null) || capacity < 0)
                return NetResult.InvalidArgument;
            if (count > ushort.MaxValue) return NetResult.TooManySamples;
            int length = Bytes(count);
            if (capacity < length) return NetResult.BufferTooSmall;
            if (output == null) return NetResult.InvalidArgument;
            for (int i = 0; i < count; i++)
                if ((byte)ordered[i].Phase > (byte)Phase.Cancel) return NetResult.InvalidSample;

            Put32(output, Magic);
            Put16(output + 4, Version);
            Put16(output + 6, 0);
            Put64(output + 8, header.Session);
            Put64(output + 16, header.Schema);
            Put64(output + 24, (ulong)header.Tick);
            Put32(output + 32, header.Generation);
            Put32(output + 36, header.Revision);
            Put16(output + 40, header.Seat);
            Put16(output + 42, (ushort)count);
            for (int i = 0; i < count; i++)
            {
                Sample sample = ordered[i];
                byte* row = output + HeaderBytes + i * SampleBytes;
                Put16(row, sample.Action);
                row[2] = (byte)sample.Phase;
                row[3] = 0;
                Put32(row + 4, sample.Contact);
                Put32(row + 8, unchecked((uint)sample.X));
                Put32(row + 12, unchecked((uint)sample.Y));
                Put32(row + 16, unchecked((uint)sample.Z));
                Put32(row + 20, unchecked((uint)sample.W));
            }
            written = length;
            return NetResult.Ok;
        }

        public static NetResult Inspect(byte* packet, int length, out NetHeader header, out int count)
        {
            header = default;
            count = 0;
            if (packet == null || length < HeaderBytes || Get32(packet) != Magic)
                return NetResult.InvalidPacket;
            if (Get16(packet + 4) != Version) return NetResult.UnsupportedVersion;
            int entries = Get16(packet + 42);
            if (Get16(packet + 6) != 0 || length != Bytes(entries)) return NetResult.InvalidPacket;

            NetHeader value = new NetHeader
            {
                Session = Get64(packet + 8),
                Schema = Get64(packet + 16),
                Tick = unchecked((long)Get64(packet + 24)),
                Generation = Get32(packet + 32),
                Revision = Get32(packet + 36),
                Seat = Get16(packet + 40)
            };
            if (!Valid(value)) return NetResult.InvalidPacket;
            for (int i = 0; i < entries; i++)
            {
                byte* row = packet + HeaderBytes + i * SampleBytes;
                if (row[3] != 0 || row[2] > (byte)Phase.Cancel) return NetResult.InvalidSample;
            }
            header = value;
            count = entries;
            return NetResult.Ok;
        }

        public static NetResult Read(byte* packet, int length, Sample* output, int capacity,
            out NetHeader header, out int count)
        {
            NetResult result = Inspect(packet, length, out header, out count);
            if (result != NetResult.Ok) return result;
            if (capacity < 0 || (output == null && capacity != 0)) return NetResult.InvalidArgument;
            if (capacity < count) return NetResult.BufferTooSmall;
            for (int i = 0; i < count; i++)
                output[i] = ReadSample(packet, i);
            return NetResult.Ok;
        }

        internal static Sample ReadSample(byte* packet, int index)
        {
            byte* row = packet + HeaderBytes + index * SampleBytes;
            return new Sample
            {
                Action = Get16(row),
                Phase = (Phase)row[2],
                Contact = Get32(row + 4),
                X = unchecked((int)Get32(row + 8)),
                Y = unchecked((int)Get32(row + 12)),
                Z = unchecked((int)Get32(row + 16)),
                W = unchecked((int)Get32(row + 20))
            };
        }

        internal static void Put16(byte* p, ushort value)
        {
            p[0] = unchecked((byte)value);
            p[1] = (byte)(value >> 8);
        }

        internal static void Put32(byte* p, uint value)
        {
            Put16(p, unchecked((ushort)value));
            Put16(p + 2, (ushort)(value >> 16));
        }

        internal static void Put64(byte* p, ulong value)
        {
            Put32(p, unchecked((uint)value));
            Put32(p + 4, (uint)(value >> 32));
        }

        internal static ushort Get16(byte* p) => (ushort)(p[0] | p[1] << 8);
        internal static uint Get32(byte* p) => Get16(p) | ((uint)Get16(p + 2) << 16);
        internal static ulong Get64(byte* p) => Get32(p) | ((ulong)Get32(p + 4) << 32);
    }
}
