using System;
using System.Runtime.InteropServices;
using System.Text;
using Inp;
using Xunit;

namespace Inp.Tests;

public unsafe class GroupTransactionTests
{
    const ulong Schema = 0x26F01DUL;
    readonly record struct Observation(string Trace, bool Fresh);

    static void Need(bool value, string what)
    {
        if (!value) throw new InvalidOperationException(what);
    }

    static InputEvent Input(Sample value)
        => new InputEvent { Seat = 0, Generation = 1, Value = value };
    static Sample Pulse(ushort action)
        => new Sample { Action = action, Phase = Phase.Pulse };

    static string Value(Sample s)
        => $"{s.Action}/{s.Phase}/{s.X}/{s.Y}/{s.Z}/{s.W}/{s.Contact}";

    static string History(ref World w)
    {
        StringBuilder b = new StringBuilder();
        int n = w.HistoryCount(0);
        b.Append(n);
        for (int i = 0; i < n; i++)
        {
            Need(w.TryHistory(0, i, out HistoryEvent e), "history read");
            b.Append($"|{e.Tick}/{e.Order}/{Value(e.Value)}/{Value(e.Previous)}/{e.HeldSince}/{e.Consumed}");
        }
        return b.ToString();
    }

    static string Signals(ref World w)
    {
        StringBuilder b = new StringBuilder();
        b.Append(w.SignalCount);
        for (int i = 0; i < w.SignalCount; i++)
        {
            Signal s = w.Signals[i];
            b.Append($"|{s.Tick}/{s.Route}/{s.Slot}/{s.Target}/{s.TargetGeneration}/{s.Seat}/{s.Generation}/{s.Id}/{s.Outcome}/{s.Argument}/{s.Order}/{s.Activation}/{Value(s.Value)}");
        }
        return b.ToString();
    }

    static string Observe(ref World w)
        => $"{w.Tick}:{w.Digest():X16}:{Signals(ref w)}:{History(ref w)}";

    static void Expect(ref World w, long at, uint id, int slot, uint activation,
        ushort action, Phase phase)
    {
        Need(w.SignalCount == 1, $"expected one signal {id}, observed {w.SignalCount}");
        Signal s = w.Signals[0];
        Need(s.Tick == at && w.Tick == at + 1 && s.Id == id && s.Route == 0 &&
            s.Slot == slot && s.Activation == activation && s.Seat == 0 &&
            s.Generation == 1 && s.Target == 55 && s.TargetGeneration == 8 &&
            s.Order == 0 && s.Value.Action == action && s.Value.Phase == phase,
            $"unexpected signal {Signals(ref w)}");
    }

    static void ReleaseHistory(ref World w, long at, bool consumed)
    {
        int hits = 0;
        for (int i = 0; i < w.HistoryCount(0); i++)
        {
            Need(w.TryHistory(0, i, out HistoryEvent e), "history read");
            if (e.Tick == at && e.Value.Action == 0 && e.Value.Phase == Phase.Up)
            {
                hits++;
                Need((e.Consumed != 0) == consumed, "release consumed state");
            }
        }
        Need(hits == 1, "release was removed or duplicated");
    }

    static Rule RuleFor(uint id, int slot, int group, int priority, uint window,
        int step, int lookback, bool consume = false)
        => new Rule {
            Route = 0, Slot = slot, Id = id, Group = group, Priority = priority,
            Window = window, Start = 0, End = 2, FirstStep = step, StepCount = 1,
            Lookback = lookback, Fire = Fire.EachMatch, Consume = consume ? (byte)1 : (byte)0
        };

    static Observation Run(string name, long start, bool reuse, bool reset, bool consume,
        bool reverseDefinitions, bool failedAttempt)
    {
        Config cfg = new Config {
            Seats = 1, Routes = 1, Actions = 3, History = 16, HistoryTicks = 8,
            Rules = 4, Signals = 1
        };
        long size = World.Bytes(cfg);
        void* storage = NativeMemory.AllocZeroed((nuint)size);
        void* image = null;
        void* afterFailure = null;
        try
        {
            Need(World.TryCreate(storage, size, cfg, start, out World w), "create");
            Need(w.Join(0, 1) && w.Bind(0, 0, 1, 55, 8), "join/bind");
            long bytes = w.SnapshotBytes;
            image = NativeMemory.AllocZeroed((nuint)bytes);
            afterFailure = NativeMemory.AllocZeroed((nuint)bytes);

            int newSlot = reuse ? 1 : 3;
            Rule* rules = stackalloc Rule[4];
            rules[0] = RuleFor(101, 0, 7, -2, 10, 0, 0);
            rules[1] = RuleFor(202, 1, 7, 0, 10, 1, 4, consume);
            rules[2] = RuleFor(404, 2, 0, 2, 10, 2, 0);
            rules[3] = RuleFor(303, newSlot, 9, 0, 20, 3, 5);
            if (reverseDefinitions)
                for (int i = 0; i < 2; i++)
                {
                    Rule tmp = rules[i]; rules[i] = rules[3-i]; rules[3-i] = tmp;
                }
            Step* steps = stackalloc Step[4] {
                Step.Pulse(1), Step.Release(0, 1), Step.Pulse(2), Step.Release(0, 1)
            };
            Window* windows = stackalloc Window[2] {
                new Window { Route = 0, Id = 10, Start = start + 2, Activation = 91 },
                new Window { Route = 0, Id = 20, Start = start + 4, Activation = 92 }
            };
            InputEvent* inputs = stackalloc InputEvent[2];
            Block* blocks = stackalloc Block[1] {
                new Block {
                    Kind = BlockKind.Reset, Route = 0, Slot = 1, Action = -1,
                    Start = start + 3, End = start + 4
                }
            };
            Frame frame = new Frame {
                Rules = rules, RuleCount = 4, Steps = steps, StepCount = 4,
                Windows = windows, Inputs = inputs, Blocks = blocks
            };
            StringBuilder trace = new StringBuilder();

            frame.WindowCount = 0; frame.InputCount = 1; frame.BlockCount = 0;
            inputs[0] = Input(Sample.Button(0, true));
            Need(w.Advance(frame) == Status.Ok && w.SignalCount == 0, "press");
            trace.AppendLine(Observe(ref w));
            inputs[0] = Input(Sample.Button(0, false));
            Need(w.Advance(frame) == Status.Ok && w.SignalCount == 0, "release");
            trace.AppendLine(Observe(ref w));
            ReleaseHistory(ref w, start + 1, false);

            frame.WindowCount = 1;
            Need(w.Capture(image, bytes, Schema), "capture before full");
            string before = Observe(ref w);
            if (failedAttempt)
            {
                inputs[0] = Input(Pulse(1)); inputs[1] = Input(Pulse(2));
                frame.InputCount = 2;
                Need(w.Advance(frame) == Status.SignalsFull, "expected ordinary signals capacity failure");
                Need(w.Tick == start + 2 && w.SignalCount == 0 && Observe(ref w) == before,
                    "failed evaluation committed state, tick, signals, or history");
                Need(w.Capture(afterFailure, bytes, Schema), "capture after full");
                Need(new ReadOnlySpan<byte>(image, checked((int)bytes)).SequenceEqual(
                    new ReadOnlySpan<byte>(afterFailure, checked((int)bytes))), "public snapshot changed on failure");
                Console.WriteLine($"{name} SignalsFull exact unchanged snapshot/tick/digest/history");
            }

            frame.InputCount = 0;
            Need(w.Advance(frame) == Status.Ok, "retry status");
            Expect(ref w, start + 2, 202, 1, 91, 0, Phase.Up);
            ReleaseHistory(ref w, start + 1, consume);
            trace.AppendLine(Observe(ref w));

            frame.InputCount = 1;
            frame.BlockCount = reset ? 1 : 0;
            inputs[0] = Input(Pulse(1));
            Need(w.Advance(frame) == Status.Ok, "real group loss");
            Expect(ref w, start + 3, 101, 0, 91, 1, Phase.Pulse);
            ReleaseHistory(ref w, start + 1, consume);
            trace.AppendLine(Observe(ref w));

            frame.WindowCount = 2; frame.InputCount = 0; frame.BlockCount = 0;
            Need(w.Capture(image, bytes, Schema), "capture before new activation");
            bool fresh = false;
            string final = string.Empty;
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass != 0) Need(w.Restore(image, bytes, Schema), "restore");
                Need(w.Advance(frame) == Status.Ok, "fresh activation status");
                bool emitted = w.SignalCount == 1;
                if (emitted) Expect(ref w, start + 4, 303, newSlot, 92, 0, Phase.Up);
                else Need(w.SignalCount == 0, "fresh activation emitted multiple signals");
                ReleaseHistory(ref w, start + 1, consume);
                string actual = Observe(ref w);
                if (pass == 0)
                {
                    final = actual;
                    fresh = emitted;
                }
                else Need(actual == final && emitted == fresh, "fresh activation capture/restore replay diverged");
            }
            trace.AppendLine(final);
            Need(w.Advance(frame) == Status.Ok && w.SignalCount == 0, "same activation duplicate");
            trace.AppendLine(Observe(ref w));
            Console.WriteLine($"{name} failAttempt={failedAttempt} fresh={fresh} digest={w.Digest():X16}");
            return new Observation(trace.ToString(), fresh);
        }
        finally
        {
            if (afterFailure != null) NativeMemory.Free(afterFailure);
            if (image != null) NativeMemory.Free(image);
            NativeMemory.Free(storage);
        }
    }

    [Theory]
    [InlineData("reuse-low", 0L, true, false, false, false, true)]
    [InlineData("separate-slot", 0L, false, false, false, true, true)]
    [InlineData("reuse-high-reverse", long.MaxValue - 8, true, false, false, true, true)]
    [InlineData("reset-reuse", long.MaxValue - 8, true, true, false, true, false)]
    [InlineData("consumed-reuse", 0L, true, false, true, false, false)]
    public void SignalsFullAfterGroupLossDoesNotCommitDiscardedPrefix(string name, long start,
        bool reuse, bool reset, bool consume, bool reverseDefinitions, bool expectedFresh)
    {
        Observation clean = Run(name, start, reuse, reset, consume, reverseDefinitions, false);
        Observation retried = Run(name, start, reuse, reset, consume, reverseDefinitions, true);
        Assert.Equal(clean, retried);
        Assert.Equal(expectedFresh, retried.Fresh);
    }
}
