namespace Inp
{
    public unsafe partial struct World
    {
        struct Header
        {
            public ulong Version, Schema, Check;
            public long Tick, Length;
            public Config Limits;
        }

        const ulong ImageVersion = 0x494E500000000001UL;

        public long SnapshotBytes => IsCreated ? Aligned(sizeof(Header)) + bankSize : 0;

        static ulong Mix(ulong hash, ulong value)
        {
            return unchecked((hash ^ value) * 1099511628211UL);
        }

        static ulong Hash(byte* data, long length, long at, ulong schema)
        {
            ulong h = Mix(Mix(14695981039346656037UL, (ulong)at), schema);
            for (long i = 0; i < length; i += 8)
                h = Mix(h, *(ulong*)(data + i));
            return h;
        }

        public ulong Digest() => Hash(live.Base, bankSize, tick, 0);

        public bool Capture(void* destination, long bytes, ulong schema = 0)
        {
            if (!IsCreated || destination == null || bytes < SnapshotBytes || ((ulong)destination & 7) != 0)
                return false;
            Header* header = (Header*)destination;
            byte* payload = (byte*)destination + Aligned(sizeof(Header));
            Copy(live.Base, payload, bankSize);
            *header = new Header
            {
                Version = ImageVersion, Schema = schema, Check = Hash(payload, bankSize, tick, schema),
                Tick = tick, Length = SnapshotBytes, Limits = config
            };
            return true;
        }

        public bool CanRestore(void* source, long bytes, ulong schema = 0)
        {
            if (!IsCreated || source == null || bytes < SnapshotBytes || ((ulong)source & 7) != 0)
                return false;
            Header h = *(Header*)source;
            Config c = h.Limits;
            if (h.Version != ImageVersion || h.Schema != schema || h.Length != SnapshotBytes || h.Tick < 0 ||
                c.Seats != config.Seats || c.Actions != config.Actions || c.Routes != config.Routes ||
                c.History != config.History || c.Rules != config.Rules || c.Signals != config.Signals ||
                c.HistoryTicks != config.HistoryTicks || c.RecordOnlyInWindows != config.RecordOnlyInWindows)
                return false;
            byte* payload = (byte*)source + Aligned(sizeof(Header));
            if (Hash(payload, bankSize, h.Tick, schema) != h.Check) return false;
            Bank bank = Layout(payload, c);
            for (int i = 0; i < c.Routes; i++)
            {
                RouteState route = bank.Routes[i];
                if (route.Seat >= c.Seats || (uint)route.Count > (uint)c.History) return false;
            }
            return true;
        }

        public bool Restore(void* source, long bytes, ulong schema = 0)
        {
            if (!CanRestore(source, bytes, schema)) return false;
            Copy((byte*)source + Aligned(sizeof(Header)), live.Base, bankSize);
            tick = ((Header*)source)->Tick;
            emitted = 0;
            return true;
        }

        public NetResult AdvanceNetwork(ref NetTape tape, Frame frame, InputEvent* scratch,
            int capacity, out Status result, out int missing)
        {
            emitted = 0;
            result = Status.InvalidFrame;
            missing = 0;
            if (frame.InputCount != 0 || tape.Seats != config.Seats) return NetResult.InvalidArgument;
            NetResult read = tape.Read(tick, scratch, capacity, out int count, out missing);
            if (read != NetResult.Ok) return read;
            frame.Inputs = scratch;
            frame.InputCount = count;
            result = Advance(frame);
            if (result != Status.Ok) tape.Rewind(tick);
            return NetResult.Ok;
        }
    }

    public unsafe struct Checkpoints
    {
        byte* data;
        int slots;
        long stride;
        ulong schema;

        public static long Bytes(in World world, int count)
        {
            if (!world.IsCreated || count < 1 || world.SnapshotBytes + 8 > long.MaxValue / count) return 0;
            return (world.SnapshotBytes + 8) * count;
        }

        public static bool TryCreate(in World world, int count, void* memory, long bytes,
            ulong schema, out Checkpoints result)
        {
            result = default;
            long needed = Bytes(world, count);
            if (needed == 0 || memory == null || ((ulong)memory & 7) != 0 || bytes < needed ||
                (sizeof(void*) == 4 && needed > int.MaxValue)) return false;
            result.data = (byte*)memory;
            result.slots = count;
            result.stride = world.SnapshotBytes + 8;
            result.schema = schema;
            for (int i = 0; i < count; i++) *(long*)(result.data + i * result.stride) = -1;
            return true;
        }

        public bool Save(in World world)
        {
            if (data == null || world.SnapshotBytes + 8 != stride) return false;
            byte* slot = data + (world.Tick % slots) * stride;
            if (!world.Capture(slot + 8, stride - 8, schema)) return false;
            *(long*)slot = world.Tick;
            return true;
        }

        public bool Contains(long tick)
        {
            return data != null && tick >= 0 && *(long*)(data + (tick % slots) * stride) == tick;
        }

        public bool CanRestore(in World world, long tick)
        {
            if (!Contains(tick)) return false;
            byte* slot = data + (tick % slots) * stride;
            return world.CanRestore(slot + 8, stride - 8, schema);
        }

        public bool Restore(ref World world, long tick)
        {
            if (!Contains(tick)) return false;
            byte* slot = data + (tick % slots) * stride;
            if (!world.Restore(slot + 8, stride - 8, schema)) return false;
            for (int i = 0; i < slots; i++)
            {
                long* tag = (long*)(data + i * stride);
                if (*tag > tick) *tag = -1;
            }
            return true;
        }

        public bool Rewind(ref World world, ref NetTape tape, long tick, out long previousHead)
        {
            previousHead = tape.Head;
            if (world.Tick != previousHead || !tape.CanRewind(tick) || !Restore(ref world, tick)) return false;
            tape.Rewind(tick);
            return true;
        }
    }
}
