using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Inp;
using Inp.Timeline;
using Tl;
using Tl.Gen.Tlb;
using InputWorld = Inp.World;
using InputFrame = Inp.Frame;
using InputStep = Inp.Step;
using Rule = Inp.Rule;
using Block = Inp.Block;
using Window = Inp.Window;
using Sample = Inp.Sample;
using Signal = Inp.Signal;
using HistoryEvent = Inp.HistoryEvent;
using InputEvent = Inp.InputEvent;
using Config = Inp.Config;
using Outcome = Inp.Outcome;
using Status = Inp.Status;
using Fire = Inp.Fire;
using Phase = Inp.Phase;
using BlockKind = Inp.BlockKind;

static unsafe class Program
{
    const ulong Schema = 75;
    const uint OldWindow = 10, NewWindow = 20, Winner = 101, Loser = 202, Fresh = 303;

    static void Need(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static byte[] Library()
    {
        var timelines = new List<TypedTimeline>();
        foreach (var id in new[] { OldWindow, NewWindow })
        {
            var timeline = new TypedTimeline { Name = id == OldWindow ? "t1" : "t2", Duration = 6 };
            var track = new TypedTrack { Type = typeof(TlNoSettings<InputWindowClip>) };
            var clip = new InputWindowClip { Window = id };
            var data = MemoryMarshal.AsBytes(new ReadOnlySpan<InputWindowClip>(in clip)).ToArray();
            track.Clips.Add(new TypedClip { Type = typeof(InputWindowClip), Start = 1, End = 5, Data = data });
            timeline.Tracks.Add(track);
            timelines.Add(timeline);
        }
        var kinds = LibraryBake.Kinds(new[] { typeof(InputWindowTrack).Assembly });
        var manifest = LibraryBake.Manifest(timelines.Select(t => t.Name!).ToList(), new List<string>(), 60);
        var parts = new List<LibraryPart>();
        foreach (var timeline in timelines)
        {
            var tlb = LibraryBake.BakeTyped(timeline, manifest);
            parts.Add(new LibraryPart { Name = timeline.Name!, Tlb = tlb,
                Kinds = LibraryBake.KindPayload(timeline.Name!, tlb, kinds),
                Next = (ushort)LibraryAssembler.NextOf(tlb) });
        }
        return LibraryAssembler.Assemble(parts, 60, LibrarySettings.Default);
    }

    sealed class Gates
    {
        public readonly string CaseName;
        public string Pass = "setup";
        public Window[] Current = Array.Empty<Window>();
        public Gates(string caseName) => CaseName = caseName;

        public void Update(TimelineWorld tl, PlaybackTable players, Events<WindowVisit> visits,
            long nextInput, uint expectedId, bool enter, long start, uint activation)
        {
            Need(visits.Count == 0, "previous event stream was not drained");
            tl.ApplyRequests(players);
            tl.Advance(players);
            new Tl.Generated.TlAuto_Inp_Tl_GroupProbe { WindowVisit = visits.Writer }.Run(tl, players);
            Need(visits.Dropped == 0, "event dropped");
            var records = visits.Drain();
            Need(records.Length == (expectedId == 0 ? 0 : 1), "wrong generated active visit count");
            var output = new Window[2];
            int count = 0;
            fixed (Window* before = Current)
            fixed (Window* after = output)
                foreach (var record in records)
                {
                    Need(record.Entity.Index == 0 && record.Slot == 0, "wrong playback owner");
                    Need(record.Value.Window == expectedId &&
                        record.Value.Enter == (enter ? (byte)1 : (byte)0), "wrong generated window/entry");
                    Need(WindowSchedule.Visit(before, Current.Length, after, output.Length, ref count,
                        nextInput, 0, record.Value), "schedule refused real generated visit");
                }
            Need(count == records.Length, "wrong gate census");
            if (expectedId != 0)
            {
                var gate = output[0];
                Need(gate.Route == 0 && gate.Id == expectedId &&
                    gate.Start == start && gate.Activation == activation, "wrong derived gate identity");
            }
            Current = output.AsSpan(0, count).ToArray();
            if (count == 0)
                Console.WriteLine($"INP26_TL_GATE case={CaseName} pass={Pass} next={nextInput} count=0");
            else
            {
                var gate = Current[0];
                var record = records[0];
                Console.WriteLine($"INP26_TL_GATE case={CaseName} pass={Pass} next={nextInput} count={count} row={record.Entity.Index} slot={record.Slot} route={gate.Route} id={gate.Id} enter={record.Value.Enter} start={gate.Start} activation={gate.Activation}");
            }
        }
    }

    static Rule MakeRule(uint id, int slot, int group, int priority, uint window, int first,
        int count, int lookback, bool consume) => new Rule
    {
        Route = 0, Slot = slot, Id = id, Group = group, Priority = priority, Window = window,
        Start = 0, End = 4, FirstStep = first, StepCount = count, Lookback = lookback,
        Fire = Fire.EachMatch, Consume = consume ? (byte)1 : (byte)0
    };

    static Sample Button(bool down)
    {
        Sample value = Sample.Button(0, down);
        value.Contact = 17;
        return value;
    }

    static Sample Pulse() => new Sample { Action = 1, Phase = Phase.Pulse, Contact = 31 };

    static Signal[] Advance(ref InputWorld input, Gates gates, Rule[] rules, InputStep[] steps,
        Block[] blocks, Sample? value = null)
    {
        var inputs = value.HasValue
            ? new[] { new InputEvent { Seat = 0, Generation = 1, Value = value.Value } }
            : Array.Empty<InputEvent>();
        long at = input.Tick;
        fixed (InputEvent* e = inputs)
        fixed (Rule* r = rules)
        fixed (InputStep* s = steps)
        fixed (Block* b = blocks)
        fixed (Window* w = gates.Current)
        {
            var frame = new InputFrame
            {
                Inputs = e, InputCount = inputs.Length,
                Rules = r, RuleCount = rules.Length, Steps = s, StepCount = steps.Length,
                Blocks = b, BlockCount = blocks.Length, Windows = w, WindowCount = gates.Current.Length
            };
            Need(input.Advance(frame) == Status.Ok, "input step refused");
        }
        Need(input.Tick == at + 1, "input clock diverged");
        var observed = new ReadOnlySpan<Signal>(input.Signals, input.SignalCount).ToArray();
        Console.WriteLine($"INP26_TL_STEP case={gates.CaseName} pass={gates.Pass} tick={at} count={observed.Length}");
        foreach (var signal in observed)
            Console.WriteLine($"INP26_TL_SIGNAL case={gates.CaseName} pass={gates.Pass} tick={signal.Tick} route={signal.Route} slot={signal.Slot} id={signal.Id} activation={signal.Activation} target={signal.Target} targetGeneration={signal.TargetGeneration} seat={signal.Seat} generation={signal.Generation} order={signal.Order} action={signal.Value.Action} phase={signal.Value.Phase} contact={signal.Value.Contact} outcome={signal.Outcome} argument={signal.Argument}");
        return observed;
    }

    static void One(Signal[] signals, uint id, int slot, long tick, uint activation, Sample sample)
    {
        Need(signals.Length == 1, "expected one signal");
        var s = signals[0];
        Need(s.Id == id && s.Slot == slot && s.Tick == tick && s.Activation == activation &&
            s.Route == 0 && s.Target == 42 && s.TargetGeneration == 7 &&
            s.Seat == 0 && s.Generation == 1 && s.Order == 0 && s.Outcome == Outcome.Action &&
            s.Argument == 0 && s.Value.Equals(sample), "wrong signal");
    }

    static void ReleaseHistory(ref InputWorld input, bool consumed)
    {
        int found = 0;
        for (int i = 0; i < input.HistoryCount(0); i++)
        {
            Need(input.TryHistory(0, i, out HistoryEvent item), "history unavailable");
            if (item.Tick != 1 || item.Value.Action != 0 || item.Value.Phase != Phase.Up) continue;
            Need(item.Value.Contact == 17 && item.HeldSince == 0 &&
                item.Consumed == (consumed ? (byte)1 : (byte)0), "old release changed");
            found++;
        }
        Need(found == 1, "old release is not unique");
    }

    static byte[] Image(ref InputWorld input)
    {
        int bytes = checked((int)input.SnapshotBytes);
        void* data = NativeMemory.AllocZeroed((nuint)bytes);
        try
        {
            Need(((nuint)data & 7) == 0 && input.Capture(data, bytes, Schema), "capture refused");
            return new ReadOnlySpan<byte>(data, bytes).ToArray();
        }
        finally { NativeMemory.Free(data); }
    }

    static void Restore(ref InputWorld input, byte[] image)
    {
        void* data = NativeMemory.Alloc((nuint)image.Length);
        try
        {
            Need(((nuint)data & 7) == 0, "restore alignment");
            image.AsSpan().CopyTo(new Span<byte>(data, image.Length));
            Need(input.Restore(data, image.Length, Schema), "restore refused");
        }
        finally { NativeMemory.Free(data); }
    }

    static (bool Fresh, ulong Digest, byte[] Image) Continue(ref InputWorld input,
        TimelineWorld tl, PlaybackTable players, Events<WindowVisit> visits, Gates gates,
        Rule[] rules, InputStep[] steps, Block[] blocks, int newSlot, bool consumed)
    {
        Need(input.Tick == 3 && gates.Current.Length == 1 &&
            gates.Current[0].Id == OldWindow && gates.Current[0].Start == 2 &&
            gates.Current[0].Activation == 3, "checkpoint gate not continuous");
        Need(Advance(ref input, gates, rules, steps, blocks).Length == 0,
            "losing check fired during continuous group loss");
        players.StopAll(0);
        gates.Update(tl, players, visits, input.Tick, 0, false, 0, 0);
        Need(input.Tick == 4 && gates.Current.Length == 0, "gate did not close");
        Need(Advance(ref input, gates, rules, steps, blocks).Length == 0, "gap emitted a signal");
        players.Start(0, 2);
        gates.Update(tl, players, visits, input.Tick, NewWindow, true, 5, 6);
        Need(input.Tick == 5, "new gate not one tick delayed");
        var signals = Advance(ref input, gates, rules, steps, blocks);
        bool hit = signals.Length != 0;
        if (hit) One(signals, Fresh, newSlot, 5, 6, Button(false));
        ReleaseHistory(ref input, consumed);
        gates.Update(tl, players, visits, input.Tick, NewWindow, false, 5, 6);
        Need(Advance(ref input, gates, rules, steps, blocks).Length == 0,
            "fresh rule duplicated the old release");
        ReleaseHistory(ref input, consumed);
        return (hit, input.Digest(), Image(ref input));
    }

    static bool Case(byte[] library, string name, bool reuse, bool consumed, bool reset)
    {
        var limits = new Config { Seats = 1, Routes = 1, Actions = 2,
            History = 16, HistoryTicks = 8, Rules = 3, Signals = 2 };
        long bytes = InputWorld.Bytes(limits);
        Need(bytes > 0, "invalid input size");
        void* memory = NativeMemory.AllocZeroed((nuint)bytes);
        try
        {
            Need(InputWorld.TryCreate(memory, bytes, limits, 0, out var input), "input world");
            Need(input.Join(0, 1) && input.Bind(0, 0, 1, 42, 7), "binding");
            using var tl = new TimelineWorld(library);
            using var players = new PlaybackTable(1, 1);
            using var visits = new Events<WindowVisit>(8);
            using var playback = new PlaybackImage();
            var gates = new Gates(name);
            int newSlot = reuse ? 1 : 2;
            var steps = new[] { InputStep.Release(0, 1), InputStep.Pulse(1), InputStep.Release(0, 1) };
            var rules = new[] {
                MakeRule(Winner, 0, 7, -2, OldWindow, consumed ? 0 : 1, consumed ? 2 : 1, consumed ? 2 : 0, consumed),
                MakeRule(Loser, 1, 7, 0, OldWindow, 2, 1, 6, false),
                MakeRule(Fresh, newSlot, 9, 0, NewWindow, 2, 1, 6, false)
            };
            var blocks = reset ? new[] { new Block { Route = 0, Slot = newSlot, Action = -1,
                Kind = BlockKind.Reset, Start = 5, End = 6 } } : Array.Empty<Block>();

            Need(Advance(ref input, gates, rules, steps, blocks, Button(true)).Length == 0, "early down matched");
            gates.Update(tl, players, visits, input.Tick, 0, false, 0, 0);
            Need(Advance(ref input, gates, rules, steps, blocks, Button(false)).Length == 0, "early up matched");
            ReleaseHistory(ref input, false);
            players.Start(0, 1);
            gates.Update(tl, players, visits, input.Tick, OldWindow, true, 2, 3);
            One(Advance(ref input, gates, rules, steps, blocks, Pulse()), Winner, 0, 2, 3, Pulse());
            ReleaseHistory(ref input, consumed);
            gates.Update(tl, players, visits, input.Tick, OldWindow, false, 2, 3);

            byte[] saved = Image(ref input);
            Window[] savedGates = (Window[])gates.Current.Clone();
            var savedTick = players.TickOf(0, 1);
            players.Save(playback);
            gates.Pass = "first";
            var original = Continue(ref input, tl, players, visits, gates, rules, steps, blocks, newSlot, consumed);

            Restore(ref input, saved);
            players.Restore(playback);
            gates.Current = (Window[])savedGates.Clone();
            Need(players.TickOf(0, 1) == savedTick && visits.Count == 0 && visits.Dropped == 0,
                "playback restore or pending event boundary differs");
            Need(Image(ref input).AsSpan().SequenceEqual(saved), "input checkpoint differs");
            gates.Pass = "replay";
            Console.WriteLine($"INP26_TL_RESTORE case={name} tick={input.Tick} playback={players.TickOf(0, 1)} pending={visits.Count} id={gates.Current[0].Id} start={gates.Current[0].Start} activation={gates.Current[0].Activation}");
            var replay = Continue(ref input, tl, players, visits, gates, rules, steps, blocks, newSlot, consumed);
            Need(original.Fresh == replay.Fresh && original.Digest == replay.Digest &&
                original.Image.AsSpan().SequenceEqual(replay.Image), "joint replay differs");

            bool expected = !consumed && !reset;
            Console.WriteLine($"INP26_TL_GENERATED case={name} first={original.Fresh} replay={replay.Fresh} expected={expected} digest={original.Digest:x16}");
            return original.Fresh == expected;
        }
        finally { NativeMemory.Free(memory); }
    }

    static int Main()
    {
        var library = Library();
        int good = 0;
        if (Case(library, "reuse", true, false, false)) good++;
        if (Case(library, "separate", false, false, false)) good++;
        if (Case(library, "consumed", true, true, false)) good++;
        if (Case(library, "reset", true, false, true)) good++;
        Console.WriteLine($"INP26_TL_GENERATED_TOTAL {good}/4");
        return good == 4 ? 0 : 1;
    }
}
