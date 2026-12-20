namespace Inp
{
    public unsafe partial struct World
    {
        public const int MaxSeats = 1024;
        public const int MaxLocalPlayers = 16;

        struct SeatState
        {
            public uint Generation;
            public byte Active;
        }

        struct RouteState
        {
            public uint Generation, Target, TargetGeneration;
            public ushort Seat;
            public int Count;
        }

        struct Gate
        {
            public byte Mask, Rearm, Provided, Muted;
            public int Provider, ProviderSlot;
            public long ProviderStart;
        }

        struct Memory
        {
            public long Start, LastSeen, TerminalTick, FiredTick, Floor, PendingSince;
            public int WonGroup;
            public uint Activation, TerminalOrder, Id;
            public byte Seen, Fired, True, Pending;
        }

        struct Bank
        {
            public byte* Base;
            public SeatState* Seats;
            public ActionState* Sources;
            public RouteState* Routes;
            public ActionState* States;
            public Gate* Gates;
            public HistoryEvent* Events;
            public Memory* Rules;
        }

        Config config;
        Bank live, next;
        long bankSize;
        long tick;
        Signal* output;
        int emitted;
        int* firstRoute;
        int* nextRoute;
        int* ruleCounts;
        int* ruleOrder;
        uint* localGenerations;

        public long Tick => tick;
        public Signal* Signals => output;
        public int SignalCount => emitted;
        public Config Limits => config;
        public bool IsCreated => live.Base != null;

        static long Aligned(long size) => (size + 7) & ~7L;

        static long BankBytes(Config c)
        {
            return Aligned((long)c.Seats * sizeof(SeatState))
                + Aligned((long)c.Seats * c.Actions * sizeof(ActionState))
                + Aligned((long)c.Routes * sizeof(RouteState))
                + Aligned((long)c.Routes * c.Actions * sizeof(ActionState))
                + Aligned((long)c.Routes * c.Actions * sizeof(Gate))
                + Aligned((long)c.Routes * c.History * sizeof(HistoryEvent))
                + Aligned((long)c.Routes * c.Rules * sizeof(Memory));
        }

        public static long Bytes(Config c)
        {
            if (c.Seats < 1 || c.Seats > MaxSeats || c.Actions < 1 || c.Actions > 65536 ||
                c.Routes < 1 || c.Rules < 1 || c.Signals < 1 || c.History < 1 ||
                c.History > Matcher.MaxHistory || c.HistoryTicks < 1 ||
                (long)c.Routes * c.Actions > int.MaxValue || (long)c.Routes * c.History > int.MaxValue ||
                (long)c.Routes * c.Rules > int.MaxValue || c.RecordOnlyInWindows > 1) return 0;
            return BankBytes(c) * 2 + Aligned((long)c.Signals * sizeof(Signal)) +
                Aligned((2L * c.Seats + 2L * c.Routes + (long)c.Routes * c.Rules) * sizeof(int));
        }

        static Bank Layout(byte* p, Config c)
        {
            Bank b = default;
            b.Base = p;
            b.Seats = (SeatState*)p;
            p += Aligned((long)c.Seats * sizeof(SeatState));
            b.Sources = (ActionState*)p;
            p += Aligned((long)c.Seats * c.Actions * sizeof(ActionState));
            b.Routes = (RouteState*)p;
            p += Aligned((long)c.Routes * sizeof(RouteState));
            b.States = (ActionState*)p;
            p += Aligned((long)c.Routes * c.Actions * sizeof(ActionState));
            b.Gates = (Gate*)p;
            p += Aligned((long)c.Routes * c.Actions * sizeof(Gate));
            b.Events = (HistoryEvent*)p;
            p += Aligned((long)c.Routes * c.History * sizeof(HistoryEvent));
            b.Rules = (Memory*)p;
            return b;
        }

        static void Clear(void* data, long bytes)
        {
            byte* p = (byte*)data;
            for (long i = 0; i < bytes; i++) p[i] = 0;
        }

        static void Copy(byte* src, byte* dst, long length)
        {
#if UNITY_5_3_OR_NEWER
            for (long i = 0; i < length; i += 8) *(ulong*)(dst + i) = *(ulong*)(src + i);
#else
            System.Buffer.MemoryCopy(src, dst, length, length);
#endif
        }

        public static bool TryCreate(void* memory, long bytes, Config config, long startTick, out World world)
        {
            world = default;
            long need = Bytes(config);
            if (need == 0 || bytes < need || memory == null || ((ulong)memory & 7) != 0 ||
                startTick < 0 || (sizeof(void*) == 4 && need > int.MaxValue)) return false;
            Clear(memory, need);
            world.config = config;
            world.tick = startTick;
            world.bankSize = BankBytes(config);
            world.live = Layout((byte*)memory, config);
            world.next = Layout((byte*)memory + world.bankSize, config);
            world.output = (Signal*)((byte*)memory + 2 * world.bankSize);
            world.firstRoute = (int*)((byte*)world.output + Aligned((long)config.Signals * sizeof(Signal)));
            world.nextRoute = world.firstRoute + config.Seats;
            world.ruleCounts = world.nextRoute + config.Routes;
            world.ruleOrder = world.ruleCounts + config.Routes;
            world.localGenerations = (uint*)(world.ruleOrder + config.Routes * config.Rules);
            return true;
        }

        public int LocalPlayers
        {
            get
            {
                int total = 0;
                for (int i = 0; i < config.Seats; i++)
                    if (localGenerations[i] != 0) total++;
                return total;
            }
        }

        public bool JoinLocal(ushort seat, uint generation)
        {
            if (seat >= config.Seats || (localGenerations[seat] == 0 && LocalPlayers == MaxLocalPlayers))
                return false;
            if (!Join(seat, generation)) return false;
            localGenerations[seat] = generation;
            return true;
        }

        public bool ReleaseLocal(ushort seat, uint generation)
        {
            if (seat >= config.Seats || generation == 0 || localGenerations[seat] != generation) return false;
            localGenerations[seat] = 0;
            return true;
        }

        public bool Join(ushort seat, uint generation)
        {
            if (seat >= config.Seats || generation == 0) return false;
            ref SeatState current = ref live.Seats[seat];
            if (generation == current.Generation) return current.Active != 0;
            if (generation < current.Generation) return false;
            if (current.Active != 0) Leave(seat, current.Generation);
            current.Generation = generation;
            current.Active = 1;
            return true;
        }

        public bool Leave(ushort seat, uint generation)
        {
            if (!Connected(seat, generation)) return false;
            for (int r = 0; r < config.Routes; r++)
                if (live.Routes[r].Seat == seat && live.Routes[r].Generation != 0) Unbind(r);
            live.Seats[seat].Active = 0;
            ReleaseLocal(seat, generation);
            Clear(live.Sources + seat * config.Actions, (long)config.Actions * sizeof(ActionState));
            return true;
        }

        public bool Connected(ushort seat, uint generation)
        {
            return seat < config.Seats && live.Seats[seat].Active != 0 &&
                live.Seats[seat].Generation == generation;
        }

        public bool Bind(int route, ushort seat, uint generation, uint target, uint targetGeneration)
        {
            if ((uint)route >= (uint)config.Routes || !Connected(seat, generation) || targetGeneration == 0) return false;
            ref RouteState binding = ref live.Routes[route];
            if (binding.Seat == seat && binding.Generation == generation &&
                binding.Target == target && binding.TargetGeneration == targetGeneration) return true;
            Unbind(route);
            binding.Seat = seat;
            binding.Generation = generation;
            binding.Target = target;
            binding.TargetGeneration = targetGeneration;
            for (int a = 0; a < config.Actions; a++)
            {
                ActionState source = live.Sources[seat * config.Actions + a];
                int index = route * config.Actions + a;
                live.Gates[index].Rearm = source.Held;
                if (source.Value.Phase == Phase.Value) live.States[index] = source;
            }
            return true;
        }

        public bool Unbind(int route)
        {
            if ((uint)route >= (uint)config.Routes) return false;
            live.Routes[route] = default;
            Clear(live.States + route * config.Actions, (long)config.Actions * sizeof(ActionState));
            Clear(live.Gates + route * config.Actions, (long)config.Actions * sizeof(Gate));
            Clear(live.Rules + route * config.Rules, (long)config.Rules * sizeof(Memory));
            Clear(live.Events + route * config.History, (long)config.History * sizeof(HistoryEvent));
            return true;
        }

        public bool TryRead(int route, int action, out ActionState state)
        {
            state = default;
            if ((uint)route >= (uint)config.Routes || (uint)action >= (uint)config.Actions ||
                live.Routes[route].Generation == 0) return false;
            state = live.States[route * config.Actions + action];
            return true;
        }

        public int HistoryCount(int route)
        {
            return (uint)route < (uint)config.Routes ? live.Routes[route].Count : 0;
        }

        public bool TryHistory(int route, int index, out HistoryEvent value)
        {
            value = default;
            if ((uint)index >= (uint)HistoryCount(route)) return false;
            value = live.Events[route * config.History + index];
            return true;
        }
    }
}
