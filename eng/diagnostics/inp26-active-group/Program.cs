using System;
using System.Diagnostics;
using System.IO;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Inp;

internal static unsafe class GroupLossBench
{
    const int Warmup = 32, Measured = 240, Cycle = 8, CheckRoutes = 16, TimedRoutes = 1024;
    const ulong Schema = 0x494E503236UL, Seed = 14695981039346656037UL;
    enum Cohort { Plain, Active, Reuse, Separate, Reset }

    static void Need(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    static string Sha(string path)
        => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    static ulong Fold(ulong hash, long value)
        => unchecked((hash ^ (ulong)value) * 1099511628211UL);

    static InputEvent Input(int route, Sample value)
        => new InputEvent { Seat = (ushort)route, Generation = 1, Value = value };

    static Rule RuleFor(uint id, int slot, uint window, int first, int group, int priority, int lookback, long end)
        => new Rule
        {
            Route = -1, Id = id, Slot = slot, Window = window, FirstStep = first, StepCount = 1,
            Group = group, Priority = priority, Lookback = lookback, End = end,
            Fire = Fire.EachMatch, Outcome = Outcome.Action, Argument = (int)id
        };

    static int PhaseOf(long tick) => (int)(tick % Cycle);

    static uint ActivationOf(long tick, bool fresh)
        => checked((uint)(tick / Cycle * 2 + (fresh ? 2 : 1)));

    static bool FreshEmits(Cohort cohort, bool fixedProduct)
        => cohort == Cohort.Plain || cohort == Cohort.Active || cohort == Cohort.Separate
            || cohort == Cohort.Reuse && fixedProduct;

    static int SignalsPerCycle(Cohort cohort, bool fixedProduct)
        => 4 + (cohort == Cohort.Plain ? 1 : 0) + (FreshEmits(cohort, fixedProduct) ? 1 : 0);

    static void Prepare(ref Frame frame, long tick, int routes, Cohort cohort)
    {
        int phase = PhaseOf(tick);
        bool old = phase >= 2 && phase <= 5;
        bool fresh = phase >= 6;
        frame.InputCount = 0;
        frame.WindowCount = old || fresh ? routes : 0;
        frame.BlockCount = 0;
        for (int r = 0; r < routes; r++)
        {
            if (old || fresh)
            {
                frame.Windows[r] = new Window
                {
                    Route = r, Id = fresh ? 20u : 10u,
                    Start = tick - phase + (fresh ? 6 : 2), Activation = ActivationOf(tick, fresh)
                };
            }
            if (phase == 0 || phase == 1)
                frame.Inputs[frame.InputCount++] = Input(r, Sample.Button(0, phase == 0));
            else if (old)
            {
                frame.Inputs[frame.InputCount++] = Input(r, new Sample { Action = 1, Phase = Phase.Pulse });
                if (phase == 5)
                    frame.Inputs[frame.InputCount++] = Input(r, Sample.Button(2, true));
            }
            else if (phase == 6)
                frame.Inputs[frame.InputCount++] = Input(r, Sample.Button(2, false));
        }
        if (cohort == Cohort.Reset && phase == 6)
        {
            frame.Blocks[0] = new Block
            {
                Kind = BlockKind.Reset, Route = -1, Slot = 1, Action = -1,
                Start = tick, End = tick + 1
            };
            frame.BlockCount = 1;
        }
    }

    static ulong SignalAt(Signal signal, long tick, int route, int index,
        uint id, int slot, uint activation, ushort action, Phase phase, ulong hash)
    {
        Need(signal.Tick == tick && signal.Route == route && signal.Slot == slot
            && signal.Target == (uint)route + 100u && signal.TargetGeneration == 7
            && signal.Seat == route && signal.Generation == 1 && signal.Id == id
            && signal.Outcome == Outcome.Action && signal.Argument == (int)id
            && signal.Order == (uint)index && signal.Activation == activation
            && signal.Value.Action == action && signal.Value.Phase == phase
            && signal.Value.X == 0 && signal.Value.Y == 0 && signal.Value.Z == 0
            && signal.Value.W == 0 && signal.Value.Contact == 0, "Unexpected signal identity or payload");
        hash = Fold(hash, signal.Tick);
        hash = Fold(hash, signal.Route);
        hash = Fold(hash, signal.Slot);
        hash = Fold(hash, signal.Target);
        hash = Fold(hash, signal.TargetGeneration);
        hash = Fold(hash, signal.Seat);
        hash = Fold(hash, signal.Generation);
        hash = Fold(hash, signal.Id);
        hash = Fold(hash, (byte)signal.Outcome);
        hash = Fold(hash, signal.Argument);
        hash = Fold(hash, signal.Order);
        hash = Fold(hash, signal.Activation);
        hash = Fold(hash, signal.Value.Action);
        hash = Fold(hash, (byte)signal.Value.Phase);
        hash = Fold(hash, signal.Value.X);
        hash = Fold(hash, signal.Value.Y);
        hash = Fold(hash, signal.Value.Z);
        hash = Fold(hash, signal.Value.W);
        return Fold(hash, signal.Value.Contact);
    }

    static long Tick(ref World world, ref Frame frame, int routes, Cohort cohort, bool fixedProduct,
        bool measure, ref ulong hash, ref long signals)
    {
        long tick = world.Tick;
        int phase = PhaseOf(tick);
        Prepare(ref frame, tick, routes, cohort);
        long start = measure ? Stopwatch.GetTimestamp() : 0;
        Status status = world.Advance(frame);
        long elapsed = measure ? Stopwatch.GetTimestamp() - start : 0;
        Need(status == Status.Ok && world.Tick == tick + 1, "Advance failed or advanced wrong tick");
        bool winner = phase >= 2 && phase <= 5;
        bool loser = cohort == Cohort.Plain && phase == 2;
        bool fresh = phase == 6 && FreshEmits(cohort, fixedProduct);
        int count = routes * ((winner ? 1 : 0) + (loser ? 1 : 0) + (fresh ? 1 : 0));
        Need(world.SignalCount == count, "Wrong signal count");
        hash = Fold(Fold(hash, tick), count);
        int i = 0;
        for (int r = 0; r < routes; r++)
        {
            if (winner)
            {
                hash = SignalAt(world.Signals[i], tick, r, i, 101, 0,
                    ActivationOf(tick, false), 1, Phase.Pulse, hash);
                i++;
            }
            if (loser)
            {
                hash = SignalAt(world.Signals[i], tick, r, i, 202, 1,
                    ActivationOf(tick, false), 0, Phase.Up, hash);
                i++;
            }
            if (fresh)
            {
                hash = SignalAt(world.Signals[i], tick, r, i, 303,
                    cohort == Cohort.Separate ? 2 : 1, ActivationOf(tick, true),
                    (ushort)(cohort == Cohort.Plain || cohort == Cohort.Active ? 2 : 0),
                    Phase.Up, hash);
                i++;
            }
        }
        Need(i == count && elapsed >= 0, "Signal census or clock");
        signals += count;
        return elapsed;
    }

    static void VerifyHistory(ref World world, int routes)
    {
        Need(world.Tick >= Cycle && PhaseOf(world.Tick) == 0, "History boundary");
        long cycle = world.Tick - Cycle;
        for (int r = 0; r < routes; r++)
        {
            int release0 = 0, release2 = 0, count = world.HistoryCount(r);
            for (int i = 0; i < count; i++)
            {
                Need(world.TryHistory(r, i, out HistoryEvent e), "History read failed");
                if (e.Value.Phase != Phase.Up) continue;
                if (e.Value.Action == 0 && e.Tick == cycle + 1)
                {
                    Need(e.HeldSince == cycle && e.Consumed == 0, "Old release altered or consumed");
                    release0++;
                }
                if (e.Value.Action == 2 && e.Tick == cycle + 6)
                {
                    Need(e.HeldSince == cycle + 5 && e.Consumed == 0, "Fresh release altered or consumed");
                    release2++;
                }
            }
            Need(release0 == 1 && release2 == 1
                && world.TryRead(r, 0, out ActionState a) && a.Held == 0
                && world.TryRead(r, 2, out ActionState b) && b.Held == 0, "Release history or held state");
        }
    }

    static ulong Replay(ref World world, ref Frame frame, int routes, Cohort cohort, bool fixedProduct,
        void* snapshot, long snapshotBytes)
    {
        Need(world.Capture(snapshot, snapshotBytes, Schema), "Capture");
        long at = world.Tick, count0 = 0, count1 = 0;
        ulong hash0 = Seed, hash1 = Seed;
        for (int i = 0; i < Cycle; i++)
            _ = Tick(ref world, ref frame, routes, cohort, fixedProduct, false, ref hash0, ref count0);
        VerifyHistory(ref world, routes);
        ulong state = world.Digest();
        Need(world.CanRestore(snapshot, snapshotBytes, Schema)
            && world.Restore(snapshot, snapshotBytes, Schema) && world.Tick == at, "Restore");
        for (int i = 0; i < Cycle; i++)
            _ = Tick(ref world, ref frame, routes, cohort, fixedProduct, false, ref hash1, ref count1);
        VerifyHistory(ref world, routes);
        Need(hash0 == hash1 && count0 == count1 && world.Digest() == state
            && count0 == routes * SignalsPerCycle(cohort, fixedProduct), "Same-image replay diverged");
        return state;
    }

    static void Run(Cohort cohort, int routes, bool timed, bool fixedProduct, bool fullUntimed = false)
    {
        Need(routes == CheckRoutes || routes == TimedRoutes, "Unapproved route count");
        Need(!timed && (!fullUntimed || routes == TimedRoutes && (cohort == Cohort.Plain || cohort == Cohort.Active)),
            "Only the two approved full untimed cohorts are permitted");
        var cfg = new Config
        {
            Seats = routes, Routes = routes, Actions = 3, History = 16,
            HistoryTicks = Cycle, Rules = 3, Signals = 2 * routes
        };
        long worldBytes = World.Bytes(cfg);
        Need(worldBytes > 0, "World size");
        void* memory = null;
        void* snapshot = null;
        InputEvent* input = null;
        Window* windows = null;
        try
        {
            memory = NativeMemory.AllocZeroed((nuint)worldBytes);
            input = (InputEvent*)NativeMemory.AllocZeroed((nuint)(2 * routes), (nuint)sizeof(InputEvent));
            windows = (Window*)NativeMemory.AllocZeroed((nuint)routes, (nuint)sizeof(Window));
            Need(memory != null && input != null && windows != null, "World backing storage");
            Need(World.TryCreate(memory, worldBytes, cfg, 0, out World world), "World creation");
            long snapshotBytes = world.SnapshotBytes;
            snapshot = NativeMemory.AllocZeroed((nuint)snapshotBytes);
            Need(snapshot != null && snapshotBytes > 0, "Snapshot size");
            for (int r = 0; r < routes; r++)
                Need(world.Join((ushort)r, 1) && world.Bind(r, (ushort)r, 1, (uint)r + 100u, 7), "Join/bind");

            int group = cohort == Cohort.Plain ? 0 : 7;
            int slot = cohort == Cohort.Separate ? 2 : 1;
            ushort freshAction = (ushort)(cohort == Cohort.Plain || cohort == Cohort.Active ? 2 : 0);
            Rule* rules = stackalloc Rule[3]
            {
                RuleFor(101, 0, 10, 0, group, -1, 0, 4),
                RuleFor(202, 1, 10, 1, group, 0, 5, 4),
                RuleFor(303, slot, 20, 2, cohort == Cohort.Plain ? 0 : 9, 0, 6, 2)
            };
            Step* steps = stackalloc Step[3] { Step.Pulse(1), Step.Release(0, 1), Step.Release(freshAction, 1) };
            Block* blocks = stackalloc Block[1];
            var frame = new Frame
            {
                Inputs = input, Windows = windows, Rules = rules, RuleCount = 3,
                Steps = steps, StepCount = 3, Blocks = blocks
            };

            int warm = fullUntimed ? Warmup : 0, ticks = fullUntimed ? Measured : 2 * Cycle;
            long[] samples = new long[timed ? ticks : 0];
            long count = 0;
            ulong hash = Seed;
            for (int i = 0; i < warm; i++)
                _ = Tick(ref world, ref frame, routes, cohort, fixedProduct, timed, ref hash, ref count);
            Need(count == (long)routes * (warm / Cycle) * SignalsPerCycle(cohort, fixedProduct), "Warmup signal total");
            hash = Seed; count = 0;
            long before = timed ? GC.GetAllocatedBytesForCurrentThread() : 0;
            for (int i = 0; i < ticks; i++)
            {
                long elapsed = Tick(ref world, ref frame, routes, cohort, fixedProduct, timed, ref hash, ref count);
                if (timed) samples[i] = elapsed;
            }
            long allocated = timed ? GC.GetAllocatedBytesForCurrentThread() - before : -1;
            Need(count == (long)routes * (ticks / Cycle) * SignalsPerCycle(cohort, fixedProduct), "Measured/check signal total");
            Need(!timed || allocated == 0, "Unexpected caller-thread warm allocation");
            VerifyHistory(ref world, routes);
            ulong replayState = Replay(ref world, ref frame, routes, cohort, fixedProduct, snapshot, snapshotBytes);
            string role = fixedProduct ? "fixed" : "stock";
            Console.WriteLine($"RESULT role={role} cohort={cohort} timed={timed} routes={routes} warm={warm} ticks={ticks} " +
                $"signals={count} semantic={hash:X16} world_B={worldBytes} snapshot_B={snapshotBytes} warm_managed_B={allocated} " +
                $"freshPerCycle={(FreshEmits(cohort, fixedProduct) ? routes : 0)} replay=equal replayState={replayState:X16} clockFrequency={Stopwatch.Frequency}");
            if (timed)
                for (int i = 0; i < ticks; i++)
                    Console.WriteLine($"TICK cohort={cohort} i={i} phase={i % Cycle} elapsed={samples[i]}");
        }
        finally
        {
            NativeMemory.Free(snapshot);
            NativeMemory.Free(windows);
            NativeMemory.Free(input);
            NativeMemory.Free(memory);
        }
    }

    static int Main(string[] args)
    {
        Need(args.Length == 3 && (args[0] == "stock" || args[0] == "fixed")
            && args[2] == "qualify", "Usage: GroupLossBench stock|fixed expectedInpSHA256 qualify");
        string want = args[1];
        Need(want.Length == 64 && Array.TrueForAll(want.ToCharArray(), c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f'),
            "Expected lowercase Inp.dll SHA256");
        var assembly = typeof(World).Assembly;
        var target = (System.Runtime.Versioning.TargetFrameworkAttribute)Attribute.GetCustomAttribute(assembly,
            typeof(System.Runtime.Versioning.TargetFrameworkAttribute));
        Need(target?.FrameworkName == ".NETCoreApp,Version=v10.0", "Expected actual net10.0 product");
        string path = assembly.Location;
        Need(path == Path.Combine(AppContext.BaseDirectory, "Inp.dll") && new FileInfo(path).LinkTarget == null
            && Sha(path) == want, "Actual loaded Inp.dll mismatch");
        Need(Environment.Is64BitProcess && !GCSettings.IsServerGC
            && RuntimeInformation.FrameworkDescription == ".NET 10.0.16", "Expected pinned ordinary .NET 10.0.16 workstation host");
        bool fixedProduct = args[0] == "fixed";
        Console.WriteLine($"IDENTITY role={args[0]} mode={args[2]} assembly={path} sha256={want} " +
            $"runtime={RuntimeInformation.FrameworkDescription} arch={RuntimeInformation.ProcessArchitecture} " +
            $"cpu={Environment.ProcessorCount} serverGC={GCSettings.IsServerGC} clockFrequency={Stopwatch.Frequency}");
        Run(Cohort.Plain, CheckRoutes, false, fixedProduct);
        Run(Cohort.Active, CheckRoutes, false, fixedProduct);
        Run(Cohort.Reuse, CheckRoutes, false, fixedProduct);
        Run(Cohort.Separate, CheckRoutes, false, fixedProduct);
        Run(Cohort.Reset, CheckRoutes, false, fixedProduct);
        Console.WriteLine($"SEMANTICS role={args[0]} sameSlotOldRelease={(fixedProduct ? "CORRECTED" : "KNOWN_STOCK_LOSS")} " +
            "default=matched active=matched separateSlot=matched explicitReset=matched");
        Run(Cohort.Plain, TimedRoutes, false, fixedProduct, true);
        Run(Cohort.Active, TimedRoutes, false, fixedProduct, true);
        Need(Sha(path) == want, "Loaded Inp.dll changed");
        Console.WriteLine($"TERMINAL role={args[0]} mode={args[2]} verified=true");
        return 0;
    }
}
