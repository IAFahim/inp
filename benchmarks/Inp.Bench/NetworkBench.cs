using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Inp;

static unsafe class NetworkBench
{
    const int Seats = World.MaxSeats;
    const int Samples = 4;
    const int Depth = 8;
    const int Events = Seats * Samples;

    public static void Run(int ticks, int warmup)
    {
        Config limits = new()
        {
            Seats = Seats, Actions = 8, Routes = Seats, HistoryTicks = 2, History = 8,
            Rules = 2, Signals = Events
        };
        long size = World.Bytes(limits);
        long tapeSize = NetTape.Bytes(Seats, Depth, Samples);
        void* data = NativeMemory.Alloc((nuint)size);
        void* storage = NativeMemory.Alloc((nuint)tapeSize);
        InputEvent* input = (InputEvent*)NativeMemory.Alloc((nuint)(Events * sizeof(InputEvent)));
        void* snapshots = null;
        try
        {
            if (!World.TryCreate(data, size, limits, 0, out World world) ||
                !NetTape.TryCreate(storage, tapeSize, Seats, Depth, Samples, 12, 3, 0, out var tape, limits.Actions))
                throw new InvalidOperationException("Setup failed");
            long checkpointSize = Checkpoints.Bytes(world, Depth);
            snapshots = NativeMemory.Alloc((nuint)checkpointSize);
            if (!Checkpoints.TryCreate(world, Depth, snapshots, checkpointSize, 3, out var ring))
                throw new InvalidOperationException("Checkpoint setup failed");
            for (ushort seat = 0; seat < Seats; seat++)
                if (!world.Join(seat, 1) || !world.Bind(seat, seat, 1, seat, 1))
                    throw new InvalidOperationException("Binding failed");

            Step* steps = stackalloc Step[] { Step.Press(0), Step.Release(0) };
            Rule* rules = stackalloc Rule[]
            {
                new Rule { Route = -1, StepCount = 1, Fire = Fire.EachMatch },
                new Rule { Route = -1, StepCount = 1, Slot = 1, FirstStep = 1, Fire = Fire.EachMatch }
            };
            Frame frame = new() { Steps = steps, StepCount = 2, Rules = rules, RuleCount = 2 };
            Sample* values = stackalloc Sample[]
            {
                Sample.Button(0, true), Sample.Button(0, false), Sample.Button(0, true), Sample.Button(0, false)
            };
            int capacity = NetCodec.Bytes(Samples);
            byte* packet = stackalloc byte[capacity];
            NetHeader header = new() { Generation = 1, Session = 12, Schema = 3, Revision = 1 };
            long[] ingress = new long[ticks], save = new long[ticks], simulate = new long[ticks], total = new long[ticks];
            long before = 0;
            for (int i = -warmup; i < ticks; i++)
            {
                if (i == 0) before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                header.Tick = world.Tick;
                if (world.Tick >= Depth && tape.DiscardBefore(world.Tick - Depth + 1) != NetResult.Ok)
                    throw new InvalidOperationException("Tape discard failed");
                for (int seat = Seats - 1; seat >= 0; seat--)
                {
                    header.Seat = (ushort)seat;
                    if (NetCodec.Write(header, values, Samples, packet, capacity, out int length) != NetResult.Ok ||
                        tape.Receive(packet, length, header.Seat, 1) != NetResult.Ok)
                        throw new InvalidOperationException("Packet failure");
                }
                long received = Stopwatch.GetTimestamp();
                if (!ring.Save(world)) throw new InvalidOperationException("Checkpoint failed");
                long saved = Stopwatch.GetTimestamp();
                Advance(ref world, ref tape, frame, input, Events);
                long end = Stopwatch.GetTimestamp();
                for (int j = 0; j < Events; j++)
                    if (world.Signals[j].Seat != j / Samples || world.Signals[j].Slot != j / 2 % 2 ||
                        world.Signals[j].Tick != header.Tick || world.Signals[j].Order != j)
                        throw new InvalidOperationException("Output order differs");
                if (i < 0) continue;
                ingress[i] = received - start;
                save[i] = saved - received;
                simulate[i] = end - saved;
                total[i] = end - start;
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated != 0) throw new InvalidOperationException($"Allocated {allocated} bytes");
            ulong expected = world.Digest();
            header.Tick = world.Tick - Depth;
            header.Seat = 0;
            for (uint revision = 2; revision <= 3; revision++)
            {
                header.Revision = revision;
                int count = revision == 2 ? 0 : Samples;
                if (tape.Submit(header, values, count) != NetResult.Ok || tape.DirtyFrom != header.Tick ||
                    !ring.Rewind(ref world, ref tape, header.Tick, out long head))
                    throw new InvalidOperationException("Correction failed");
                while (world.Tick < head)
                {
                    if (!ring.Save(world)) throw new InvalidOperationException("Replay checkpoint failed");
                    int wanted = world.Tick == header.Tick ? Events - Samples + count : Events;
                    Advance(ref world, ref tape, frame, input, wanted);
                }
            }
            if (expected != world.Digest()) throw new InvalidOperationException("Replay diverged");
            Console.WriteLine($"{Seats} seats, {Events} edges per tick, reverse arrival, {warmup} warmup, {ticks} measured");
            Console.WriteLine($"world_B {size} ring_B {checkpointSize} tape_B {tapeSize} scratch_B {Events * sizeof(InputEvent)}");
            Console.WriteLine($"packet_B/tick {Seats * capacity} warm_managed_B {allocated} replay_digest {expected:X16}");
            Console.WriteLine("stage mean_us p50_us p95_us p99_us");
            Report("codec+tape", ingress);
            Report("checkpoint", save);
            Report("read+advance", simulate);
            Report("total", total);
        }
        finally
        {
            NativeMemory.Free(snapshots);
            NativeMemory.Free(input);
            NativeMemory.Free(storage);
            NativeMemory.Free(data);
        }
    }

    static void Advance(ref World world, ref NetTape tape, Frame frame, InputEvent* input, int expected)
    {
        if (world.AdvanceNetwork(ref tape, frame, input, Events, out var status, out int gaps) != NetResult.Ok ||
            status != Status.Ok || gaps != 0 || world.SignalCount != expected)
            throw new InvalidOperationException("Unexpected result");
    }

    static void Report(string name, long[] times)
    {
        Array.Sort(times);
        double total = 0;
        foreach (long value in times) total += value;
        double us = 1_000_000d / Stopwatch.Frequency;
        double P(int p) => times[(p * times.Length + 99) / 100 - 1] * us;
        Console.WriteLine($"{name} {total * us / times.Length:F3} {P(50):F3} {P(95):F3} {P(99):F3}");
    }
}
