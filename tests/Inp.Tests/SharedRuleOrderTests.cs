using System.Runtime.InteropServices;
using Xunit;

namespace Inp.Tests;

public unsafe class SharedRuleOrderTests
{
    sealed class Arena : IDisposable
    {
        readonly void* storage;
        public World Value;

        public Arena(int routes, long start)
        {
            Config limits = new() { Seats = 2, Routes = routes, Actions = 3, Rules = 5,
                History = 16, HistoryTicks = 8, Signals = 32 };
            long size = World.Bytes(limits);
            storage = NativeMemory.AllocZeroed((nuint)size);
            if (!World.TryCreate(storage, size, limits, start, out Value) || !Value.Join(0, 1) || !Value.Join(1, 1))
            {
                NativeMemory.Free(storage);
                throw new InvalidOperationException("world creation failed");
            }
        }

        public void Dispose() => NativeMemory.Free(storage);
    }

    static Rule Check(uint id, int slot, int priority, int action, int group = 0, bool consume = false)
        => new Rule { Route = -1, Slot = slot, Id = id, Priority = priority, FirstStep = action,
            StepCount = 1, Group = group, Fire = Fire.EachMatch, Consume = consume ? (byte)1 : (byte)0 };

    static InputEvent Pulse(ushort seat, ushort action)
        => new InputEvent { Seat = seat, Generation = 1, Value = new Sample { Action = action, Phase = Phase.Pulse } };

    static Rule[] LocalRules(Rule[] rules, int routes)
    {
        var result = new List<Rule>();
        foreach (Rule rule in rules)
        {
            if (rule.Route != -1) { result.Add(rule); continue; }
            for (int route = 0; route < routes; route++)
            {
                Rule copy = rule;
                copy.Route = route;
                result.Add(copy);
            }
        }
        return result.ToArray();
    }

    static Status Run(ref World w, Rule[] rules, InputEvent[] inputs, Window[] windows, Block[] blocks)
    {
        Step* steps = stackalloc Step[3] { Step.Pulse(0), Step.Pulse(1), Step.Pulse(2) };
        fixed (Rule* checks = rules)
        fixed (InputEvent* events = inputs)
        fixed (Window* active = windows)
        fixed (Block* gates = blocks)
            return w.Advance(new Frame { Rules = checks, RuleCount = rules.Length, Steps = steps, StepCount = 3,
                Inputs = events, InputCount = inputs.Length, Windows = active, WindowCount = windows.Length,
                Blocks = gates, BlockCount = blocks.Length });
    }

    static byte[] Image(ref World w)
    {
        byte[] image = new byte[checked((int)w.SnapshotBytes)];
        fixed (byte* p = image) Assert.True(w.Capture(p, image.Length, 26));
        return image;
    }

    static void Restore(ref World w, byte[] image)
    {
        fixed (byte* p = image) Assert.True(w.Restore(p, image.Length, 26));
    }

    static (int Route, uint Id, uint Activation)[] Signals(ref World w)
    {
        var result = new (int, uint, uint)[w.SignalCount];
        for (int i = 0; i < result.Length; i++)
        {
            Signal s = w.Signals[i];
            Assert.Equal((uint)i, s.Order);
            Assert.Equal(w.Tick - 1, s.Tick);
            result[i] = (s.Route, s.Id, s.Activation);
        }
        return result;
    }

    static void Same(ref World a, ref World b)
    {
        Assert.Equal(a.Tick, b.Tick);
        Assert.Equal(a.Digest(), b.Digest());
        Assert.Equal(Image(ref a), Image(ref b));
        Assert.Equal(a.SignalCount, b.SignalCount);
        for (int i = 0; i < a.SignalCount; i++)
        {
            Signal x = a.Signals[i], y = b.Signals[i];
            Assert.Equal(x, y);
        }
    }

    static void Match(ref World a, ref World b, Rule[] rules, InputEvent[] inputs,
        Window[] windows, Block[] blocks, params (int Route, uint Id, uint Activation)[] expected)
    {
        Assert.Equal(Status.Ok, Run(ref a, rules, inputs, windows, blocks));
        Assert.Equal(Status.Ok, Run(ref b, LocalRules(rules, b.Limits.Routes), inputs, windows, blocks));
        Assert.Equal(expected, Signals(ref a));
        Same(ref a, ref b);
    }

    static void Bind(ref World w, int route, ushort seat)
        => Assert.True(w.Bind(route, seat, 1, (uint)(100 + route), 9));

    static void UnchangedAfterFailure(ref World w, Rule[] rules, Status expected, Block[] blocks = null)
    {
        byte[] before = Image(ref w);
        ulong digest = w.Digest();
        Assert.Equal(expected, Run(ref w, rules, [], [], blocks ?? []));
        Assert.Equal(0, w.SignalCount);
        Assert.Equal(digest, w.Digest());
        Assert.Equal(before, Image(ref w));
    }

    [Theory]
    [InlineData(false, false, 0L)]
    [InlineData(true, false, long.MaxValue - 6)]
    [InlineData(false, true, long.MaxValue - 6)]
    [InlineData(true, true, 0L)]
    public void GlobalPrefixAndMixedSuffixMatchExplicitRoutesAcrossReplayAndRebind(bool reverse, bool windowed, long start)
    {
        using var left = new Arena(4, start);
        using var right = new Arena(4, start);
        ref World a = ref left.Value;
        ref World b = ref right.Value;
        Bind(ref a, 1, 0); Bind(ref b, 1, 0);
        Bind(ref a, 3, 1); Bind(ref b, 3, 1);

        Rule ungrouped = Check(20, 2, 1, 0);
        Rule winner = Check(10, 0, -1, 1, 7);
        Rule loser = Check(11, 1, 0, 0, 7);
        Rule[] common = [ungrouped, winner, loser];
        if (reverse) Array.Reverse(common);
        Match(ref a, ref b, common, [Pulse(0, 0), Pulse(0, 1), Pulse(1, 0)], [], [],
            (1, 10u, 0u), (1, 20u, 0u), (3, 11u, 0u), (3, 20u, 0u));

        Rule special = Check(30, 3, 0, 2);
        special.Route = windowed ? -1 : 1;
        special.Window = windowed ? 10u : 0u;
        special.Activation = windowed ? 0u : 91u;
        special.End = windowed ? 1 : 0;
        Rule[] mixed = [ungrouped, winner, special, loser, Check(40, 4, 2, 2)];
        if (reverse) Array.Reverse(mixed);
        Window[] windows = windowed
            ? [new Window { Route = 1, Id = 10, Start = start + 1, Activation = 91 },
               new Window { Route = 3, Id = 10, Start = start, Activation = 92 }] : [];
        Rule duplicate = common[0];
        duplicate.Route = 3;
        duplicate.Id = 99;
        Rule invalid = duplicate;
        invalid.Slot = a.Limits.Rules;
        UnchangedAfterFailure(ref a, [common[0], common[1], duplicate, invalid], Status.AmbiguousBinding);
        UnchangedAfterFailure(ref b, [common[0], common[1], duplicate, invalid], Status.AmbiguousBinding);
        Same(ref a, ref b);

        Block tied = new Block { Route = 3, Slot = 0, Kind = BlockKind.Provide, Value = Sample.Button(2, true) };
        Block conflicting = tied;
        conflicting.Value = Sample.Button(2, false);
        UnchangedAfterFailure(ref a, common, Status.AmbiguousBinding, [tied, conflicting]);
        UnchangedAfterFailure(ref b, LocalRules(common, b.Limits.Routes), Status.AmbiguousBinding, [tied, conflicting]);
        Same(ref a, ref b);

        byte[] saved = Image(ref a);
        byte[] first = [];
        for (int pass = 0; pass < 2; pass++)
        {
            if (pass != 0) { Restore(ref a, saved); Restore(ref b, saved); }
            Match(ref a, ref b, mixed, [Pulse(0, 0), Pulse(0, 2), Pulse(1, 1), Pulse(1, 2)], windows, [],
                (1, 11u, 0u), (1, 30u, 91u), (1, 20u, 0u), (1, 40u, 0u),
                (3, 10u, 0u), (3, 40u, 0u));
            if (pass == 0) first = Image(ref a);
            else Assert.Equal(first, Image(ref a));
        }

        Assert.True(a.Unbind(1)); Assert.True(b.Unbind(1));
        Bind(ref a, 2, 0); Bind(ref b, 2, 0);
        Match(ref a, ref b, common, [Pulse(0, 0), Pulse(1, 0)], [], [],
            (2, 11u, 0u), (2, 20u, 0u), (3, 11u, 0u), (3, 20u, 0u));

        Assert.True(a.Unbind(2)); Assert.True(b.Unbind(2));
        Assert.True(a.Unbind(3)); Assert.True(b.Unbind(3));
        UnchangedAfterFailure(ref a, [common[0], common[0], invalid], Status.InvalidRule);
        UnchangedAfterFailure(ref b, [common[0], common[0], invalid], Status.InvalidRule);
        Match(ref a, ref b, [common[0], common[0]], [], [], []);
    }

    [Fact]
    public void SharedOrderingLeavesGroupWinsMasksAndConsumptionLocalToEachRoute()
    {
        using var left = new Arena(6, 0);
        using var right = new Arena(6, 0);
        ref World a = ref left.Value;
        ref World b = ref right.Value;
        foreach (int route in new[] { 1, 3, 5 }) { Bind(ref a, route, 0); Bind(ref b, route, 0); }
        Rule[] rules = [Check(2, 1, 0, 1, 7, true), Check(1, 0, 0, 0, 7, true), Check(3, 2, 1, 1)];
        Block[] blocks = [new Block { Route = 1, Action = 0, Kind = BlockKind.Block },
            new Block { Route = 3, Action = 1, Kind = BlockKind.Block }];
        Match(ref a, ref b, rules, [Pulse(0, 0), Pulse(0, 1)], [], blocks,
            (1, 2u, 0u), (3, 1u, 0u), (5, 1u, 0u), (5, 3u, 0u));
        Assert.Equal(1, a.HistoryCount(1));
        Assert.Equal(1, a.HistoryCount(3));
        Assert.Equal(2, a.HistoryCount(5));
        Assert.True(a.TryHistory(1, 0, out HistoryEvent one));
        Assert.True(a.TryHistory(3, 0, out HistoryEvent three));
        Assert.True(a.TryHistory(5, 0, out HistoryEvent fiveFirst));
        Assert.True(a.TryHistory(5, 1, out HistoryEvent fiveSecond));
        Assert.Equal((1, 1), ((int)one.Value.Action, (int)one.Consumed));
        Assert.Equal((0, 1), ((int)three.Value.Action, (int)three.Consumed));
        Assert.Equal((0, 1), ((int)fiveFirst.Value.Action, (int)fiveFirst.Consumed));
        Assert.Equal((1, 0), ((int)fiveSecond.Value.Action, (int)fiveSecond.Consumed));
    }
}
