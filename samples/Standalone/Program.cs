using System;
using System.Runtime.InteropServices;
using Inp;

static unsafe class Program
{
    const ushort Attack = 0;
    const uint Finisher = 42;

    static void Main()
    {
        Config limits = new()
        {
            Seats = 1, Routes = 1, Actions = 1, Rules = 2,
            History = 16, HistoryTicks = 12, Signals = 2
        };
        long size = World.Bytes(limits);
        void* data = NativeMemory.Alloc((nuint)size);
        void* initial = null;
        try
        {
            if (!World.TryCreate(data, size, limits, 0, out World world) ||
                !world.JoinLocal(0, 1) || !world.Bind(0, 0, 1, 99, 1))
                throw new InvalidOperationException("Setup failed");

            long bytes = world.SnapshotBytes;
            initial = NativeMemory.Alloc((nuint)bytes);
            if (!world.Capture(initial, bytes)) throw new InvalidOperationException("Capture failed");
            var first = Play(ref world, 5);
            if (!world.Restore(initial, bytes)) throw new InvalidOperationException("Restore failed");
            var corrected = Play(ref world, 4);
            if (!world.Restore(initial, bytes)) throw new InvalidOperationException("Restore failed");
            var replay = Play(ref world, 5);

            if (first != replay || first.Position != 10 || first.Plays != 1 ||
                corrected.Position != 8 || corrected.Plays != 0)
                throw new InvalidOperationException("Replay diverged");

            Console.WriteLine($"Five attacks move target 99 to x={first.Position} and start timeline {Finisher} once.");
            Console.WriteLine($"Removing the fifth press gives x={corrected.Position} and no finisher.");
            Console.WriteLine($"Restoring the press reproduces the position, finisher and input digest {replay.Digest:X16}.");
        }
        finally
        {
            NativeMemory.Free(initial);
            NativeMemory.Free(data);
        }
    }

    static (int Position, int Plays, ulong Digest) Play(ref World world, int attacks)
    {
        Step* steps = stackalloc Step[6];
        steps[0] = Step.Press(Attack);
        int length = Step.Mash(steps + 1, 5, Attack, 5, 8);
        Rule* checks = stackalloc Rule[]
        {
            new Rule { Id = 1, StepCount = 1, Fire = Fire.EachMatch, Outcome = Outcome.Move, Argument = 2 },
            new Rule { Id = 2, Slot = 1, FirstStep = 1, StepCount = length, Lookback = 9, Window = 3,
                Fire = Fire.Once, Consume = 1, Outcome = Outcome.Play, Argument = (int)Finisher }
        };
        Window finisher = new() { Id = 3, Activation = 1, Start = 9 };
        InputEvent input = new() { Generation = 1 };
        int x = 0, plays = 0;
        while (world.Tick < 12)
        {
            long tick = world.Tick;
            input.Value = Sample.Button(Attack, tick % 2 == 0);
            Frame frame = new()
            {
                Inputs = &input, InputCount = tick < attacks * 2 ? 1 : 0,
                Rules = checks, RuleCount = 2, Steps = steps, StepCount = 6,
                Windows = &finisher, WindowCount = tick >= 9 && tick < 11 ? 1 : 0
            };
            Status status = world.Advance(frame);
            if (status != Status.Ok) throw new InvalidOperationException(status.ToString());
            for (int i = 0; i < world.SignalCount; i++)
            {
                Signal signal = world.Signals[i];
                if (signal.Target != 99) throw new InvalidOperationException("Unexpected target");
                if (signal.Outcome == Outcome.Move) x += signal.Argument;
                else if (signal.Outcome == Outcome.Play && signal.Argument == Finisher && tick == 9) plays++;
                else throw new InvalidOperationException("Unexpected effect");
            }
        }
        return (x, plays, world.Digest());
    }
}
