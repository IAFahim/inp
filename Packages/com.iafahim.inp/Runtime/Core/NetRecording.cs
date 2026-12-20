namespace Inp
{
    public unsafe partial struct NetTape
    {
        const uint RecordMagic = 0x52504E49;
        public const int RecordHeaderBytes = 36;

        public NetResult SaveTick(long tick, byte* output, int capacity, out int written)
        {
            written = 0;
            if (state == null || capacity < 0) return NetResult.InvalidArgument;
            if (tick < state->Oldest) return NetResult.TooOld;
            if (tick >= state->Head) return NetResult.WrongTick;
            if (tick >= state->Dirty) return NetResult.RewindRequired;

            Cell* row = Row(tick);
            long length = RecordHeaderBytes + state->Seats * 4L;
            for (int i = 0; i < state->Seats; i++)
                if (Present(row + i, tick)) length += NetCodec.Bytes(row[i].Count);
            if (length > int.MaxValue) return NetResult.TooManySamples;
            if (capacity < length)
            {
                written = (int)length;
                return NetResult.BufferTooSmall;
            }
            if (output == null) return NetResult.InvalidArgument;

            NetCodec.Put32(output, RecordMagic);
            NetCodec.Put16(output + 4, NetCodec.Version);
            NetCodec.Put16(output + 6, (ushort)state->Seats);
            NetCodec.Put64(output + 8, state->Session);
            NetCodec.Put64(output + 16, state->Schema);
            NetCodec.Put64(output + 24, (ulong)tick);
            NetCodec.Put32(output + 32, (uint)length);

            int offset = RecordHeaderBytes;
            for (ushort seat = 0; seat < state->Seats; seat++)
            {
                int size = 0;
                if (Present(row + seat, tick))
                {
                    NetResult result = Write(tick, seat, output + offset + 4, capacity - offset - 4, out size);
                    if (result != NetResult.Ok) return result;
                }
                NetCodec.Put32(output + offset, (uint)size);
                offset += 4 + size;
            }
            written = offset;
            return NetResult.Ok;
        }

        public NetResult LoadTick(byte* record, int length)
        {
            if (state == null) return NetResult.InvalidArgument;
            if (record == null || length < RecordHeaderBytes || NetCodec.Get32(record) != RecordMagic
                || NetCodec.Get32(record + 32) != (uint)length)
                return NetResult.InvalidPacket;
            if (NetCodec.Get16(record + 4) != NetCodec.Version) return NetResult.UnsupportedVersion;
            if (NetCodec.Get16(record + 6) != state->Seats || NetCodec.Get64(record + 16) != state->Schema)
                return NetResult.WrongSchema;
            if (NetCodec.Get64(record + 8) != state->Session) return NetResult.WrongSession;
            long tick = unchecked((long)NetCodec.Get64(record + 24));
            if (tick != state->Head || tick == long.MaxValue) return NetResult.WrongTick;
            if (state->Dirty != long.MaxValue) return NetResult.RewindRequired;
            if (tick - state->Oldest >= state->Ticks) return NetResult.HistoryFull;

            NetResult check = ReadRecord(record, length, tick, true);
            if (check != NetResult.Ok) return check;
            return ReadRecord(record, length, tick, false);
        }

        NetResult ReadRecord(byte* record, int length, long tick, bool validateOnly)
        {
            int offset = RecordHeaderBytes;
            for (int seat = 0; seat < state->Seats; seat++)
            {
                if (length - offset < 4) return NetResult.InvalidPacket;
                uint size = NetCodec.Get32(record + offset);
                offset += 4;
                if (size > (uint)(length - offset)) return NetResult.InvalidPacket;
                bool present = Present(Row(tick) + seat, tick);
                if (size == 0)
                {
                    if (present) return NetResult.Conflict;
                    continue;
                }
                byte* packet = record + offset;
                NetResult result = NetCodec.Inspect(packet, (int)size, out NetHeader header, out int count);
                if (result != NetResult.Ok) return result;
                if (header.Tick != tick || header.Seat != seat) return NetResult.InvalidPacket;
                result = Store(header, null, packet, count, validateOnly || present);
                if (result != NetResult.Ok && result != NetResult.Duplicate) return result;
                if (present && result != NetResult.Duplicate) return NetResult.Conflict;
                offset += (int)size;
            }
            return offset == length ? NetResult.Ok : NetResult.InvalidPacket;
        }
    }
}
