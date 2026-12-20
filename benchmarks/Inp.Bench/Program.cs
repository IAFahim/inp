using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Inp;

static unsafe class Program
{
    const int Warmup = 32;
    const int Replay = 8;
    const ushort Attack = 0;

    static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        int ticks = 240;
        if (args.Length == 1 && args[0] == "--network")
        {
            NetworkBench.Run(ticks, Warmup);
            return 0;
        }
        if (args.Length > 1 || (args.Length == 1 && !int.TryParse(args[0], out ticks)) ||
            ticks < 4 || ticks > 1_000_000 || ticks % 4 != 0)
        {
            Console.Error.WriteLine("Usage: Inp.Bench [ticks | --network], ticks must be a multiple of 4 between 4 and 1000000");
            return 2;
        }
        Console.WriteLine($"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.ProcessArchitecture}, " +
            $"one thread, {Warmup} warmup ticks, {ticks} measured ticks, {Replay} replay ticks");
        Console.WriteLine("World.Advance in microseconds, including Fanout.Expand for shared routes.");
        Console.WriteLine("Each seat repeats press, hold, release, idle.");
        Console.WriteLine("8 actions, 4 rules including double press, 12 ticks of history, 8 events per route.");
        Console.WriteLine("mode seats targets/seat routes mean_us p50_us p95_us p99_us world_B checkpoint_B " +
            "audiences_B recipients_B expanded_B warm_managed_B signals digest");
        Measure(World.MaxLocalPlayers, 1, ticks);
        Measure(World.MaxSeats, 1, ticks);
        Measure(1, 100, ticks);
        Measure(World.MaxSeats, 100, ticks);
        Measure(World.MaxSeats, 100, ticks, shared: true);
        return 0;
    }

    struct Groups
    {
        public Audience* Audiences;
        public Recipient* Recipients;
        public Signal* Expanded;
        public int Members, PerRoute;
    }

    static void Measure(int seats, int perSeat, int ticks, bool shared = false)
    {
        int routes = shared ? seats : seats * perSeat;
        int routesPerSeat = routes / seats;
        var groups = new Groups { Members = seats * perSeat, PerRoute = shared ? perSeat : 1 };
        int audienceBytes = shared ? routes * sizeof(Audience) : 0;
        int recipientBytes = shared ? groups.Members * sizeof(Recipient) : 0;
        int expandedBytes = shared ? 2 * groups.Members * sizeof(Signal) : 0;
        var config = new Config
        {
            Seats = seats, Routes = routes, Actions = 8, Rules = 4, Signals = 2 * routes,
            History = 8, HistoryTicks = 12
        };
        long bytes = World.Bytes(config);
        void* arena = NativeMemory.Alloc(checked((nuint)bytes));
        void* checkpoint = null;
        try
        {
            if (!World.TryCreate(arena, bytes, config, 0, out World world))
                throw new InvalidOperationException("World creation failed");
            bool local = seats <= World.MaxLocalPlayers;
            for (ushort seat = 0; seat < seats; seat++)
            {
                bool joined = local ? world.JoinLocal(seat, 1) : world.Join(seat, 1);
                if (!joined) throw new InvalidOperationException("Join failed");
            }
            if (world.LocalPlayers != (local ? seats : 0)) throw new InvalidOperationException("Local count differs");
            for (int route = 0; route < routes; route++)
                if (!world.Bind(route, (ushort)(route / routesPerSeat), 1, (uint)route, 1))
                    throw new InvalidOperationException("Bind failed");

            if (shared)
            {
                groups.Audiences = (Audience*)NativeMemory.Alloc((nuint)audienceBytes);
                groups.Recipients = (Recipient*)NativeMemory.Alloc((nuint)recipientBytes);
                groups.Expanded = (Signal*)NativeMemory.Alloc((nuint)expandedBytes);
                for (int r = 0; r < routes; r++)
                    groups.Audiences[r] = new Audience
                    {
                        First = r * perSeat, Count = perSeat, Target = (uint)r, TargetGeneration = 1
                    };
                for (int i = 0; i < groups.Members; i++)
                    groups.Recipients[i] = new Recipient { Target = (uint)i, TargetGeneration = 1 };
            }

            InputEvent* inputs = stackalloc InputEvent[seats];
            Step* steps = stackalloc Step[] { Step.Press(Attack), Step.Hold(Attack, 2), Step.Release(Attack),
                Step.Press(Attack), Step.Press(Attack).Within(4, 4) };
            Rule* rules = stackalloc Rule[4];
            for (int i = 0; i < 4; i++)
                rules[i] = new Rule
                {
                    Route = -1, Slot = i, Id = (uint)i + 1, FirstStep = i, StepCount = i == 3 ? 2 : 1,
                    Lookback = i == 3 ? 4 : 0, Fire = i == 1 ? Fire.WhileTrue : Fire.EachMatch
                };
            var frame = new Frame
            {
                Inputs = inputs, Steps = steps, StepCount = 5, Rules = rules, RuleCount = 4
            };
            var samples = new long[ticks];
            for (int i = 0; i < Warmup; i++) Tick(ref world, frame, routesPerSeat, groups, out _);
            long signals = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < ticks; i++)
            {
                samples[i] = Tick(ref world, frame, routesPerSeat, groups, out int delivered);
                signals += delivered;
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated != 0 || signals != (long)groups.Members * ticks)
                throw new InvalidOperationException($"Unexpected warm allocation {allocated} B or signal total {signals}");

            long checkpointBytes = Checkpoints.Bytes(world, 1);
            checkpoint = NativeMemory.Alloc(checked((nuint)checkpointBytes));
            long savedTick = world.Tick;
            if (!Checkpoints.TryCreate(world, 1, checkpoint, checkpointBytes, 1, out Checkpoints ring) || !ring.Save(world))
                throw new InvalidOperationException("Checkpoint creation failed");
            for (int i = 0; i < Replay; i++) Tick(ref world, frame, routesPerSeat, groups, out _);
            ulong digest = world.Digest();
            if (!ring.Restore(ref world, savedTick) || world.Tick != savedTick)
                throw new InvalidOperationException("Restore failed");
            for (int i = 0; i < Replay; i++) Tick(ref world, frame, routesPerSeat, groups, out _);
            if (world.Digest() != digest) throw new InvalidOperationException("Replay diverged");

            Array.Sort(samples);
            double total = 0;
            foreach (long sample in samples) total += sample;
            double us = 1_000_000d / Stopwatch.Frequency;
            double Percentile(int rank) => samples[(ticks * rank + 99) / 100 - 1] * us;
            string mode = shared ? "shared" : "independent";
            Console.WriteLine($"{mode} {seats} {perSeat} {routes} {total * us / ticks:F3} {Percentile(50):F3} " +
                $"{Percentile(95):F3} {Percentile(99):F3} {bytes} {checkpointBytes} {audienceBytes} " +
                $"{recipientBytes} {expandedBytes} {allocated} {signals} {digest:X16}");
        }
        finally
        {
            NativeMemory.Free(groups.Expanded);
            NativeMemory.Free(groups.Recipients);
            NativeMemory.Free(groups.Audiences);
            NativeMemory.Free(checkpoint);
            NativeMemory.Free(arena);
        }
    }

    static long Tick(ref World world, Frame frame, int routesPerSeat, in Groups groups, out int delivered)
    {
        long tick = world.Tick;
        int phase = (int)(tick & 3);
        frame.InputCount = phase == 0 || phase == 2 ? world.Limits.Seats : 0;
        for (ushort seat = 0; seat < frame.InputCount; seat++)
            frame.Inputs[seat] = new InputEvent { Seat = seat, Generation = 1, Value = Sample.Button(Attack, phase == 0) };

        long start = Stopwatch.GetTimestamp();
        Status status = world.Advance(frame);
        delivered = world.SignalCount;
        Signal* output = world.Signals;
        if (status == Status.Ok && groups.Expanded != null)
        {
            status = Fanout.Expand(output, world.SignalCount, groups.Audiences, world.Limits.Routes,
                groups.Recipients, groups.Members, groups.Expanded, 2 * groups.Members, out delivered);
            output = groups.Expanded;
        }
        long elapsed = Stopwatch.GetTimestamp() - start;

        int signalsPerRoute = phase == 3 ? 0 : phase == 0 && tick >= 4 ? 2 : 1;
        int expected = groups.Members * signalsPerRoute;
        if (status != Status.Ok || world.SignalCount != world.Limits.Routes * signalsPerRoute ||
            delivered != expected || world.Tick != tick + 1)
            throw new InvalidOperationException($"Tick {tick} returned {status} and {delivered} of {expected} signals");
        for (int i = 0; i < delivered; i++)
        {
            ref Signal signal = ref output[i];
            int source = i / groups.PerRoute;
            int route = source / signalsPerRoute;
            int target = route * groups.PerRoute + i % groups.PerRoute;
            int slot = source % signalsPerRoute == 0 ? phase : 3;
            if (signal.Tick != tick || signal.Order != i || signal.Route != route || signal.Target != target ||
                signal.Seat != route / routesPerSeat || signal.Slot != slot || signal.Id != slot + 1 ||
                signal.TargetGeneration != 1 || signal.Generation != 1)
                throw new InvalidOperationException($"Unexpected signal at tick {tick}, index {i}");
        }
        return elapsed;
    }
}
