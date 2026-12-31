using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit;

namespace Inp.Tests;

public unsafe class WorldTests
{
    sealed class Arena : IDisposable
    {
        readonly void* memory;
        public World World;

        public Arena(int routes = 1, int seats = 1, int signals = 16, int history = 64,
            int ticks = 32, bool captureOnly = false, int actions = 8, int slots = 8)
        {
            Config c = new()
            {
                Seats = seats, Routes = routes, Actions = actions, History = history, HistoryTicks = ticks,
                Rules = slots, Signals = signals, RecordOnlyInWindows = (byte)(captureOnly ? 1 : 0)
            };
            long size = World.Bytes(c);
            memory = NativeMemory.Alloc((nuint)size);
            Assert.True(World.TryCreate(memory, size, c, 0, out World));
            for (int s = 0; s < seats; s++) Assert.True(World.Join((ushort)s, 1));
            for (int r = 0; r < routes; r++) Assert.True(World.Bind(r, (ushort)(r % seats), 1, (uint)r, 1));
        }

        public void Dispose() => NativeMemory.Free(memory);

        public Status Run(InputEvent[] input = null, Rule[] rules = null, Step[] steps = null, Block[] blocks = null)
        {
            fixed (InputEvent* entries = input)
            fixed (Rule* checks = rules)
            fixed (Step* sequence = steps)
            fixed (Block* windows = blocks)
                return World.Advance(new Frame
                {
                    Inputs = entries, InputCount = input?.Length ?? 0,
                    Rules = checks, RuleCount = rules?.Length ?? 0,
                    Steps = sequence, StepCount = steps?.Length ?? 0,
                    Blocks = windows, BlockCount = blocks?.Length ?? 0
                });
        }

        public void Check(int expected, InputEvent[] input = null, Rule[] rules = null,
            Step[] steps = null, Block[] blocks = null)
        {
            Assert.Equal(Status.Ok, Run(input, rules, steps, blocks));
            Assert.Equal(expected, World.SignalCount);
        }
    }

    static InputEvent Button(ushort action, bool down = true, ushort seat = 0, uint generation = 1)
        => new() { Seat = seat, Generation = generation, Value = Sample.Button(action, down) };

    static Rule CheckRule(int slot = 0, int first = 0, int length = 1, int route = -1, int back = 0)
        => new() { Id = (uint)(slot + 1), Slot = slot, Route = route, StepCount = length,
            FirstStep = first, Lookback = back, Fire = Fire.EachMatch };
    [Theory]
    [InlineData(0, Status.Ok)]
    [InlineData(10, Status.AmbiguousBinding)]
    public void SlotReuseDependsOnActiveWindowOrigin(int start, Status expected)
    {
        using Arena sim = new();
        Rule* rules = stackalloc Rule[] { CheckRule(route: 0), CheckRule(route: 0) };
        rules[0].Start = start;
        rules[0].End = start + 1;
        rules[1].Id = 2;
        rules[1].Window = 8;
        rules[1].End = 1;
        Step step = Step.Pulse(0);
        InputEvent pulse = new() { Generation = 1, Value = new Sample { Phase = Phase.Pulse } };
        Window window = new() { Id = 8, Start = 10 };
        Frame frame = new()
        {
            Rules = rules, RuleCount = 2, Steps = &step, StepCount = 1,
            Inputs = &pulse, InputCount = 1, Windows = &window
        };
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(Status.Ok, sim.World.Advance(frame));
            Assert.Equal(i == start ? 1 : 0, sim.World.SignalCount);
            if (i == start) Assert.Equal(1u, sim.World.Signals[0].Id);
        }
        frame.WindowCount = 1;
        Assert.Equal(expected, sim.World.Advance(frame));
        if (expected == Status.Ok) Assert.Equal(2u, sim.World.Signals[0].Id);
        else Assert.Equal(10, sim.World.Tick);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GroupLossTracksRiseWithoutConsuming(bool hold)
    {
        using Arena sim = new();
        Rule[] rules = [CheckRule(), CheckRule(1, 1)];
        rules[0].Group = rules[1].Group = 1;
        rules[1].Fire = Fire.OnRise;
        Step[] steps = [Step.Pulse(1), hold ? Step.Hold(0) : Step.Pulse(0)];
        InputEvent pulse = new() { Value = new Sample { Phase = Phase.Pulse }, Generation = 1 };
        InputEvent winner = pulse;
        winner.Value.Action = 1;
        sim.Check(1, [hold ? Button(0) : pulse], rules, steps);
        Assert.Equal(2u, sim.World.Signals[0].Id);
        sim.Check(1, [winner], rules, steps);
        Assert.Equal(1u, sim.World.Signals[0].Id);
        sim.Check(hold ? 0 : 1, hold ? null : [pulse], rules, steps);
        if (!hold) Assert.Equal(2u, sim.World.Signals[0].Id);
        for (int i = 0; i < sim.World.HistoryCount(0); i++)
        {
            Assert.True(sim.World.TryHistory(0, i, out HistoryEvent entry));
            Assert.Equal(0, entry.Consumed);
        }
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LosingSequenceReplaysItsMaskedOrContinuousLevel(bool masked)
    {
        using Arena sim = new();
        Rule[] rules = [CheckRule(), CheckRule(1, 1, 2, back: 3)];
        rules[0].Group = rules[1].Group = 1;
        rules[1].Fire = Fire.OnRise;
        rules[1].Consume = 1;
        Step[] steps = [Step.Pulse(2), Step.Pulse(0), Step.Pulse(1)];
        InputEvent a = new() { Generation = 1, Value = new Sample { Phase = Phase.Pulse } };
        InputEvent b = a;
        b.Value.Action = 1;
        InputEvent winner = a;
        winner.Value.Action = 2;
        Block[] blocks = [new() { Kind = BlockKind.Block, Action = 1 }];
        sim.Check(1, [a, b], rules, steps);
        Assert.Equal(2u, sim.World.Signals[0].Id);
        long size = sim.World.SnapshotBytes;
        byte* snapshot = stackalloc byte[(int)size];
        Assert.True(sim.World.Capture(snapshot, size));
        ulong digest = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            if (pass == 1) Assert.True(sim.World.Restore(snapshot, size));
            sim.Check(1, [winner, a, b], rules, steps, masked ? blocks : null);
            Assert.Equal(1u, sim.World.Signals[0].Id);
            Assert.True(sim.World.TryHistory(0, 3, out var prefix));
            Assert.Equal(0, prefix.Consumed);
            sim.Check(masked ? 1 : 0, [a, b], rules, steps);
            if (masked) Assert.Equal(2u, sim.World.Signals[0].Id);
            if (pass == 0) digest = sim.World.Digest();
            else Assert.Equal(digest, sim.World.Digest());
        }
    }

    [Fact]
    public void SameTickMultiplicityOrderAndDistinctChords()
    {
        using Arena sim = new();
        Rule[] rules = [CheckRule(), CheckRule(1, 1)];
        Step[] checks = [Step.Press(1), Step.Chord(0, 1)];
        sim.Check(3, [Button(1), Button(1, false), Button(0), Button(1), Button(1)], rules, checks);
        Assert.Equal(4, sim.World.HistoryCount(0));
        Assert.Equal(2u, sim.World.Signals[2].Id);
        Assert.True(sim.World.TryHistory(0, 3, out HistoryEvent last));
        Assert.Equal(3u, last.Order);
        sim.Check(0, null, rules, checks);
    }

    [Fact]
    public void HordeConsumesAndClearsIndependently()
    {
        using Arena sim = new(100, signals: 100);
        Rule local = CheckRule(route: 0);
        local.Consume = 1;
        sim.Check(1, [Button(0)], [local], [Step.Press(0)]);
        Rule everybody = CheckRule(1, back: 3);
        everybody.Start = 1;
        everybody.End = 2;
        sim.Check(98, null, [everybody], [Step.Press(0)],
            [new Block { Start = 1, Route = 1, Action = -1, Kind = BlockKind.Clear }]);
        for (int i = 0; i < 98; i++) Assert.Equal((uint)i + 2, sim.World.Signals[i].Target);
        sim.Check(0, [Button(0, false), Button(0)], [everybody], [Step.Press(0)]);
    }

    [Fact]
    public void EverySeatIncluding1023CanDriveAHundredSeparateUnits()
    {
        const int units = 1024 * 100;
        using Arena sim = new(units, 1024, units, 2, 2, actions: 1, slots: 1);
        InputEvent[] inputs = new InputEvent[1024];
        for (int i = 0; i < 1024; i++) inputs[i] = Button(0, seat: (ushort)(1023 - i));
        sim.Check(units, inputs, [CheckRule()], [Step.Press(0)]);
        for (int i = 0; i < units; i++)
        {
            Signal signal = sim.World.Signals[i];
            Assert.Equal((ushort)(i % 1024), signal.Seat);
            Assert.Equal((uint)i, signal.Target);
            Assert.Equal((uint)i, signal.Order);
        }
    }

    [Fact]
    public void HandoffRejectsStaleSourcesAndNeedsAFreshPress()
    {
        using Arena sim = new(1, 2);
        sim.Check(0, [Button(1, seat: 1), Button(0)]);
        Assert.True(sim.World.Bind(0, 1, 1, 0, 2));
        Assert.Equal(0, sim.World.HistoryCount(0));
        Step[] steps = [Step.Press(1), Step.Release(1)];
        Rule[] rules = [CheckRule(), CheckRule(1, 1)];
        sim.Check(0, [Button(1, true, 1), Button(1, false, 1)], rules, steps);
        sim.Check(1, [Button(1, true, 1)], rules, steps);
        Assert.Equal(2u, sim.World.Signals[0].TargetGeneration);
        Assert.True(sim.World.Leave(1, 1));
        Assert.False(sim.World.Join(1, 1));
        Assert.True(sim.World.Join(1, 2));
        Assert.Equal(Status.StaleSource, sim.Run([Button(1, true, 1)]));
        Assert.True(sim.World.Bind(0, 1, 2, 21, 1));
        sim.Check(1, [Button(1, true, 1, 2)], rules, steps);
    }

    [Fact]
    public void AllFiveTickTwoControllerHandoffsDeliverOnlyTheNewOwnersFreshPresses()
    {
        using Arena sim = new(seats: 2, history: 6, ticks: 6, actions: 1, slots: 1);
        long size = sim.World.SnapshotBytes;
        byte* initial = stackalloc byte[(int)size];
        Assert.True(sim.World.Capture(initial, size));
        Step press = Step.Press(0);
        Rule rule = CheckRule();
        InputEvent* samples = stackalloc InputEvent[2];
        Frame frame = new()
        {
            Steps = &press, StepCount = 1, Rules = &rule, RuleCount = 1,
            Inputs = samples, InputCount = 2
        };
        for (int word = 0; word < 1 << 15; word++)
        {
            if (!sim.World.Restore(initial, size)) throw new InvalidOperationException();
            int previous = 0;
            bool held = false;
            for (int tick = 0; tick < 5; tick++)
            {
                int current = (word >> (tick * 3)) & 7;
                ushort owner = (ushort)(current >> 2);
                int mask = 1 << owner;
                bool fresh = (current & mask) != 0 && (previous & mask) == 0;
                held = fresh || (held && (current & mask) != 0 && (previous >> 2) == owner);
                samples[0] = Button(0, (current & 1) != 0, 0);
                samples[1] = Button(0, (current & 2) != 0, 1);
                if (!sim.World.Bind(0, owner, 1, 0, 1) || sim.World.Advance(frame) != Status.Ok ||
                    sim.World.SignalCount != (fresh ? 1 : 0) || (fresh && sim.World.Signals[0].Seat != owner) ||
                    !sim.World.TryRead(0, 0, out var action) || (action.Held != 0) != held)
                    throw new InvalidOperationException($"Ownership diverged for trace {word} at tick {tick}");
                previous = current;
            }
        }
    }

    [Fact]
    public void SyntheticTakeoverEndsWithReleaseAndBlockedPhysicalEdgesStaySuppressed()
    {
        using Arena sim = new();
        Block[] program =
        [
            new() { Kind = BlockKind.Takeover, Action = -1, Start = 1, End = 3 },
            new() { Kind = BlockKind.Provide, Start = 1, End = 3, Value = Sample.Button(0, true) },
            new() { Kind = BlockKind.Block, Start = 5, End = 6, Action = -1 }
        ];
        Step[] steps = [Step.Press(0), Step.Release(0), Step.Cancel(0), Step.Hold(0, 2)];
        Rule[] checks = [CheckRule(), CheckRule(1, 1), CheckRule(2, 2), CheckRule(3, 3)];
        sim.Check(1, [Button(0)], checks, steps, program);
        sim.Check(2, null, checks, steps, program);
        sim.Check(1, null, checks, steps, program);
        Assert.Equal(4u, sim.World.Signals[0].Id);
        sim.Check(1, null, checks, steps, program);
        Assert.Equal(2u, sim.World.Signals[0].Id);
        sim.Check(1, [Button(0, false), Button(0)], checks, steps, program);
        sim.Check(1, null, checks, steps, program);
        Assert.Equal(3u, sim.World.Signals[0].Id);
        sim.Check(0, null, checks, steps, program);
        sim.Check(1, [Button(0, false), Button(0)], checks, steps, program);
    }

    [Fact]
    public void ResetOneRecognizerPreservesASiblingAndSelectiveClearAllowsFreshPress()
    {
        using Arena sim = new();
        Rule[] rules = [CheckRule(0, 0, 2, back: 5), CheckRule(1, 0, 2, back: 5)];
        Step[] steps = [Step.Press(0), Step.Press(0)];
        sim.Check(0, [Button(0), Button(0, false)], rules, steps);
        sim.Check(1, [Button(0)], rules, steps, [new Block { Kind = BlockKind.Reset, Slot = 0, Start = 1 }]);
        Assert.Equal(2u, sim.World.Signals[0].Id);
        sim.Check(1, [Button(0, false), Button(0)], [CheckRule(2, back: 5)], [Step.Press(0)],
            [new Block { Kind = BlockKind.Clear, Action = 0, Start = 2 }]);
    }

    [Fact]
    public void PrefixDefersUntilDeadlineOrLosesToLongerSequence()
    {
        foreach (bool finish in new[] { true, false })
        {
            using Arena sim = new();
            Rule shortCombo = CheckRule(0, 0, 4, back: 12);
            shortCombo.Group = 1;
            shortCombo.DeferTicks = 2;
            shortCombo.Priority = 10;
            Rule longCombo = CheckRule(1, 0, 5, back: 12);
            longCombo.Group = 1;
            longCombo.Consume = 1;
            Step[] steps = [Step.Press(0), Step.Press(1), Step.Press(2), Step.Press(3), Step.Press(4).Within(2)];
            Rule[] rules = [shortCombo, longCombo];
            sim.Check(0, [Button(0), Button(1), Button(2), Button(3)], rules, steps);
            sim.Check(0, null, rules, steps);
            sim.Check(1, finish ? [Button(4)] : null, rules, steps);
            Assert.Equal(finish ? 2u : 1u, sim.World.Signals[0].Id);
            sim.Check(0, null, rules, steps);
        }
    }

    [Fact]
    public void InvalidOrFullFrameIsRetryableWithoutChangingLiveState()
    {
        using Arena sim = new(signals: 1, history: 3, ticks: 2);
        ulong before = sim.World.Digest();
        InputEvent[] inputs = [Button(0), Button(0, false), Button(0)];
        Assert.Equal(Status.SignalsFull, sim.Run(inputs, [CheckRule()], [Step.Press(0)]));
        Assert.Equal(0, sim.World.SignalCount);
        Assert.Equal(before, sim.World.Digest());
        Assert.Equal(Status.HistoryFull, sim.Run([.. inputs, Button(1)]));
        Assert.Equal(Status.AmbiguousBinding, sim.Run(inputs, [CheckRule(), CheckRule()], [Step.Press(0)]));
        Assert.Equal(Status.InvalidRule, sim.Run(inputs, [CheckRule(back: 2)], [Step.Press(0)]));
        Assert.Equal(before, sim.World.Digest());
        sim.Check(1, inputs, [new Rule { StepCount = 1 }], [Step.Press(0)]);
        Assert.Equal(Status.HistoryFull, sim.Run([Button(1)]));
        sim.Check(0);
        sim.Check(1, [Button(1)], [CheckRule()], [Step.Press(1)]);
    }

    [Fact]
    public void CaptureGatesAndAnalogRepeatUseFixedTicks()
    {
        using Arena sim = new(captureOnly: true);
        Block[] capture = [new() { Kind = BlockKind.Capture, Start = 1, End = 2, Action = 1 }];
        Rule axis = CheckRule(2, 2);
        axis.Fire = Fire.WhileTrue;
        axis.RepeatTicks = 2;
        Rule[] rules = [CheckRule(), CheckRule(1, 1), axis];
        Step[] steps = [Step.Press(0), Step.Press(1), Step.Value(2, Axis.Y, 400, 600)];
        sim.Check(1, [Button(0), new InputEvent { Generation = 1, Value = Sample.Axis(2, 25, 500) }], rules, steps, capture);
        Assert.Equal(500, sim.World.Signals[0].Value.Y);
        sim.Check(1, [Button(0, false), Button(0), Button(1)], rules, steps, capture);
        Assert.Equal(2u, sim.World.Signals[0].Id);
        sim.Check(1, null, rules, steps, capture);
    }

    [Fact]
    public void WindowOffsetsClearBeforeCaptureAndRearmOnReplay()
    {
        using Arena sim = new(captureOnly: true);
        Window window = new() { Id = 6, Activation = 100, Start = 1 };
        Block* blocks = stackalloc Block[]
        {
            new Block { Kind = BlockKind.Capture, Action = -1, Window = 6, End = 2 },
            new Block { Kind = BlockKind.Clear, Action = 0, Window = 6, Start = 1 }
        };
        Rule rule = CheckRule(back: 4);
        rule.Window = 6;
        rule.Start = 1;
        rule.End = 2;
        rule.Fire = Fire.Once;
        Step press = Step.Press(0);
        InputEvent* events = stackalloc InputEvent[] { Button(0), Button(0, false) };
        Frame frame = new()
        {
            Inputs = events, InputCount = 2, Steps = &press, StepCount = 1,
            Rules = &rule, RuleCount = 1, Blocks = blocks, BlockCount = 2, Windows = &window
        };
        Assert.Equal(Status.Ok, sim.World.Advance(frame));
        Assert.Equal(0, sim.World.SignalCount);
        frame.WindowCount = 1;
        Assert.Equal(Status.Ok, sim.World.Advance(frame));
        Assert.Equal(0, sim.World.SignalCount);
        long size = sim.World.SnapshotBytes;
        byte* snapshot = stackalloc byte[(int)size];
        Assert.True(sim.World.Capture(snapshot, size));
        ulong after = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            if (pass == 1) Assert.True(sim.World.Restore(snapshot, size));
            Assert.Equal(Status.Ok, sim.World.Advance(frame));
            Assert.Equal(1, sim.World.SignalCount);
            Assert.Equal(100u, sim.World.Signals[0].Activation);
            Assert.True(sim.World.TryHistory(0, 2, out var prior));
            Assert.True(sim.World.TryHistory(0, 4, out var fresh));
            Assert.Equal(1, prior.Consumed);
            Assert.Equal(0, fresh.Consumed);
            Assert.Equal(Status.Ok, sim.World.Advance(frame));
            Assert.Equal(0, sim.World.SignalCount);
            if (pass == 0) after = sim.World.Digest();
            else Assert.Equal(after, sim.World.Digest());
        }
        window.Activation = 101;
        window.Start = sim.World.Tick;
        Assert.Equal(Status.Ok, sim.World.Advance(frame));
        Assert.Equal(0, sim.World.SignalCount);
        Assert.Equal(Status.Ok, sim.World.Advance(frame));
        Assert.Equal(1, sim.World.SignalCount);
        Assert.Equal(101u, sim.World.Signals[0].Activation);
    }

    [Fact]
    public void AmbiguousAndFutureWindowsFailBeforeChangingState()
    {
        using Arena sim = new();
        Window* windows = stackalloc Window[] { new Window { Id = 4 }, new Window { Id = 4 } };
        Frame frame = new() { Windows = windows, WindowCount = 2 };
        ulong before = sim.World.Digest();
        Assert.Equal(Status.AmbiguousBinding, sim.World.Advance(frame));
        windows[1].Id = 3;
        Assert.Equal(Status.AmbiguousBinding, sim.World.Advance(frame));
        windows[1].Id = 5;
        windows[1].Start = 1;
        Assert.Equal(Status.InvalidFrame, sim.World.Advance(frame));
        Assert.Equal(before, sim.World.Digest());
        Assert.Equal(0, sim.World.Tick);
    }

    [Fact]
    public void LocalSeatCountIsSeparateFromNetworkIdentity()
    {
        using Arena sim = new(seats: 1024, actions: 1);
        ulong digest = sim.World.Digest();
        for (ushort seat = 900; seat < 916; seat++) Assert.True(sim.World.JoinLocal(seat, 1));
        Assert.False(sim.World.JoinLocal(1023, 1));
        Assert.True(sim.World.Connected(1023, 1));
        Assert.Equal(16, sim.World.LocalPlayers);
        Assert.True(sim.World.ReleaseLocal(900, 1));
        Assert.True(sim.World.JoinLocal(1023, 1));
        Assert.Equal(digest, sim.World.Digest());
        Config invalid = sim.World.Limits;
        invalid.Seats = 1025;
        Assert.Equal(0, World.Bytes(invalid));
    }

    [Fact]
    public void SharedFanoutIsAllOrNothingAndStaleMembersFail()
    {
        using Arena sim = new();
        sim.Check(1, [Button(1)], [CheckRule()], [Step.Press(1)]);
        Audience audience = new() { TargetGeneration = 1, Count = 2 };
        Recipient* members = stackalloc Recipient[]
        {
            new() { Target = 0, TargetGeneration = 7 }, new() { Target = 65536, TargetGeneration = 8 }
        };
        Signal* output = stackalloc Signal[2];
        output[0].Id = 56;
        Assert.Equal(Status.SignalsFull, Fanout.Expand(sim.World.Signals, 1, &audience, 1, members, 2, output, 1, out int count));
        Assert.Equal(0, count);
        Assert.Equal(56u, output[0].Id);
        members[1].Target = 0;
        Assert.Equal(Status.AmbiguousBinding, Fanout.Expand(sim.World.Signals, 1, &audience, 1, members, 2, output, 2, out count));
        members[1].Target = 65536;
        Assert.Equal(Status.Ok, Fanout.Expand(sim.World.Signals, 1, &audience, 1, members, 2, output, 2, out count));
        Assert.Equal(2, count);
        Assert.Equal(8u, output[1].TargetGeneration);
        Assert.Equal(1u, output[1].Order);
        audience.TargetGeneration = 2;
        Assert.Equal(Status.StaleSource, Fanout.Expand(sim.World.Signals, 1, &audience, 1, members, 2, output, 2, out _));
    }

    [Fact]
    public void OppositeProvidersTieUntilOneWinsOnSlot()
    {
        using Arena sim = new();
        Block down = new() { Kind = BlockKind.Provide, Value = Sample.Button(0, true) };
        Block up = new() { Kind = BlockKind.Provide, Value = Sample.Button(0, false) };
        ulong initial = sim.World.Digest();
        Assert.Equal(Status.AmbiguousBinding, sim.Run(blocks: [down, up]));
        Assert.Equal(initial, sim.World.Digest());
        Assert.Equal(Status.AmbiguousBinding, sim.Run(blocks: [up, down]));
        down.Slot = -1;
        sim.Check(1, null, [CheckRule()], [Step.Press(0)], [up, down]);
    }

    [Theory]
    [InlineData(0, 1, false)]
    [InlineData(0, 1, true)]
    [InlineData(int.MinValue, int.MaxValue, false)]
    [InlineData(int.MinValue, int.MaxValue, true)]
    public void SameSlotProviderHandoffRestartsTheHeldButton(int firstPriority, int secondPriority, bool reverse)
    {
        using Arena sim = new(routes: 2, seats: 2, actions: 1, slots: 2);
        Block first = new()
        {
            Kind = BlockKind.Provide, Route = 0, Slot = 0, End = 1,
            Priority = firstPriority, Value = Sample.Button(0, true)
        };
        Block second = first;
        second.End = 2;
        second.Priority = secondPriority;
        Block[] providers = reverse ? [second, first] : [first, second];
        Step[] steps = [Step.Release(0), Step.Press(0)];
        Rule[] checks = [CheckRule(route: 0), CheckRule(slot: 1, first: 1, route: 0)];
        sim.Check(1, [Button(0, seat: 0), Button(0, seat: 1)], checks, steps, providers);
        Assert.Equal(2u, sim.World.Signals[0].Id);

        long bytes = sim.World.SnapshotBytes;
        byte* image = stackalloc byte[(int)bytes];
        Assert.True(sim.World.Capture(image, bytes));
        ulong after = 0;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt == 1) Assert.True(sim.World.Restore(image, bytes));
            sim.Check(2, null, checks, steps, providers);
            Assert.Equal(1u, sim.World.Signals[0].Id);
            Assert.Equal(Phase.Up, sim.World.Signals[0].Value.Phase);
            Assert.Equal(2u, sim.World.Signals[1].Id);
            Assert.Equal(Phase.Down, sim.World.Signals[1].Value.Phase);
            Assert.True(sim.World.TryRead(0, 0, out var replaced));
            Assert.Equal(1, replaced.Held);
            Assert.Equal(1L, replaced.HeldSince);
            Assert.True(sim.World.TryRead(1, 0, out var neighbor));
            Assert.Equal(1, neighbor.Held);
            Assert.Equal(0L, neighbor.HeldSince);
            Assert.Equal(1, sim.World.HistoryCount(1));
            if (attempt == 0) after = sim.World.Digest();
            else Assert.Equal(after, sim.World.Digest());
        }

        sim.Check(1, [Button(0)], checks, steps, providers);
        Assert.Equal(Phase.Up, sim.World.Signals[0].Value.Phase);
        sim.Check(1, [Button(0, false), Button(0)], checks, steps, providers);
        Assert.Equal(Phase.Down, sim.World.Signals[0].Value.Phase);
    }

    [Fact]
    public void WinnerIsIndependentOfProviderSubmissionOrderAndDeferredRiseFiresOnce()
    {
        using Arena a = new();
        using Arena b = new();
        Block low = new() { Kind = BlockKind.Provide, Priority = 9, Value = Sample.Button(0, false) };
        Block high = new() { Kind = BlockKind.Provide, Priority = 1, Value = Sample.Button(0, true) };
        Rule rule = CheckRule(back: 4);
        rule.Fire = Fire.OnRise;
        rule.DeferTicks = 2;
        for (int i = 0; i < 5; i++)
        {
            int expected = i == 2 ? 1 : 0;
            a.Check(expected, null, [rule], [Step.Hold(0)], [low, low, high]);
            b.Check(expected, null, [rule], [Step.Hold(0)], [high, low, low]);
            Assert.Equal(a.World.Digest(), b.World.Digest());
        }
        Assert.Equal(Status.AmbiguousBinding, a.Run(blocks: [low, low]));
    }

    [Fact]
    public void LateTickCorrectionRestoresOwnershipAndDoesNotReplayOldMatches()
    {
        using Arena sim = new(history: 8, ticks: 5, actions: 3, slots: 1);
        long bytes = NetTape.Bytes(1, 4, 4);
        byte* network = stackalloc byte[(int)bytes];
        Assert.True(NetTape.TryCreate(network, bytes, 1, 4, 4, 77, 88, 0, out NetTape tape, 3));
        long snapshots = Checkpoints.Bytes(sim.World, 3);
        byte* images = stackalloc byte[(int)snapshots];
        Assert.True(Checkpoints.TryCreate(sim.World, 3, images, snapshots, 88, out var ring));
        Rule rule = CheckRule(length: 2, back: 2);
        Step* sequence = stackalloc Step[] { Step.Press(0), Step.Press(1) };
        Frame frame = new() { Rules = &rule, RuleCount = 1, Steps = sequence, StepCount = 2 };
        InputEvent* input = stackalloc InputEvent[4];
        NetHeader header = new() { Session = 77, Schema = 88, Generation = 1, Tick = 0 };
        Sample a = Sample.Button(0, true);
        Sample b = Sample.Button(1, true);
        Assert.Equal(NetResult.Ok, tape.Submit(header, &a, 1));
        for (int t = 0; t < 3; t++)
        {
            Assert.True(ring.Save(sim.World));
            Assert.Equal(NetResult.Ok, sim.World.AdvanceNetwork(ref tape, frame, input, 4, out var result, out _));
            Assert.Equal(Status.Ok, result);
            Assert.Equal(0, sim.World.SignalCount);
        }
        ulong predicted = sim.World.Digest();
        header.Tick = 1;
        Assert.Equal(NetResult.Ok, tape.Submit(header, &b, 1));
        Assert.Equal(1, tape.DirtyFrom);
        Assert.True(sim.World.Bind(0, 0, 1, 18, 2));
        Assert.False(ring.Rewind(ref sim.World, ref tape, 2, out _));
        Assert.True(ring.Rewind(ref sim.World, ref tape, 1, out long head));
        Assert.False(ring.Contains(2));
        Assert.Equal(3, head);
        for (int t = 1; t < head; t++)
        {
            Assert.Equal(NetResult.Ok, sim.World.AdvanceNetwork(ref tape, frame, input, 4, out var status, out _));
            Assert.Equal(Status.Ok, status);
            Assert.Equal(t == 1 ? 1 : 0, sim.World.SignalCount);
            if (t == 1) Assert.Equal(0u, sim.World.Signals[0].Target);
        }
        header.Revision = 1;
        Assert.Equal(NetResult.Ok, tape.Submit(header, null, 0));
        Assert.True(ring.Rewind(ref sim.World, ref tape, 1, out head));
        while (sim.World.Tick < head)
        {
            Assert.Equal(NetResult.Ok, sim.World.AdvanceNetwork(ref tape, frame, input, 4, out var status, out _));
            Assert.Equal(Status.Ok, status);
            Assert.Equal(0, sim.World.SignalCount);
        }
        Assert.Equal(predicted, sim.World.Digest());
    }

    [Fact]
    public void SnapshotChecksSchemaCorruptionAndInputPadding()
    {
        using Arena a = new(history: 4);
        using Arena b = new(history: 4);
        Sample sample = Sample.Button(1, true);
        ((byte*)&sample)[3] = 91;
        a.Check(0, [new InputEvent { Generation = 1, Value = sample }]);
        b.Check(0, [Button(1)]);
        Assert.Equal(a.World.Digest(), b.World.Digest());
        long bytes = a.World.SnapshotBytes;
        byte* storage = stackalloc byte[(int)bytes];
        Assert.True(a.World.Capture(storage, bytes, 46));
        Assert.False(b.World.Restore(storage, bytes, 47));
        Assert.False(b.World.Restore(storage, bytes - 1, 46));
        storage[bytes - 1] ^= 1;
        Assert.False(b.World.Restore(storage, bytes, 46));
        Assert.Equal(a.World.Digest(), b.World.Digest());
    }

    [Theory]
    [InlineData(0x494E500000000001UL)]
    [InlineData(0x494E500000000002UL)]
    public void LocalSnapshotRejectsPriorVersionWithoutChangingActiveProviderOrSignals(ulong priorVersion)
    {
        using Arena sim = new(actions: 2, slots: 2);
        Block provider = new()
        {
            Kind = BlockKind.Provide, Route = 0, Priority = 7,
            Value = Sample.Button(0, true)
        };
        Block[] providers = [provider];
        Step[] steps = [Step.Press(0), Step.Press(1)];
        Rule[] checks = [CheckRule(), CheckRule(slot: 1, first: 1)];
        sim.Check(1, null, checks, steps, providers);
        Assert.Equal(1u, sim.World.Signals[0].Id);
        long bytes = sim.World.SnapshotBytes;
        byte* image = stackalloc byte[(int)bytes];
        Assert.True(sim.World.Capture(image, bytes, 46));
        ulong currentVersion = *(ulong*)image;
        ulong capturedDigest = sim.World.Digest();

        sim.Check(1, [Button(1)], checks, steps, providers);
        Assert.Equal(2u, sim.World.Signals[0].Id);
        long tick = sim.World.Tick;
        ulong digest = sim.World.Digest();
        int signalCount = sim.World.SignalCount;
        Assert.NotEqual(capturedDigest, digest);

        *(ulong*)image = priorVersion;
        Assert.False(sim.World.CanRestore(image, bytes, 46));
        Assert.False(sim.World.Restore(image, bytes, 46));
        Assert.Equal(tick, sim.World.Tick);
        Assert.Equal(digest, sim.World.Digest());
        Assert.Equal(signalCount, sim.World.SignalCount);
        Assert.Equal(2u, sim.World.Signals[0].Id);
        Assert.True(sim.World.TryRead(0, 1, out var held));
        Assert.Equal(1, held.Held);
        Assert.Equal(1L, held.HeldSince);

        *(ulong*)image = currentVersion;
        Assert.True(sim.World.CanRestore(image, bytes, 46));
        Assert.True(sim.World.Restore(image, bytes, 46));
        Assert.Equal(1L, sim.World.Tick);
        Assert.Equal(capturedDigest, sim.World.Digest());
        Assert.Equal(0, sim.World.SignalCount);
        Assert.True(sim.World.TryRead(0, 1, out var neutral));
        Assert.Equal(0, neutral.Held);

        sim.Check(0, null, checks, steps, providers);
        Assert.True(sim.World.TryRead(0, 0, out var stillProvided));
        Assert.Equal(1, stillProvided.Held);
        Assert.Equal(0L, stillProvided.HeldSince);
    }

    [Fact]
    public void UnmanagedWorldDoesNotAllocateOnWarmFrames()
    {
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<World>());
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<Frame>());
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<NetTape>());
        using Arena sim = new();
        Step step = Step.Press(0);
        Rule check = CheckRule();
        InputEvent* pair = stackalloc InputEvent[] { Button(0), Button(0, false) };
        Frame f = new() { Inputs = pair, InputCount = 2, Rules = &check, RuleCount = 1, Steps = &step, StepCount = 1 };
        for (int i = 0; i < 200; i++) Assert.Equal(Status.Ok, sim.World.Advance(f));
        long before = GC.GetAllocatedBytesForCurrentThread();
        int count = 0;
        for (int i = 0; i < 1000; i++)
        {
            if (sim.World.Advance(f) != Status.Ok) break;
            count += sim.World.SignalCount;
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(1000, count);
        Assert.Equal(0, bytes);
    }
}
