using Xunit;

namespace Inp.Tests;

public unsafe class MachineTests
{
    static InputEvent Pulse(ushort action)
    {
        return new InputEvent { Generation = 1, Value = new Sample { Phase = Phase.Pulse, Action = action } };
    }

    [Fact]
    public void EveryTwoStateBinaryMachineAgreesWithTheReferenceForBothStartsAndAllTracesUpToFive()
    {
        MachineTransition* rows = stackalloc MachineTransition[4];
        InputEvent* words = stackalloc InputEvent[] { Pulse(0), Pulse(1) };
        InputEvent* output = stackalloc InputEvent[5];
        byte* symbols = stackalloc byte[5];
        int checkedTraces = 0;
        for (int code = 0; code < 1296; code++)
        {
            int digits = code;
            for (int i = 0; i < 4; i++, digits /= 6)
            {
                int choice = digits % 6;
                rows[i] = new MachineTransition
                {
                    Next = choice / 3, First = choice % 3 == 2 ? 1 : 0, Count = choice % 3 == 0 ? 0 : 1
                };
            }
            Assert.True(Machine.TryCreate(2, 2, rows, 4, words, 2, out var machine));
            for (int initial = 0; initial < 2; initial++)
            for (int length = 0; length <= 5; length++)
            for (int trace = 0; trace < 1 << length; trace++)
            {
                int expected = initial;
                int expectedLength = 0;
                int expectedBits = 0;
                for (int i = 0; i < length; i++)
                {
                    bool one = (trace & (1 << i)) != 0;
                    symbols[i] = one ? (byte)1 : (byte)0;
                    int divisor = expected == 0 ? (one ? 6 : 1) : (one ? 216 : 36);
                    int command = (code / divisor) % 6;
                    expected = command >= 3 ? 1 : 0;
                    if (command == 0 || command == 3) continue;
                    if (command == 2 || command == 5) expectedBits |= 1 << expectedLength;
                    expectedLength++;
                }

                var state = new MachineState { Node = initial };
                var result = machine.Advance(ref state, symbols, length, output, 5, out int count);
                if (result != MachineResult.Ok || state.Node != expected || count != expectedLength)
                    throw new InvalidOperationException($"Transition mismatch for {code}, start {initial}, {trace}/{length}");
                for (int i = 0; i < count; i++)
                    if (output[i].Value.Action != ((expectedBits >> i) & 1))
                        throw new InvalidOperationException($"Output mismatch for {code}, start {initial}, {trace}/{length}");
                checkedTraces++;
            }
        }
        Assert.Equal(163296, checkedTraces);
    }

    [Fact]
    public void InvalidTablesAndLateErrorsLeaveTheDestinationAndStateUntouched()
    {
        MachineTransition* rows = stackalloc MachineTransition[]
        {
            new MachineTransition { Next = 1, Count = 2 }, new MachineTransition { Next = 1, Count = 1 }
        };
        InputEvent* words = stackalloc InputEvent[] { Pulse(0), Pulse(1) };
        Assert.False(Machine.TryCreate(2, 1, rows, 1, words, 2, out _));
        Assert.False(Machine.TryCreate(int.MaxValue, 256, rows, 1, words, 2, out _));
        Assert.False(Machine.TryCreate(2, 1, rows, 2, words, 2, out _, actions: 1));
        rows[1].Next = 2;
        Assert.False(Machine.TryCreate(2, 1, rows, 2, words, 2, out _));
        rows[1].Next = 1;
        rows[1].First = int.MaxValue;
        Assert.False(Machine.TryCreate(2, 1, rows, 2, words, 2, out _));
        rows[1].First = 0;
        Assert.True(Machine.TryCreate(2, 1, rows, 2, words, 2, out var machine));

        MachineState state = default;
        InputEvent* output = stackalloc InputEvent[] { Pulse(77), Pulse(88), Pulse(99) };
        byte* input = stackalloc byte[] { 0, 1 };
        Assert.Equal(MachineResult.InvalidSymbol, machine.Advance(ref state, input, 2, output, 3, out _));
        input[1] = 0;
        Assert.Equal(MachineResult.OutputTooSmall, machine.Advance(ref state, input, 2, output, 2, out int needed));
        Assert.Equal(3, needed);
        Assert.Equal(0, state.Node);
        Assert.Equal(77, output[0].Value.Action);
        Assert.Equal(88, output[1].Value.Action);
        Assert.Equal(99, output[2].Value.Action);
        state.Node = -1;
        Assert.Equal(MachineResult.InvalidState, machine.Advance(ref state, input, 2, output, 3, out _));
        state.Node = 0;
        Assert.Equal(MachineResult.Ok, machine.Advance(ref state, input, 2, output, 3, out int count));
        Assert.Equal(3, count);
        Assert.Equal(1, state.Node);
    }

    [Fact]
    public void TickEncodingIsReversibleEvenWhenPayloadsContainEveryMarker()
    {
        byte* context = stackalloc byte[256];
        for (int i = 0; i < 256; i++) context[i] = (byte)i;
        InputEvent* events = stackalloc InputEvent[6];
        for (int i = 0; i < 6; i++)
        {
            events[i] = new InputEvent
            {
                Seat = 1023, Generation = uint.MaxValue,
                Value = new Sample
                {
                    Action = ushort.MaxValue, Phase = (Phase)i, Contact = 0x04030201,
                    X = int.MinValue, Y = int.MaxValue, Z = i - 4, W = 0x01020304
                }
            };
        }
        int bytes = MachineSymbols.Bytes(256, 6);
        Assert.Equal(451, bytes);
        Assert.Equal(0, MachineSymbols.Bytes(int.MaxValue, 6));
        byte* encoded = stackalloc byte[bytes];
        encoded[0] = 55;
        Assert.Equal(MachineResult.OutputTooSmall,
            MachineSymbols.Encode(42, context, 256, events, 6, encoded, bytes - 1, out int needed));
        Assert.Equal(bytes, needed);
        Assert.Equal(55, encoded[0]);
        Assert.Equal(MachineResult.Ok,
            MachineSymbols.Encode(long.MaxValue - 1, context, 256, events, 6, encoded, bytes, out int written));
        Assert.Equal(bytes, written);
        Assert.Equal(MachineSymbols.Tick, encoded[0]);
        Assert.Equal(254, encoded[1]);
        Assert.Equal(MachineSymbols.Context, encoded[9]);
        Assert.Equal(MachineSymbols.Event, encoded[270]);
        Assert.Equal(MachineSymbols.End, encoded[450]);

        InputEvent* decoded = stackalloc InputEvent[6];
        byte* extra = stackalloc byte[256];
        Assert.Equal(MachineResult.Ok, MachineSymbols.Decode(encoded, written, extra, 256,
            decoded, 6, out long tick, out int contextSize, out int count));
        Assert.Equal(long.MaxValue - 1, tick);
        Assert.Equal(256, contextSize);
        Assert.Equal(6, count);
        for (int i = 0; i < 6; i++) Assert.Equal(events[i], decoded[i]);
        for (int i = 0; i < 256; i++) Assert.Equal(context[i], extra[i]);

        encoded[420] = 0;
        decoded[0] = Pulse(77);
        extra[0] = 55;
        Assert.Equal(MachineResult.InvalidEncoding,
            MachineSymbols.Decode(encoded, written, extra, 256, decoded, 6, out _, out _, out _));
        Assert.Equal(77, decoded[0].Value.Action);
        Assert.Equal(55, extra[0]);
    }

    [Fact]
    public void EmissionCountBeyondIntCapacityIsRejectedBeforeAnyWrite()
    {
        var words = new InputEvent[65536];
        Array.Fill(words, Pulse(0));
        var symbols = new byte[32768];
        fixed (InputEvent* pool = words)
        fixed (byte* input = symbols)
        {
            MachineTransition row = new MachineTransition { Count = words.Length };
            Assert.True(Machine.TryCreate(1, 1, &row, 1, pool, words.Length, out var machine));
            MachineState state = default;
            var output = Pulse(8);
            Assert.Equal(MachineResult.SizeOverflow, machine.Advance(ref state, input, symbols.Length, &output, 1, out int written));
            Assert.Equal(0, written);
            Assert.Equal(8, output.Value.Action);
        }
    }

    [Fact]
    public void CanonicalTickBytesDriveTheMachineWithNoWarmManagedAllocations()
    {
        const int length = MachineSymbols.FrameBytes + MachineSymbols.EventBytes;
        var table = new MachineTransition[length * 256];
        for (int offset = 0; offset < length; offset++)
        for (int symbol = 0; symbol < 256; symbol++)
        {
            table[offset * 256 + symbol] = new MachineTransition
            {
                Next = (offset + 1) % length,
                Count = offset == 23 && symbol == (byte)Phase.Down ? 1 : 0
            };
        }
        fixed (MachineTransition* transitions = table)
        {
            InputEvent word = Pulse(7);
            Assert.True(Machine.TryCreate(length, 256, transitions, table.Length, &word, 1, out var machine));
            InputEvent item = new InputEvent { Generation = 1, Value = Sample.Button(0, true) };
            byte* symbols = stackalloc byte[length];
            InputEvent output;
            MachineState state = default;
            long before = 0;
            for (int i = 0; i < 1100; i++)
            {
                if (i == 100) before = GC.GetAllocatedBytesForCurrentThread();
                item.Value.Phase = (i & 1) == 0 ? Phase.Down : Phase.Up;
                if (MachineSymbols.Encode(i, null, 0, &item, 1, symbols, length, out int encoded) != MachineResult.Ok ||
                    machine.Advance(ref state, symbols, encoded, &output, 1, out int emitted) != MachineResult.Ok ||
                    emitted != 1 - (i & 1) || state.Node != 0 || (emitted != 0 && output.Value.Action != 7))
                    throw new InvalidOperationException("Canonical machine mismatch");
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, allocated);
        }
    }

    [Fact]
    public void FivePositionRuneDialEmitsAPairOnlyAtTheCorrectPhaseAndRestoresByValue()
    {
        const byte clockwise = 0, mirror = 1, strike = 2;
        MachineTransition* rows = stackalloc MachineTransition[15];
        for (int n = 0; n < 5; n++)
        {
            rows[3 * n + clockwise] = new MachineTransition { Next = (n + 1) % 5 };
            rows[3 * n + mirror] = new MachineTransition { Next = (5 - n) % 5 };
            rows[3 * n + strike] = new MachineTransition { Next = 0, Count = n == 4 ? 2 : 0 };
        }
        InputEvent* word = stackalloc InputEvent[] { Pulse(0), Pulse(1) };
        Assert.True(Machine.TryCreate(5, 3, rows, 15, word, 2, out var dial, 1, 2));
        byte* trace = stackalloc byte[] { clockwise, mirror, strike };
        MachineState state = default;
        Assert.Equal(MachineResult.Ok, dial.Advance(ref state, trace, 1, null, 0, out _));
        var checkpoint = state;
        Assert.Equal(MachineResult.Ok, dial.Advance(ref state, trace + 2, 1, null, 0, out int missed));
        Assert.Equal(0, missed);
        state = checkpoint;
        InputEvent* events = stackalloc InputEvent[2];
        Assert.Equal(MachineResult.Ok, dial.Advance(ref state, trace + 1, 2, events, 2, out int count));
        Assert.Equal(2, count);
        Assert.Equal(0, state.Node);

        var config = new Config
        {
            Seats = 1, Actions = 2, Routes = 1, History = 4, HistoryTicks = 2, Rules = 1, Signals = 1
        };
        long bytes = World.Bytes(config);
        byte* memory = stackalloc byte[(int)bytes];
        Assert.True(World.TryCreate(memory, bytes, config, 0, out World world));
        Assert.True(world.Join(0, 1));
        Assert.True(world.Bind(0, 0, 1, 73, 1));
        Step* steps = stackalloc Step[] { Step.Pulse(0), Step.Pulse(1) };
        Rule rule = new Rule { Id = 94, StepCount = 2, Outcome = Outcome.Play, Argument = 13 };
        var frame = new Frame { Inputs = events, InputCount = count, Steps = steps, StepCount = 2, Rules = &rule, RuleCount = 1 };
        Assert.Equal(Status.Ok, world.Advance(frame));
        Assert.Equal(1, world.SignalCount);
        Assert.Equal(73u, world.Signals[0].Target);
        Assert.Equal(13, world.Signals[0].Argument);
    }
}
