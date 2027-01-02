using System;
using System.Runtime.InteropServices;
using Inp;
using Xunit;

namespace Inp.Tests;

public unsafe sealed class GroupNetworkCorrectionTests
{
    const ulong Session = 123, WireSchema = 456, LocalSchema = 789;

    static Sample Button(bool held)
    {
        Sample value = Sample.Button(0, held);
        value.Contact = 17;
        return value;
    }

    static Sample Pulse(ushort action, uint contact) =>
        new Sample { Action = action, Phase = Phase.Pulse, Contact = contact };

    static Rule Check(uint id, int slot, int group, int priority, uint window, int step,
        int count, int lookback, bool consume) => new Rule
    {
        Route = 0, Slot = slot, Id = id, Group = group, Priority = priority,
        Window = window, Start = 0, End = 1, FirstStep = step, StepCount = count,
        Lookback = lookback, Fire = Fire.EachMatch, Consume = consume ? (byte)1 : (byte)0
    };

    static void Send(ref NetTape tape, long tick, uint revision, Sample* values, int count)
    {
        var header = new NetHeader
        {
            Session = Session, Schema = WireSchema, Seat = 0, Generation = 1, Tick = tick, Revision = revision
        };
        byte* packet = stackalloc byte[NetCodec.HeaderBytes + 4 * NetCodec.SampleBytes];
        Assert.Equal(NetResult.Ok, NetCodec.Write(header, values, count, packet,
            NetCodec.HeaderBytes + 4 * NetCodec.SampleBytes, out int length));
        Assert.Equal(NetCodec.Bytes(count), length);
        Assert.Equal(NetResult.Ok, tape.Receive(packet, length, 0, 1));
    }

    static void Describe(ref NetTape tape, long tick, uint revision, int count)
    {
        Assert.Equal(NetResult.Ok, tape.Describe(tick, 0, out NetHeader header, out int actual));
        Assert.Equal(count, actual);
        Assert.Equal(revision, header.Revision);
        Assert.Equal(tick, header.Tick);
        Assert.Equal((ushort)0, header.Seat);
        Assert.Equal(1u, header.Generation);
        Assert.Equal(Session, header.Session);
        Assert.Equal(WireSchema, header.Schema);
    }

    static byte[] Bytes(void* data, long size) => new ReadOnlySpan<byte>(data, checked((int)size)).ToArray();

    static byte[] Image(ref World world)
    {
        long size = world.SnapshotBytes;
        void* data = NativeMemory.AllocZeroed((nuint)size);
        try
        {
            Assert.True(world.Capture(data, size, LocalSchema));
            return Bytes(data, size);
        }
        finally { NativeMemory.Free(data); }
    }

    static void Same(byte[] expected, byte[] actual) =>
        Assert.True(expected.AsSpan().SequenceEqual(actual));

    static void ReleaseHistory(ref World w, long at, bool consumed)
    {
        int n = 0;
        for (int i = 0; i < w.HistoryCount(0); i++)
        {
            Assert.True(w.TryHistory(0, i, out HistoryEvent value));
            if (value.Tick != at || value.Value.Action != 0 || value.Value.Phase != Phase.Up) continue;
            Assert.Equal(17u, value.Value.Contact);
            Assert.Equal(at - 1, value.HeldSince);
            Assert.Equal(consumed ? (byte)1 : (byte)0, value.Consumed);
            n++;
        }
        Assert.Equal(1, n);
    }

    static bool CheckSignal(ref World w, long at, uint id, int slot, uint activation, Sample value)
    {
        Assert.Equal(at + 1, w.Tick);
        if (w.SignalCount == 0) return false;
        Assert.Equal(1, w.SignalCount);
        Signal s = w.Signals[0];
        Assert.Equal(at, s.Tick);
        Assert.Equal(0, s.Route);
        Assert.Equal(slot, s.Slot);
        Assert.Equal(id, s.Id);
        Assert.Equal(activation, s.Activation);
        Assert.Equal(42u, s.Target);
        Assert.Equal(7u, s.TargetGeneration);
        Assert.Equal((ushort)0, s.Seat);
        Assert.Equal(1u, s.Generation);
        Assert.Equal(0u, s.Order);
        Assert.Equal(Outcome.Action, s.Outcome);
        Assert.Equal(0, s.Argument);
        Assert.Equal(value, s.Value);
        return true;
    }

    static void Advance(ref World w, ref NetTape tape, Frame frame, Status expected, int gaps)
    {
        long at = w.Tick;
        InputEvent* scratch = stackalloc InputEvent[4];
        Assert.Equal(NetResult.Ok, w.AdvanceNetwork(ref tape, frame, scratch, 4, out Status status, out int missing));
        Assert.Equal(expected, status);
        Assert.Equal(gaps, missing);
        Assert.Equal(at + (expected == Status.Ok ? 1 : 0), w.Tick);
        Assert.Equal(w.Tick, tape.Head);
        Assert.Equal(long.MaxValue, tape.DirtyFrom);
        if (expected != Status.Ok) Assert.Equal(0, w.SignalCount);
    }

    static void Rewind(ref World w, ref NetTape tape, ref Checkpoints ring, long start,
        void* tapeStorage, long tapeSize, void* ringStorage, long ringSize)
    {
        long head = start + 4;
        long dirty = start + 2;
        Assert.Equal(head, w.Tick);
        Assert.Equal(head, tape.Head);
        Assert.Equal(dirty, tape.DirtyFrom);
        Assert.True(ring.Contains(dirty + 1));
        Assert.True(ring.Contains(head));
        byte[] image = Image(ref w);
        byte[] tapeBytes = Bytes(tapeStorage, tapeSize);
        byte[] ringBytes = Bytes(ringStorage, ringSize);
        InputEvent* scratch = stackalloc InputEvent[4];
        Assert.Equal(NetResult.RewindRequired, w.AdvanceNetwork(ref tape, default, scratch, 4, out _, out _));
        Assert.Equal(0, w.SignalCount);
        Assert.False(ring.Rewind(ref w, ref tape, dirty + 1, out long rejectedHead));
        Assert.Equal(head, rejectedHead);
        Same(image, Image(ref w));
        Same(tapeBytes, Bytes(tapeStorage, tapeSize));
        Same(ringBytes, Bytes(ringStorage, ringSize));
        Assert.True(ring.CanRestore(w, dirty));
        Assert.True(tape.CanRewind(dirty));
        Assert.True(ring.Rewind(ref w, ref tape, dirty, out long previousHead));
        Assert.Equal(head, previousHead);
        Assert.Equal(dirty, w.Tick);
        Assert.Equal(dirty, tape.Head);
        Assert.Equal(long.MaxValue, tape.DirtyFrom);
        Assert.Equal(0, w.SignalCount);
        Assert.True(ring.Contains(dirty));
        Assert.False(ring.Contains(dirty + 1));
        Assert.False(ring.Contains(head));
        ReleaseHistory(ref w, start + 1, false);
    }

    static void CompareOnTime(Config config, long start, int newSlot, Frame prior, Frame fresh,
        Sample down, Sample up, Sample* corrected, bool consumed, bool actualCorrected, byte[] image, ulong digest)
    {
        long worldSize = World.Bytes(config);
        long tapeSize = NetTape.Bytes(1, 8, 4);
        void* worldStorage = NativeMemory.AllocZeroed((nuint)worldSize);
        void* tapeStorage = NativeMemory.AllocZeroed((nuint)tapeSize);
        try
        {
            Assert.True(World.TryCreate(worldStorage, worldSize, config, start, out World w));
            Assert.True(w.Join(0, 1));
            Assert.True(w.Bind(0, 0, 1, 42, 7));
            Assert.True(NetTape.TryCreate(tapeStorage, tapeSize, 1, 8, 4, Session, WireSchema, start, out NetTape tape, 3));
            Send(ref tape, start, 0, &down, 1);
            Send(ref tape, start + 1, 0, &up, 1);
            Send(ref tape, start + 2, 1, corrected, 2);
            Send(ref tape, start + 3, 0, null, 0);
            Advance(ref w, ref tape, default, Status.Ok, 0);
            Assert.Equal(0, w.SignalCount);
            Advance(ref w, ref tape, default, Status.Ok, 0);
            Assert.Equal(0, w.SignalCount);
            Advance(ref w, ref tape, prior, Status.Ok, 0);
            Assert.True(CheckSignal(ref w, start + 2, 101, 0, 91, corrected[0]));
            ReleaseHistory(ref w, start + 1, consumed);
            Advance(ref w, ref tape, fresh, Status.Ok, 0);
            Assert.Equal(actualCorrected, CheckSignal(ref w, start + 3, 303, newSlot, 92, up));
            ReleaseHistory(ref w, start + 1, consumed);
            Assert.Equal(digest, w.Digest());
            Same(image, Image(ref w));
        }
        finally
        {
            NativeMemory.Free(tapeStorage);
            NativeMemory.Free(worldStorage);
        }
    }

    [Theory]
    [InlineData("reuse-missing", 0L, true, true, false, false, false)]
    [InlineData("reuse-revision-consumed-prediction", long.MaxValue - 8, true, false, true, false, false)]
    [InlineData("separate-revision", long.MaxValue - 8, false, false, false, false, false)]
    [InlineData("reuse-reset", 0L, true, false, false, true, false)]
    [InlineData("reuse-consumed-by-authority", 0L, true, true, false, false, true)]
    public void LatePacketCorrectionReplaysGroupOwnershipWithoutLeakingTheDiscard(
        string name, long start, bool reuse, bool missingPrediction, bool predictedConsume,
        bool resetNew, bool authoritativeConsume)
    {
        Config config = new() { Seats = 1, Routes = 1, Actions = 3, Rules = 3,
            History = 16, HistoryTicks = 8, Signals = 1 };
        long worldSize = World.Bytes(config);
        long tapeSize = NetTape.Bytes(1, 8, 4);
        void* worldStorage = NativeMemory.AllocZeroed((nuint)worldSize);
        void* tapeStorage = NativeMemory.AllocZeroed((nuint)tapeSize);
        void* ringStorage = null;
        try
        {
            Assert.True(World.TryCreate(worldStorage, worldSize, config, start, out World w));
            Assert.True(w.Join(0, 1));
            Assert.True(w.Bind(0, 0, 1, 42, 7));
            Assert.True(NetTape.TryCreate(tapeStorage, tapeSize, 1, 8, 4, Session, WireSchema, start, out NetTape tape, 3));
            long ringSize = Checkpoints.Bytes(w, 8);
            ringStorage = NativeMemory.AllocZeroed((nuint)ringSize);
            Assert.True(Checkpoints.TryCreate(w, 8, ringStorage, ringSize, LocalSchema, out Checkpoints ring));
            Assert.True(ring.Save(w));

            int newSlot = reuse ? 1 : 2;
            Rule* old = stackalloc Rule[3] {
                Check(101, 0, 7, -2, 10, authoritativeConsume ? 0 : 1,
                    authoritativeConsume ? 2 : 1, authoritativeConsume ? 2 : 0, authoritativeConsume),
                Check(202, 1, 7, 0, 10, 2, 1, 4, predictedConsume),
                Check(404, 2, 0, 2, 10, 3, 1, 0, false)
            };
            Rule* combined = stackalloc Rule[3] { old[0], old[1], Check(303, newSlot, 9, 0, 20, 2, 1, 5, false) };
            Step* steps = stackalloc Step[4] { Step.Release(0, 1), Step.Pulse(1), Step.Release(0, 1), Step.Pulse(2) };
            Window* windows = stackalloc Window[2] {
                new Window { Route = 0, Id = 10, Start = start + 2, Activation = 91 },
                new Window { Route = 0, Id = 20, Start = start + 3, Activation = 92 }
            };
            Block reset = new Block { Route = 0, Slot = newSlot, Action = -1,
                Kind = BlockKind.Reset, Start = start + 3, End = start + 4 };
            Frame prior = new Frame { Rules = old, RuleCount = 2, Steps = steps, StepCount = 4,
                Windows = windows, WindowCount = 1 };
            Frame overfill = prior;
            overfill.RuleCount = 3;
            Frame fresh = new Frame { Rules = combined, RuleCount = 3, Steps = steps, StepCount = 4,
                Windows = windows, WindowCount = 2, Blocks = resetNew ? &reset : null, BlockCount = resetNew ? 1 : 0 };
            Sample down = Button(true), up = Button(false);
            Sample* corrected = stackalloc Sample[2] { Pulse(1, 31), Pulse(2, 32) };
            Send(ref tape, start, 0, &down, 1);
            Send(ref tape, start + 1, 0, &up, 1);
            if (!missingPrediction) Send(ref tape, start + 2, 0, null, 0);
            Send(ref tape, start + 3, 0, null, 0);
            Advance(ref w, ref tape, default, Status.Ok, 0);
            Assert.Equal(0, w.SignalCount);
            Assert.True(ring.Save(w));
            Advance(ref w, ref tape, default, Status.Ok, 0);
            Assert.Equal(0, w.SignalCount);
            Assert.True(ring.Save(w));
            ReleaseHistory(ref w, start + 1, false);

            Advance(ref w, ref tape, prior, Status.Ok, missingPrediction ? 1 : 0);
            Assert.True(CheckSignal(ref w, start + 2, 202, 1, 91, up));
            ReleaseHistory(ref w, start + 1, predictedConsume);
            Assert.True(ring.Save(w));
            Advance(ref w, ref tape, fresh, Status.Ok, 0);
            bool predictedFresh = !resetNew && !predictedConsume;
            Assert.Equal(predictedFresh, CheckSignal(ref w, start + 3, 303, newSlot, 92, up));
            Assert.True(ring.Save(w));
            byte[] predicted = Image(ref w);
            ulong predictedDigest = w.Digest();

            Send(ref tape, start + 2, 1, corrected, 2);
            Describe(ref tape, start + 2, 1, 2);
            Rewind(ref w, ref tape, ref ring, start, tapeStorage, tapeSize, ringStorage, ringSize);
            byte[] before = Image(ref w);
            byte[] tapeBefore = Bytes(tapeStorage, tapeSize);
            byte[] ringBefore = Bytes(ringStorage, ringSize);
            ulong beforeDigest = w.Digest();
            Advance(ref w, ref tape, overfill, Status.SignalsFull, 0);
            Assert.Equal(beforeDigest, w.Digest());
            Same(before, Image(ref w));
            Same(tapeBefore, Bytes(tapeStorage, tapeSize));
            Same(ringBefore, Bytes(ringStorage, ringSize));
            Describe(ref tape, start + 2, 1, 2);
            ReleaseHistory(ref w, start + 1, false);

            Advance(ref w, ref tape, prior, Status.Ok, 0);
            Assert.True(CheckSignal(ref w, start + 2, 101, 0, 91, corrected[0]));
            ReleaseHistory(ref w, start + 1, authoritativeConsume);
            Assert.True(ring.Save(w));
            Advance(ref w, ref tape, fresh, Status.Ok, 0);
            bool actualCorrected = CheckSignal(ref w, start + 3, 303, newSlot, 92, up);
            bool expectedCorrected = !resetNew && !authoritativeConsume;
            ReleaseHistory(ref w, start + 1, authoritativeConsume);
            Assert.True(ring.Save(w));
            CompareOnTime(config, start, newSlot, prior, fresh, down, up, corrected, authoritativeConsume,
                actualCorrected, Image(ref w), w.Digest());

            Send(ref tape, start + 2, 2, null, 0);
            Describe(ref tape, start + 2, 2, 0);
            Rewind(ref w, ref tape, ref ring, start, tapeStorage, tapeSize, ringStorage, ringSize);
            Advance(ref w, ref tape, prior, Status.Ok, 0);
            Assert.True(CheckSignal(ref w, start + 2, 202, 1, 91, up));
            ReleaseHistory(ref w, start + 1, predictedConsume);
            Assert.True(ring.Save(w));
            Advance(ref w, ref tape, fresh, Status.Ok, 0);
            Assert.Equal(predictedFresh, CheckSignal(ref w, start + 3, 303, newSlot, 92, up));
            Assert.True(ring.Save(w));
            Assert.Equal(predictedDigest, w.Digest());
            Same(predicted, Image(ref w));
            ReleaseHistory(ref w, start + 1, predictedConsume);
            Describe(ref tape, start + 2, 2, 0);

            Assert.True(actualCorrected == expectedCorrected,
                $"{name}: corrected unrelated activation expected release={expectedCorrected}, observed={actualCorrected}; both network rewinds, abort, on-time comparison and original world replay passed");
        }
        finally
        {
            if (ringStorage != null) NativeMemory.Free(ringStorage);
            NativeMemory.Free(tapeStorage);
            NativeMemory.Free(worldStorage);
        }
    }
}
