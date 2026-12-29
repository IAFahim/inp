namespace Inp
{
    public unsafe partial struct NetTape
    {
        struct State
        {
            public ulong Session, Schema;
            public long Head, Oldest, Dirty;
            public int Seats, Ticks, Limit, Actions;
        }

        struct Cell
        {
            public long Tick;
            public uint Generation, Revision;
            public int Count;
        }

        State* state;
        Cell* cells;
        Sample* samples;

        public long Head => state == null ? 0 : state->Head;
        public long Oldest => state == null ? 0 : state->Oldest;
        public long DirtyFrom => state == null ? long.MaxValue : state->Dirty;
        public int Seats => state == null ? 0 : state->Seats;

        public static long Bytes(int seats, int ticks, int samplesPerSeat)
        {
            if (seats < 1 || seats > World.MaxSeats || ticks < 1 || samplesPerSeat < 1 || samplesPerSeat > ushort.MaxValue)
                return 0;
            long bytes = sizeof(State) + (long)seats * ticks * (sizeof(Cell) + samplesPerSeat * sizeof(Sample));
            return sizeof(void*) == 4 && bytes > int.MaxValue ? 0 : bytes;
        }

        public static bool TryCreate(void* memory, long bytes, int seats, int ticks, int samplesPerSeat,
            ulong session, ulong schema, long startTick, out NetTape tape, int actions = 65536)
        {
            tape = default;
            long needed = Bytes(seats, ticks, samplesPerSeat);
            if (needed == 0 || bytes < needed || memory == null || ((ulong)memory & 7) != 0
                || startTick < 0 || startTick == long.MaxValue || actions < 1 || actions > 65536)
                return false;
            tape.state = (State*)memory;
            *tape.state = new State
            {
                Session = session, Schema = schema, Head = startTick, Oldest = startTick,
                Dirty = long.MaxValue, Seats = seats, Ticks = ticks, Limit = samplesPerSeat, Actions = actions
            };
            long count = (long)seats * ticks;
            tape.cells = (Cell*)(tape.state + 1);
            tape.samples = (Sample*)(tape.cells + count);
            for (long i = 0; i < count; i++) tape.cells[i].Generation = 0;
            return true;
        }

        public NetResult Receive(byte* packet, int length, ushort authorizedSeat, uint generation)
        {
            NetResult result = NetCodec.Inspect(packet, length, out NetHeader header, out int count);
            if (result != NetResult.Ok) return result;
            if (header.Seat != authorizedSeat) return NetResult.UnauthorizedSeat;
            if (header.Generation != generation) return NetResult.WrongGeneration;
            return Store(header, null, packet, count);
        }

        public NetResult Submit(NetHeader header, Sample* ordered, int count)
        {
            if (!NetCodec.Valid(header) || count < 0 || (count != 0 && ordered == null))
                return NetResult.InvalidArgument;
            return Store(header, ordered, null, count);
        }

        NetResult Store(NetHeader header, Sample* ordered, byte* packet, int count, bool validateOnly = false)
        {
            NetResult result = Address(header.Tick, header.Seat, out Cell* cell);
            if (result != NetResult.Ok) return result;
            if (header.Session != state->Session) return NetResult.WrongSession;
            if (header.Schema != state->Schema) return NetResult.WrongSchema;
            if (count > state->Limit) return NetResult.TooManySamples;
            bool present = Present(cell, header.Tick);
            if (present && header.Generation != cell->Generation) return NetResult.WrongGeneration;
            if (present && header.Revision < cell->Revision) return NetResult.StaleRevision;

            Sample* stored = Rows(cell);
            bool changed = count != (present ? cell->Count : 0);
            for (int i = 0; i < count; i++)
            {
                Sample sample = packet == null ? ordered[i] : NetCodec.ReadSample(packet, i);
                if (sample.Action >= state->Actions || (byte)sample.Phase > (byte)Phase.Cancel)
                    return NetResult.InvalidSample;
                if (!changed && !Same(stored[i], sample)) changed = true;
            }
            if (present && header.Revision == cell->Revision)
                return changed ? NetResult.Conflict : NetResult.Duplicate;
            if (validateOnly) return NetResult.Ok;

            if (changed)
            {
                for (int i = 0; i < count; i++)
                    stored[i] = packet == null ? ordered[i] : NetCodec.ReadSample(packet, i);
                MarkChanged(header.Tick);
            }
            cell->Tick = header.Tick;
            cell->Generation = header.Generation;
            cell->Revision = header.Revision;
            cell->Count = count;
            return NetResult.Ok;
        }

        static bool Same(Sample a, Sample b)
        {
            return a.Action == b.Action && a.Phase == b.Phase && a.Contact == b.Contact
                && a.X == b.X && a.Y == b.Y && a.Z == b.Z && a.W == b.W;
        }

        void MarkChanged(long tick)
        {
            if (tick < state->Head && tick < state->Dirty) state->Dirty = tick;
        }

        public NetResult Invalidate(ushort seat, uint oldGeneration, long fromTick)
        {
            if (state == null || seat >= state->Seats || oldGeneration == 0 || fromTick < 0)
                return NetResult.InvalidArgument;
            if (fromTick < state->Oldest) return NetResult.TooOld;
            for (int slot = 0; slot < state->Ticks; slot++)
            {
                Cell* cell = cells + (long)slot * state->Seats + seat;
                if (cell->Generation != oldGeneration || cell->Tick < fromTick) continue;
                if (cell->Count != 0) MarkChanged(cell->Tick);
                cell->Generation = 0;
            }
            return NetResult.Ok;
        }

        public NetResult Read(long tick, InputEvent* output, int capacity, out int count, out int missing)
        {
            count = 0;
            missing = 0;
            if (state == null || capacity < 0 || (capacity != 0 && output == null))
                return NetResult.InvalidArgument;
            if (state->Dirty != long.MaxValue) return NetResult.RewindRequired;
            if (tick != state->Head || tick == long.MaxValue) return NetResult.WrongTick;
            if (tick - state->Oldest >= state->Ticks) return NetResult.HistoryFull;

            Cell* row = Row(tick);
            for (int seat = 0; seat < state->Seats; seat++)
            {
                if (Present(row + seat, tick)) count += row[seat].Count;
                else missing++;
            }
            if (capacity < count) return NetResult.BufferTooSmall;

            int index = 0;
            for (int seat = 0; seat < state->Seats; seat++)
            {
                Cell* cell = row + seat;
                if (!Present(cell, tick)) continue;
                Sample* values = Rows(cell);
                for (int i = 0; i < cell->Count; i++)
                {
                    output[index++] = new InputEvent
                    {
                        Seat = (ushort)seat, Generation = cell->Generation, Value = values[i]
                    };
                }
            }
            state->Head = tick + 1;
            return NetResult.Ok;
        }

        public bool CanRewind(long tick)
        {
            return state != null && tick >= state->Oldest && tick <= state->Head && tick <= state->Dirty;
        }

        public NetResult Rewind(long tick)
        {
            if (state == null) return NetResult.InvalidArgument;
            if (tick < state->Oldest) return NetResult.TooOld;
            if (tick > state->Head) return NetResult.WrongTick;
            if (tick > state->Dirty) return NetResult.RewindRequired;
            state->Head = tick;
            state->Dirty = long.MaxValue;
            return NetResult.Ok;
        }

        public NetResult DiscardBefore(long tick)
        {
            if (state == null) return NetResult.InvalidArgument;
            if (tick < state->Oldest) return NetResult.TooOld;
            if (tick > state->Head) return NetResult.WrongTick;
            if (tick > state->Dirty) return NetResult.RewindRequired;
            state->Oldest = tick;
            return NetResult.Ok;
        }

        public ulong Receipts(ushort seat, uint generation, long newest)
        {
            if (state == null || seat >= state->Seats || generation == 0 || newest < 0) return 0;
            ulong mask = 0;
            for (int bit = 0; bit < 64 && newest - bit >= state->Oldest; bit++)
            {
                long tick = newest - bit;
                if (tick - state->Oldest >= state->Ticks) continue;
                Cell* cell = Row(tick) + seat;
                if (cell->Generation == generation && cell->Tick == tick) mask |= 1UL << bit;
            }
            return mask;
        }

        public NetResult Describe(long tick, ushort seat, out NetHeader header, out int count)
        {
            header = default;
            count = 0;
            NetResult result = Address(tick, seat, out Cell* cell);
            if (result != NetResult.Ok) return result;
            if (!Present(cell, tick)) return NetResult.Missing;
            header = new NetHeader
            {
                Session = state->Session, Schema = state->Schema, Tick = tick, Seat = seat,
                Generation = cell->Generation, Revision = cell->Revision
            };
            count = cell->Count;
            return NetResult.Ok;
        }

        public NetResult Write(long tick, ushort seat, byte* output, int capacity, out int written)
        {
            written = 0;
            NetResult result = Describe(tick, seat, out NetHeader header, out int count);
            if (result != NetResult.Ok) return result;
            return NetCodec.Write(header, Rows(Row(tick) + seat), count, output, capacity, out written);
        }

        NetResult Address(long tick, ushort seat, out Cell* cell)
        {
            cell = null;
            if (state == null || seat >= state->Seats || tick < 0 || tick == long.MaxValue)
                return NetResult.InvalidArgument;
            if (tick < state->Oldest) return NetResult.TooOld;
            if (tick - state->Oldest >= state->Ticks) return NetResult.TooFarAhead;
            cell = Row(tick) + seat;
            return NetResult.Ok;
        }

        Cell* Row(long tick) => cells + (tick % state->Ticks) * state->Seats;
        Sample* Rows(Cell* cell) => samples + (cell - cells) * state->Limit;
        static bool Present(Cell* cell, long tick) => cell->Generation != 0 && cell->Tick == tick;
    }
}
