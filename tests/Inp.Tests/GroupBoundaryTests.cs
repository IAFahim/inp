using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Inp;
using Inp.Export;
using Xunit;

namespace Inp.Tests;

public unsafe class GroupBoundaryTests
{
    [Fact]
    public void SeparateWindowGroupsDoNotShareDiscardedPrefixesWhenReusingSlots()
    {
        foreach (var scenario in Cases())
        {
            var observed = Run(scenario);
            Assert.True((observed.Count == 1) == scenario.Expected, scenario.Name);
        }
    }

    internal readonly record struct Scenario(string Name, bool Reuse, bool Win, int ResetAt, bool ActiveAtOne,
        bool Consumed, int NewAt, bool Reverse, Fire Fire, long Start, int HistoryTicks, bool ContinueOld,
        bool Expected);
    internal static IEnumerable<Scenario> Cases()
    {
        foreach (Fire fire in new[] { Fire.Once, Fire.EachMatch, Fire.OnRise })
        foreach (bool reverse in new[] { false, true })
        {
            yield return new($"cross-group-reuse-{fire}-{reverse}", true, true, -1, false, false, 3, reverse, fire, 0, 32, false, true);
            yield return new($"separate-slot-{fire}-{reverse}", false, true, -1, false, false, 3, reverse, fire, 0, 32, false, true);
            yield return new($"no-loss-{fire}-{reverse}", true, false, -1, false, false, 3, reverse, fire, 0, 32, false, true);
            yield return new($"inactive-reset-post-release-{fire}-{reverse}", true, true, 1, false, false, 3, reverse, fire, 0, 32, false, true);
            yield return new($"active-reset-post-release-{fire}-{reverse}", true, true, 1, true, false, 3, reverse, fire, 0, 32, false, true);
            yield return new($"active-reset-pre-release-{fire}-{reverse}", true, true, 2, true, false, 3, reverse, fire, 0, 32, false, false);
            yield return new($"consumed-{fire}-{reverse}", true, true, -1, false, true, 3, reverse, fire, 0, 32, false, false);
            yield return new($"activation-gap-{fire}-{reverse}", true, true, -1, false, false, 5, reverse, fire, 0, 32, false, true);
            yield return new($"large-tick-large-history-{fire}-{reverse}", true, true, -1, false, false, 3, reverse, fire, long.MaxValue - 8, int.MaxValue, false, true);
        }
        // Continuous old grouped rule must not use the release discarded by the winning old alternative.
        foreach (bool reverse in new[] { false, true })
            yield return new($"continuous-old-{reverse}", true, true, -1, false, false, 3, reverse, Fire.OnRise, 0, 32, true, false);
    }

    internal readonly record struct Observation(int Count, long Tick, uint Id, int Slot, uint Activation, uint Order, ushort Action, Phase Phase, ulong Digest, bool ReleaseConsumed);
    internal static Observation Run(Scenario s)
    {
        InputDocument.Check Check(uint id, string name, int slot, int group, int priority, uint window,
            int first, int lookback, Fire fire, long end, bool consume = false)
            => new() { Name = name, Rule = new Rule { Id = id, Slot = slot, Route = 0, Group = group, Priority = priority,
                Window = window, FirstStep = first, StepCount = 1, Lookback = lookback, Fire = fire, End = end, Consume = consume ? (byte)1 : (byte)0 } };
        int oldStart = s.ActiveAtOne ? 1 : 2;
        int oldSlot = 1, newSlot = s.Reuse ? 1 : 2;
        long oldEnd = s.ContinueOld ? 0 : 3 - oldStart;
        var doc = new InputDocument {
            Version = 1, Limits = new Config { Seats = 1, Routes = 1, Actions = 2, History = 16, HistoryTicks = s.HistoryTicks, Rules = 3, Signals = 8 },
            QueueCapacity = 32, Routes = [new InputDocument.Route { RouteIndex = 0, Seat = 0, Generation = 1, Target = 42, TargetGeneration = 7 }],
            Steps = [s.Consumed ? Step.Release(0, 1) : Step.Pulse(1), Step.Release(0, 1), Step.Release(0, 1)],
            Checks = [Check(101, "Prior winner", 0, 7, -1, 10, 0, s.Consumed ? 1 : 0, Fire.EachMatch, oldEnd, s.Consumed),
                      Check(202, "Prior alternative", oldSlot, 7, 0, 10, 1, 2, Fire.OnRise, oldEnd),
                      Check(303, "New activation charged release", newSlot, 9, 0, 20, 2, s.NewAt + 2, s.Fire, 2)],
            Blocks = s.ResetAt < 0 ? [] : [new Block { Kind = BlockKind.Reset, Route = 0, Slot = 1, Action = -1, Start = s.Start + s.ResetAt, End = s.Start + s.ResetAt + 1 }],
            Bindings = []
        };
        if (s.Reverse) Array.Reverse(doc.Checks);
        var opts = new JsonSerializerOptions { IncludeFields = true };
        doc = JsonSerializer.Deserialize<InputDocument>(JsonSerializer.Serialize(doc, opts), opts)!;
        long size = World.Bytes(doc.Limits); void* storage = NativeMemory.Alloc((nuint)size);
        if (!World.TryCreate(storage, size, doc.Limits, s.Start, out World world)) throw new Exception("create");
        void* snapshot = NativeMemory.Alloc((nuint)world.SnapshotBytes);
        try {
            foreach (var route in doc.Routes)
            {
                if (!world.Join(route.Seat, route.Generation) || !world.Bind(route.RouteIndex, route.Seat, route.Generation, route.Target, route.TargetGeneration)) throw new Exception("bind");
            }
            Rule[] checks = doc.Checks.Select(x => x.Rule).ToArray();
            var old = new Window { Route = 0, Id = 10, Start = s.Start + oldStart, Activation = 91 };
            var newer = new Window { Route = 0, Id = 20, Start = s.Start + s.NewAt, Activation = 92 };
            InputEvent[] input = [new() { Seat = 0, Generation = 1, Value = Sample.Button(0, true) }];
            Window[] windows = new Window[2];
            Observation outcome = default;
            fixed (Rule* rules = checks)
            fixed (Step* steps = doc.Steps)
            fixed (Block* blocks = doc.Blocks)
            fixed (InputEvent* events = input)
            fixed (Window* active = windows)
            {
                Frame frame = new() { Rules = rules, RuleCount = checks.Length, Steps = steps, StepCount = doc.Steps.Length,
                    Blocks = blocks, BlockCount = doc.Blocks.Length, Inputs = events, Windows = active };
                for (int i = 0; i < s.NewAt; i++)
                {
                    frame.WindowCount = 0;
                    if (i >= oldStart && (i <= 2 || s.ContinueOld)) { windows[0] = old; frame.WindowCount = 1; }
                    frame.InputCount = (i == 0 || i == 1 || (i == 2 && s.Win)) ? 1 : 0;
                    input[0].Value = i == 0 ? Sample.Button(0, true) : i == 1 ? Sample.Button(0, false) : new Sample { Action = 1, Phase = Phase.Pulse };
                    if (world.Advance(frame) != Status.Ok) throw new Exception($"preparatory status {i}");
                    if (i == 2 && s.Win && (world.SignalCount == 0 || world.Signals[0].Id != 101)) throw new Exception("winner missing");
                }
                if (!world.Capture(snapshot, world.SnapshotBytes, 123)) throw new Exception("capture");
                for (int pass = 0; pass < 2; pass++)
                {
                    if (pass != 0 && !world.Restore(snapshot, world.SnapshotBytes, 123)) throw new Exception("restore");
                    windows[0] = old;
                    windows[1] = newer;
                    frame.WindowCount = s.ContinueOld ? 1 : 2;
                    frame.InputCount = 0;
                    if (world.Advance(frame) != Status.Ok) throw new Exception("boundary status");
                    int count = world.SignalCount;
                    Signal signal = count == 0 ? default : world.Signals[0];
                    bool consumed = false; bool releaseFound = false;
                    for (int h = 0; h < world.HistoryCount(0); h++)
                    {
                        if (!world.TryHistory(0, h, out var e)) throw new Exception("history");
                        if (e.Value.Action == 0 && e.Value.Phase == Phase.Up) { releaseFound = true; consumed = e.Consumed != 0; }
                    }
                    if (!releaseFound || consumed != s.Consumed) throw new Exception("release history missing or altered");
                    if (count != 0 && (count != 1 || signal.Id != 303 || signal.Slot != newSlot || signal.Activation != 92 ||
                        signal.Tick != s.Start+s.NewAt || signal.Target != 42 || signal.TargetGeneration != 7 || signal.Order != 0 || signal.Value.Phase != Phase.Up || signal.Value.Action != 0))
                        throw new Exception($"bad signal {count}/{signal.Id}/{signal.Tick}/{signal.Activation}");
                    var o = new Observation(count, signal.Tick, signal.Id, signal.Slot, signal.Activation, signal.Order, signal.Value.Action, signal.Value.Phase, world.Digest(), consumed);
                    if (pass == 0) outcome = o;
                    else if (o != outcome) throw new Exception("capture replay unequal");
                }
                if (world.Advance(frame) != Status.Ok || world.SignalCount != 0) throw new Exception("continuous activation duplicated");
            }
            return outcome;
        } finally { NativeMemory.Free(snapshot); NativeMemory.Free(storage); }
    }
}
