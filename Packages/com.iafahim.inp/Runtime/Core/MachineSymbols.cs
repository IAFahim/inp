namespace Inp
{
    public static unsafe class MachineSymbols
    {
        public const byte Tick = 1, Context = 2, Event = 3, End = 4;
        public const int FrameBytes = 15, EventBytes = 30;

        public static int Bytes(int contextLength, int count)
        {
            if (contextLength < 0 || count < 0) return 0;
            long length = FrameBytes + (long)contextLength + (long)EventBytes * count;
            return length > int.MaxValue ? 0 : (int)length;
        }

        internal static bool Valid(InputEvent item, int seats, int actions)
        {
            return item.Seat < seats && item.Generation != 0 &&
                item.Value.Action < actions && (byte)item.Value.Phase <= (byte)Phase.Cancel;
        }

        public static MachineResult Encode(long tick, byte* context, int contextLength,
            InputEvent* ordered, int count, byte* output, int capacity, out int written)
        {
            written = 0;
            if (tick < 0 || tick == long.MaxValue || contextLength < 0 || count < 0 || capacity < 0 ||
                (contextLength > 0 && context == null) || (count > 0 && ordered == null) ||
                (capacity > 0 && output == null)) return MachineResult.InvalidArgument;
            int length = Bytes(contextLength, count);
            if (length == 0 || (sizeof(void*) == 4 && count > int.MaxValue / sizeof(InputEvent)))
                return MachineResult.SizeOverflow;
            for (int i = 0; i < count; i++)
                if (!Valid(ordered[i], World.MaxSeats, 65536)) return MachineResult.InvalidEvent;
            written = length;
            if (capacity < length) return MachineResult.OutputTooSmall;

            output[0] = Tick;
            NetCodec.Put64(output + 1, (ulong)tick);
            output[9] = Context;
            NetCodec.Put32(output + 10, (uint)contextLength);
            const int prefix = FrameBytes - 1;
            for (int i = 0; i < contextLength; i++) output[prefix + i] = context[i];
            byte* row = output + prefix + contextLength;
            for (int i = 0; i < count; i++, row += EventBytes)
            {
                InputEvent item = ordered[i];
                row[0] = Event;
                NetCodec.Put16(row + 1, item.Seat);
                NetCodec.Put32(row + 3, item.Generation);
                NetCodec.Put16(row + 7, item.Value.Action);
                row[9] = (byte)item.Value.Phase;
                NetCodec.Put32(row + 10, item.Value.Contact);
                NetCodec.Put32(row + 14, unchecked((uint)item.Value.X));
                NetCodec.Put32(row + 18, unchecked((uint)item.Value.Y));
                NetCodec.Put32(row + 22, unchecked((uint)item.Value.Z));
                NetCodec.Put32(row + 26, unchecked((uint)item.Value.W));
            }
            *row = End;
            return MachineResult.Ok;
        }

        public static MachineResult Decode(byte* symbols, int length, byte* context, int contextCapacity,
            InputEvent* ordered, int capacity, out long tick, out int contextLength, out int count)
        {
            tick = 0;
            contextLength = 0;
            count = 0;
            if (symbols == null || contextCapacity < 0 || capacity < 0 ||
                (contextCapacity > 0 && context == null) || (capacity > 0 && ordered == null))
                return MachineResult.InvalidArgument;
            if (length < FrameBytes || symbols[0] != Tick || symbols[9] != Context || symbols[length - 1] != End)
                return MachineResult.InvalidEncoding;
            ulong time = NetCodec.Get64(symbols + 1);
            uint size = NetCodec.Get32(symbols + 10);
            if (time >= long.MaxValue || size > (uint)(length - FrameBytes)) return MachineResult.InvalidEncoding;
            int remaining = length - FrameBytes - (int)size;
            if (remaining % EventBytes != 0) return MachineResult.InvalidEncoding;
            int entries = remaining / EventBytes;
            if (sizeof(void*) == 4 && entries > int.MaxValue / sizeof(InputEvent)) return MachineResult.SizeOverflow;
            byte* first = symbols + (FrameBytes - 1) + size;
            for (int i = 0; i < entries; i++)
            {
                byte* row = first + i * EventBytes;
                if (row[0] != Event || NetCodec.Get16(row + 1) >= World.MaxSeats ||
                    NetCodec.Get32(row + 3) == 0 || row[9] > (byte)Phase.Cancel)
                    return MachineResult.InvalidEncoding;
            }

            tick = (long)time;
            contextLength = (int)size;
            count = entries;
            if (contextLength > contextCapacity || count > capacity) return MachineResult.OutputTooSmall;
            for (int i = 0; i < contextLength; i++) context[i] = symbols[FrameBytes - 1 + i];
            for (int i = 0; i < entries; i++)
            {
                byte* row = first + i * EventBytes;
                ordered[i] = new InputEvent
                {
                    Seat = NetCodec.Get16(row + 1), Generation = NetCodec.Get32(row + 3),
                    Value = new Sample
                    {
                        Action = NetCodec.Get16(row + 7), Phase = (Phase)row[9], Contact = NetCodec.Get32(row + 10),
                        X = unchecked((int)NetCodec.Get32(row + 14)), Y = unchecked((int)NetCodec.Get32(row + 18)),
                        Z = unchecked((int)NetCodec.Get32(row + 22)), W = unchecked((int)NetCodec.Get32(row + 26))
                    }
                };
            }
            return MachineResult.Ok;
        }
    }
}
