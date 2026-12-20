using System.Runtime.InteropServices;
using Xunit;

namespace Inp.Tests;

public unsafe class NetTests
{
    sealed class Storage : IDisposable
    {
        readonly void* memory;
        public NetTape Tape;

        public Storage(int seats = 2, int ticks = 8, int limit = 4, long start = 0, int actions = 32)
        {
            long bytes = NetTape.Bytes(seats, ticks, limit);
            memory = NativeMemory.Alloc((nuint)bytes);
            NativeMemory.Fill(memory, (nuint)bytes, 0xa5);
            Assert.True(NetTape.TryCreate(memory, bytes, seats, ticks, limit, 17, 35, start, out Tape, actions));
        }

        public void Dispose() => NativeMemory.Free(memory);
    }

    static NetHeader Header(long tick, ushort seat = 0, uint revision = 0, uint generation = 1)
    {
        return new NetHeader
        {
            Session = 17, Schema = 35, Tick = tick, Seat = seat, Revision = revision, Generation = generation
        };
    }

    [Fact]
    public void WireFormatHasAStableLittleEndianLayoutEvenAtAnUnalignedAddress()
    {
        var header = new NetHeader
        {
            Session = 0x8877665544332211, Schema = 0xFFEEDDCCBBAA9988,
            Tick = 0x0123456789abcdef, Seat = 255, Generation = 0x11223344, Revision = uint.MaxValue
        };
        var sample = new Sample
        {
            Action = 0xffff, Phase = Phase.Delta, Contact = 0xaabbccdd, X = int.MinValue, Y = -1, Z = int.MaxValue, W = 4
        };
        byte* storage = stackalloc byte[70];
        byte* packet = storage + 1;
        Assert.Equal(NetResult.Ok, NetCodec.Write(header, &sample, 1, packet, 68, out int length));
        Assert.Equal(68, length);
        var expected = Convert.FromHexString(
            "494E50460100000011223344556677888899AABBCCDDEEFFEFCDAB896745230144332211FFFFFFFFFF000100"
            + "FFFF0300DDCCBBAA00000080FFFFFFFFFFFFFF7F04000000");
        Assert.True(new ReadOnlySpan<byte>(packet, length).SequenceEqual(expected));
        Sample decoded;
        Assert.Equal(NetResult.Ok, NetCodec.Read(packet, length, &decoded, 1, out var info, out int count));
        Assert.Equal(header, info);
        Assert.Equal(1, count);
        Assert.Equal(sample, decoded);
        for (int cut = 0; cut < length; cut++)
            Assert.Equal(NetResult.InvalidPacket, NetCodec.Inspect(packet, cut, out _, out _));
        Assert.Equal(NetResult.InvalidPacket, NetCodec.Inspect(packet, length + 1, out _, out _));
    }

    [Fact]
    public void RejectsMalformedAndUnauthorizedPacketsBeforeMutatingTheTape()
    {
        using var storage = new Storage(limit: 2);
        var tape = storage.Tape;
        var values = stackalloc Sample[] { Sample.Button(0, true), Sample.Axis(1, 5) };
        byte* packet = stackalloc byte[128];
        NetHeader header = Header(1);
        Assert.Equal(NetResult.Ok, NetCodec.Write(header, values, 2, packet, 128, out int length));
        Assert.Equal(NetResult.UnauthorizedSeat, tape.Receive(packet, length, 1, 1));
        Assert.Equal(NetResult.WrongGeneration, tape.Receive(packet, length, 0, 2));
        packet[4]++;
        Assert.Equal(NetResult.UnsupportedVersion, tape.Receive(packet, length, 0, 1));
        packet[4]--;
        packet[8]++;
        Assert.Equal(NetResult.WrongSession, tape.Receive(packet, length, 0, 1));
        packet[8]--;
        packet[16]++;
        Assert.Equal(NetResult.WrongSchema, tape.Receive(packet, length, 0, 1));
        packet[16]--;
        packet[68] = 32;
        Assert.Equal(NetResult.InvalidSample, tape.Receive(packet, length, 0, 1));
        packet[68] = 1;
        packet[70] = 6;
        Assert.Equal(NetResult.InvalidSample, tape.Receive(packet, length, 0, 1));
        packet[70] = (byte)Phase.Value;
        packet[71] = 1;
        Assert.Equal(NetResult.InvalidSample, tape.Receive(packet, length, 0, 1));
        packet[71] = 0;
        Assert.Equal(NetResult.Missing, tape.Describe(1, 0, out _, out _));
        Assert.Equal(NetResult.Ok, tape.Receive(packet, length, 0, 1));
        Assert.Equal(NetResult.Duplicate, tape.Receive(packet, length, 0, 1));
        Assert.Equal(NetResult.TooManySamples, tape.Submit(Header(1, revision: 1), values, 3));
        Assert.Equal(NetResult.Ok, tape.Describe(1, 0, out var accepted, out int count));
        Assert.Equal(header, accepted);
        Assert.Equal(2, count);
    }

    [Fact]
    public void All1024SeatsKeepSameTickTransitionsInOrderRegardlessOfArrivalOrder()
    {
        using var storage = new Storage(seats: 1024, ticks: 2);
        var tape = storage.Tape;
        var ordered = stackalloc Sample[]
        {
            Sample.Button(2, true), Sample.Button(2, false), Sample.Button(2, true), Sample.Button(3, true)
        };
        byte* packet = stackalloc byte[NetCodec.HeaderBytes + 4 * NetCodec.SampleBytes];
        for (int seat = 1023; seat >= 0; seat--)
        {
            var header = Header(0, (ushort)seat, generation: (uint)seat + 1);
            Assert.Equal(NetResult.Ok, NetCodec.Write(header, ordered, 4, packet, NetCodec.Bytes(4), out int length));
            Assert.Equal(NetResult.Ok, tape.Receive(packet, length, header.Seat, header.Generation));
        }
        Assert.Equal(NetResult.InvalidArgument, tape.Submit(Header(0, 1024), ordered, 4));
        Assert.Equal(NetResult.InvalidArgument, NetCodec.Write(Header(0, 1024), ordered, 4, packet, NetCodec.Bytes(4), out _));
        packet[41] = 4;
        Assert.Equal(NetResult.InvalidPacket, tape.Receive(packet, NetCodec.Bytes(4), 1024, 1));
        InputEvent* events = stackalloc InputEvent[4096];
        events[0].Generation = 10000;
        Assert.Equal(NetResult.BufferTooSmall, tape.Read(0, events, 4095, out int needed, out _));
        Assert.Equal(4096, needed);
        Assert.Equal(10000u, events[0].Generation);
        Assert.Equal(0, tape.Head);
        Assert.Equal(NetResult.Ok, tape.Read(0, events, 4096, out int total, out int missing));
        Assert.Equal(4096, total);
        Assert.Equal(0, missing);
        for (int i = 0; i < total; i++)
        {
            Assert.Equal((ushort)(i / 4), events[i].Seat);
            Assert.Equal((uint)(i / 4 + 1), events[i].Generation);
            Assert.Equal(ordered[i % 4], events[i].Value);
        }
        using var replay = new Storage(seats: 1024, ticks: 2);
        byte[] record = new byte[NetTape.RecordHeaderBytes + 1024 * (4 + NetCodec.Bytes(4))];
        fixed (byte* data = record)
        {
            Assert.Equal(NetResult.Ok, tape.SaveTick(0, data, record.Length, out int written));
            Assert.Equal(record.Length, written);
            Assert.Equal(NetResult.Ok, replay.Tape.LoadTick(data, written));
        }
        Assert.Equal(1UL, replay.Tape.Receipts(1023, 1024, 0));
        Assert.Equal(NetResult.Ok, tape.Read(1, null, 0, out total, out missing));
        Assert.Equal(0, total);
        Assert.Equal(1024, missing);
    }

    [Fact]
    public void CorrectionsReplaceWholeFramesAndRewindStartsAtOrBeforeTheEarliestDifference()
    {
        using var storage = new Storage();
        var tape = storage.Tape;
        var down = Sample.Button(3, true);
        var up = Sample.Button(3, false);
        var pulse = new Sample { Action = 4, Phase = Phase.Pulse };
        Assert.Equal(NetResult.Ok, tape.Submit(Header(2), &down, 1));
        Assert.Equal(NetResult.Ok, tape.Submit(Header(0), &pulse, 1));
        InputEvent ev;
        for (int i = 0; i < 4; i++)
            Assert.Equal(NetResult.Ok, tape.Read(i, &ev, 1, out _, out _));
        Assert.Equal(NetResult.Ok, tape.Submit(Header(3), null, 0));
        Assert.Equal(NetResult.Ok, tape.Submit(Header(2, revision: 2), &down, 1));
        Assert.Equal(long.MaxValue, tape.DirtyFrom);
        Assert.Equal(NetResult.Conflict, tape.Submit(Header(2, revision: 2), &up, 1));
        Assert.Equal(NetResult.StaleRevision, tape.Submit(Header(2, revision: 1), &up, 1));
        Assert.Equal(NetResult.Ok, tape.Submit(Header(2, revision: 3), &up, 1));
        Assert.Equal(2, tape.DirtyFrom);
        Assert.Equal(NetResult.Ok, tape.Submit(Header(1), &down, 1));
        Assert.Equal(1, tape.DirtyFrom);
        Assert.Equal(NetResult.RewindRequired, tape.Read(4, &ev, 1, out _, out _));
        Assert.Equal(NetResult.RewindRequired, tape.DiscardBefore(2));
        Assert.Equal(NetResult.RewindRequired, tape.Rewind(2));
        Assert.Equal(4, tape.Head);
        Assert.True(tape.CanRewind(0));
        Assert.Equal(NetResult.Ok, tape.Rewind(0));
        foreach (Sample expected in new[] { pulse, down, up })
        {
            Assert.Equal(NetResult.Ok, tape.Read(tape.Head, &ev, 1, out int count, out _));
            Assert.Equal(1, count);
            Assert.Equal(expected, ev.Value);
        }
        Assert.Equal(NetResult.Ok, tape.Read(3, null, 0, out int empty, out int gaps));
        Assert.Equal(0, empty);
        Assert.Equal(1, gaps);
        Assert.Equal(15UL, tape.Receipts(0, 1, 3));
        Assert.Equal(NetResult.Ok, tape.Submit(Header(0, revision: 1), null, 0));
        Assert.Equal(0, tape.DirtyFrom);
    }

    [Fact]
    public void InvalidationAndWindowWrapCannotResurrectAnOldController()
    {
        using var storage = new Storage(ticks: 3, start: 800);
        var tape = storage.Tape;
        Sample sample = Sample.Button(2, true);
        for (long tick = 800; tick < 803; tick++)
            Assert.Equal(NetResult.Ok, tape.Submit(Header(tick), &sample, 1));
        Assert.Equal(NetResult.TooFarAhead, tape.Submit(Header(803), &sample, 1));
        Assert.Equal(NetResult.WrongGeneration, tape.Submit(Header(801, generation: 2), &sample, 1));
        Assert.Equal(NetResult.Ok, tape.Invalidate(0, 1, 801));
        Assert.Equal(4UL, tape.Receipts(0, 1, 802));
        Assert.Equal(NetResult.Ok, tape.Submit(Header(801, generation: 2), &sample, 1));
        InputEvent ev;
        for (long tick = 800; tick < 803; tick++)
            Assert.Equal(NetResult.Ok, tape.Read(tick, &ev, 1, out _, out _));
        Assert.Equal(NetResult.HistoryFull, tape.Read(803, &ev, 1, out _, out _));
        Assert.Equal(NetResult.Ok, tape.DiscardBefore(801));
        Assert.Equal(NetResult.TooOld, tape.Submit(Header(800), &sample, 1));
        Assert.Equal(NetResult.TooOld, tape.Rewind(800));
        Assert.Equal(NetResult.Ok, tape.Read(803, null, 0, out int count, out _));
        Assert.Equal(0, count);
        Assert.Equal(NetResult.Ok, tape.Invalidate(0, 2, 801));
        Assert.Equal(801, tape.DirtyFrom);
        Assert.Equal(0UL, tape.Receipts(0, 2, 803));
    }

    [Fact]
    public void TickRecordsPreserveEmptyAndMissingSeatsAndRejectAPartialLoad()
    {
        using var source = new Storage(seats: 3);
        using var destination = new Storage(seats: 3);
        var tape = source.Tape;
        var replay = destination.Tape;
        var sample = Sample.Axis(1, -5, 9);
        Assert.Equal(NetResult.Ok, tape.Submit(Header(0), null, 0));
        Assert.Equal(NetResult.Ok, tape.Submit(Header(0, 2, 4, 9), &sample, 1));
        InputEvent ev;
        Assert.Equal(NetResult.Ok, tape.Read(0, &ev, 1, out _, out _));
        Assert.Equal(NetResult.BufferTooSmall, tape.SaveTick(0, null, 0, out int required));
        byte* record = stackalloc byte[required];
        Assert.Equal(NetResult.Ok, tape.SaveTick(0, record, required, out int size));
        Assert.Equal(required, size);
        Assert.Equal(NetResult.InvalidPacket, replay.LoadTick(record, size - 1));
        record[size - NetCodec.SampleBytes + 2] = 255;
        Assert.Equal(NetResult.InvalidSample, replay.LoadTick(record, size));
        Assert.Equal(0UL, replay.Receipts(0, 1, 0));
        record[size - NetCodec.SampleBytes + 2] = (byte)Phase.Value;
        Assert.Equal(NetResult.Ok, replay.LoadTick(record, size));
        Assert.Equal(NetResult.Ok, replay.LoadTick(record, size));
        Assert.Equal(1UL, replay.Receipts(0, 1, 0));
        Assert.Equal(0UL, replay.Receipts(1, 1, 0));
        Assert.Equal(NetResult.Ok, replay.Read(0, &ev, 1, out int count, out int missing));
        Assert.Equal(1, count);
        Assert.Equal(1, missing);
        Assert.Equal(2, ev.Seat);
        Assert.Equal(9u, ev.Generation);
        Assert.Equal(sample, ev.Value);
        byte* replayed = stackalloc byte[size];
        Assert.Equal(NetResult.Ok, replay.SaveTick(0, replayed, size, out _));
        Assert.True(new ReadOnlySpan<byte>(record, size).SequenceEqual(new ReadOnlySpan<byte>(replayed, size)));
    }

    [Fact]
    public void PredictionCarriesHeldAndAxisStateButNeverReplaysAnImpulse()
    {
        using var storage = new Storage(seats: 1, actions: 4);
        var tape = storage.Tape;
        var limits = new Config
        {
            Seats = 1, Actions = 4, Routes = 1, History = 8, HistoryTicks = 5, Rules = 1, Signals = 1
        };
        long bytes = World.Bytes(limits);
        byte* memory = stackalloc byte[(int)bytes];
        Assert.True(World.TryCreate(memory, bytes, limits, 0, out var world));
        Assert.True(world.Join(0, 1));
        Assert.True(world.Bind(0, 0, 1, 10, 1));
        var batch = stackalloc Sample[]
        {
            Sample.Button(0, true), Sample.Axis(1, 700),
            new Sample { Action = 2, Phase = Phase.Pulse },
            new Sample { Action = 3, Phase = Phase.Delta, X = 80 }
        };
        InputEvent* scratch = stackalloc InputEvent[4];
        Assert.Equal(NetResult.Ok, tape.Submit(Header(0), batch, 4));
        for (int tick = 0; tick < 3; tick++)
        {
            Assert.Equal(NetResult.Ok, world.AdvanceNetwork(ref tape, default, scratch, 4, out var status, out int missing));
            Assert.Equal(Status.Ok, status);
            Assert.Equal(tick == 0 ? 0 : 1, missing);
            Assert.True(world.TryRead(0, 0, out var held));
            Assert.Equal(1, held.Held);
            Assert.True(world.TryRead(0, 1, out var axis));
            Assert.Equal(700, axis.Value.X);
            Assert.True(world.TryRead(0, 3, out var motion));
            Assert.Equal(tick == 0 ? 80 : 0, motion.Value.X);
            Assert.Equal(4, world.HistoryCount(0));
        }
    }

    [Fact]
    public void HundredsOfHistoryWrapsAndOutOfOrderRevisionsConvergeToTheOnTimeStream()
    {
        using var storage = new Storage(seats: 1, ticks: 8);
        var tape = storage.Tape;
        var random = new Random(619);
        var arrival = Enumerable.Range(0, 8).ToArray();
        var packets = new Sample[8];
        InputEvent output;
        for (long start = 0; start < 2048; start += 8)
        {
            random.Shuffle(arrival);
            for (int n = 0; n < 8; n++)
            {
                packets[n] = Sample.Axis(1, random.Next(), random.Next(), (int)start, n);
                Assert.Equal(NetResult.Ok, tape.Read(start + n, null, 0, out _, out _));
            }
            foreach (int n in arrival)
            {
                Sample correct = packets[n];
                Sample stale = Sample.Button(0, true);
                if ((n & 1) == 0)
                    Assert.Equal(NetResult.Ok, tape.Submit(Header(start + n), &stale, 1));
                Assert.Equal(NetResult.Ok, tape.Submit(Header(start + n, revision: 1), &correct, 1));
                Assert.Equal(NetResult.StaleRevision, tape.Submit(Header(start + n), &stale, 1));
                Assert.Equal(NetResult.Duplicate, tape.Submit(Header(start + n, revision: 1), &correct, 1));
            }
            Assert.Equal(start, tape.DirtyFrom);
            Assert.Equal(NetResult.Ok, tape.Rewind(start));
            for (int n = 0; n < 8; n++)
            {
                Assert.Equal(NetResult.Ok, tape.Read(start + n, &output, 1, out int count, out int missing));
                Assert.Equal(1, count);
                Assert.Equal(0, missing);
                Assert.Equal(packets[n], output.Value);
            }
            Assert.Equal(NetResult.Ok, tape.DiscardBefore(start + 8));
        }
    }

    [Fact]
    public void LivePacketAndReplayPathsAllocateZeroWarmManagedBytes()
    {
        using var storage = new Storage(seats: 1, ticks: 4);
        using var playback = new Storage(seats: 1, ticks: 4);
        var tape = storage.Tape;
        var replay = playback.Tape;
        byte* packet = stackalloc byte[128];
        byte* record = stackalloc byte[256];
        for (int i = 0; i < 100; i++) RoundTrip(tape, replay, packet, record);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) RoundTrip(tape, replay, packet, record);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, bytes);
    }

    static void RoundTrip(NetTape tape, NetTape replay, byte* packet, byte* record)
    {
        long tick = tape.Head;
        var sample = Sample.Axis(2, (int)tick);
        InputEvent ev;
        if (NetCodec.Write(Header(tick), &sample, 1, packet, 128, out int size) != NetResult.Ok
            || tape.Receive(packet, size, 0, 1) != NetResult.Ok
            || tape.Read(tick, &ev, 1, out _, out _) != NetResult.Ok
            || tape.SaveTick(tick, record, 256, out int length) != NetResult.Ok
            || replay.LoadTick(record, length) != NetResult.Ok
            || replay.Read(tick, &ev, 1, out _, out _) != NetResult.Ok
            || ev.Value.X != tick
            || tape.DiscardBefore(tick + 1) != NetResult.Ok
            || replay.DiscardBefore(tick + 1) != NetResult.Ok)
            throw new InvalidOperationException("Input round trip failed");
    }

    [Fact]
    public void ClockRoundsDownAcrossAnAnchorAndRejectsOverflow()
    {
        Assert.True(NetClock.TryTick(999, 1000, 60, 1000, 60, 2, out long before));
        Assert.Equal(61, before);
        Assert.True(NetClock.TryTick(1000, 1000, 60, 1000, 60, 2, out long on));
        Assert.Equal(62, on);
        Assert.True(NetClock.TryEstimateTick(1017, 991, 1009, 60, 1000, 60, 2, out long after));
        Assert.Equal(63, after);
        Assert.False(NetClock.TryEstimateTick(123, 32, 21, 60, 1000, 60, 0, out _));
        Assert.False(NetClock.TryTick(0, 1, 0, 1000, 60, 0, out _));
        Assert.False(NetClock.TryTick(long.MaxValue, 0, 0, 1, 60, 0, out _));
        Assert.False(NetClock.TryTick(0, 0, long.MaxValue - 1, 1, 1, 1, out _));
    }

    [Fact]
    public void LongTickBoundariesAndInvalidStorageDoNotChangeHistory()
    {
        Assert.Equal(0, NetTape.Bytes(1025, 5, 1));
        Assert.True(NetTape.RecordHeaderBytes + 1024L * (4 + NetCodec.Bytes(ushort.MaxValue)) <= int.MaxValue);
        Assert.Equal(0, NetTape.Bytes(1, 0, 1));
        Assert.Equal(0, NetTape.Bytes(1, 1, 65536));
        long bytes = NetTape.Bytes(1, 1, 1);
        byte* memory = stackalloc byte[(int)bytes + 1];
        Assert.False(NetTape.TryCreate(memory, bytes - 1, 1, 1, 1, 17, 35, 0, out _));
        Assert.False(NetTape.TryCreate(memory + 1, bytes, 1, 1, 1, 17, 35, 0, out _));
        using var holder = new Storage(start: long.MaxValue - 1);
        var tape = holder.Tape;
        Assert.Equal(NetResult.Ok, tape.Read(tape.Head, null, 0, out _, out _));
        Assert.Equal(long.MaxValue, tape.Head);
        Assert.Equal(NetResult.WrongTick, tape.Read(tape.Head, null, 0, out _, out _));
        Assert.Equal(NetResult.Ok, tape.Submit(Header(long.MaxValue - 1), null, 0));
        Assert.Equal(NetResult.InvalidArgument, tape.Submit(Header(long.MaxValue), null, 0));
    }
}
