using Bond;
using Bond.Gen;
using Bond.Integration.Tests;
using Inp;
using Sv.Bond;
using Sv.Host;
using Sv.Kernels.Lego;
using Sv.Rules.Emit;
using Tl;
using World = Inp.World;
using Outcome = Inp.Outcome;
using Frame = Inp.Frame;
using Step = Inp.Step;

static unsafe class Program
{
    const ushort HitButton = 0;
    const uint End = 10;
    const int Window = 16;

    static void Main()
    {
        string root = AppContext.BaseDirectory;
        var compiled = PackEmitter.Compile(PackEmitter.ReadFolder(Path.Combine(root, "lego")));
        Require(compiled.Diagnostics.Errors == 0 && compiled.Plan != null, "Lego pack failed to compile");
        var config = BondPackConfig.Parse(File.ReadAllText(Path.Combine(root, "speak.bond.json")));
        using var tables = LiveTables.Build(compiled.Plan, config);
        var bond = BondLoop.Create(BondConfig.Default, tables.Tables);
        try
        {
            using var simulation = new FrameLoop<HostKernels>(HostPack.From(compiled.Plan),
                new Sv.Host.HostOptions { EntityCapacity = 64, Workers = 1, FramesPerEpoch = 2 });
            using var timelines = new TimelineWorld(TestArenaHelper.BuildMinimalLibrary(1, 120));
            using var players = new PlaybackTable(64, 2);
            using var playback = new TlBridgeState(timelines, players, trackedEntities: 64, snapshotWindow: Window);
            using var driver = new BondDriver<HostKernels, NoHostOpHandler>(bond, simulation);
            driver.AddBridge(new TlHostBridge(playback));
            int first = simulation.Spawn(0);
            int second = simulation.Spawn(0);
            Require(first >= 0 && second >= 0 && first != second, "Cannot spawn the two units");
            Arm(bond, tables);

            var limits = new Config
            {
                Seats = 1, Actions = 2, Routes = 2, History = 8, HistoryTicks = 8, Rules = 1, Signals = 2
            };
            long bytes = World.Bytes(limits);
            byte* memory = stackalloc byte[checked((int)bytes)];
            Require(World.TryCreate(memory, bytes, limits, 0, out World input), "Input memory");
            Require(input.Join(0, 7) && input.Bind(0, 0, 7, (uint)first, 1) &&
                input.Bind(1, 0, 7, (uint)second, 1), "Input routes");

            long tapeBytes = NetTape.Bytes(limits.Seats, Window, 2);
            byte* tapeMemory = stackalloc byte[checked((int)tapeBytes)];
            Require(NetTape.TryCreate(tapeMemory, tapeBytes, limits.Seats, Window, 2,
                41, tables.Output.PackHash, 0, out var tape, limits.Actions), "Input tape");
            long imageBytes = Checkpoints.Bytes(input, Window);
            byte* images = stackalloc byte[checked((int)imageBytes)];
            Require(Checkpoints.TryCreate(input, Window, images, imageBytes, tables.Output.PackHash,
                out var checkpoints), "Input checkpoints");

            var bridge = new InputBridge(input, tape, checkpoints);
            driver.AddBridge(bridge);
            var header = new NetHeader { Session = 41, Schema = tables.Output.PackHash, Tick = 2, Generation = 7 };
            Sample a = Sample.Button(0, true);
            Require(tape.Submit(header, &a, 1) == NetResult.Ok, "Submit A");
            while (bond.NextFrame < End) driver.Tick();
            int initialPower = simulation.Read(first, (int)Stat.Power);
            Require(simulation.Read(second, (int)Stat.Power) == initialPower, "Initial power differs");
            var predicted = Inspect(initialPower, false);

            header.Tick = 5;
            Sample b = Sample.Button(1, true);
            byte* packet = stackalloc byte[NetCodec.HeaderBytes + NetCodec.SampleBytes];
            Require(NetCodec.Write(header, &b, 1, packet, NetCodec.Bytes(1), out int length) == NetResult.Ok,
                "Encode late B");
            Require(tape.Receive(packet, length, 0, 7) == NetResult.Ok, "Receive late B");
            Require(tape.Receive(packet, length, 0, 7) == NetResult.Duplicate, "Duplicate B");
            ReplayCorrection();
            var corrected = Inspect(initialPower + 7, true);

            header.Revision++;
            Require(tape.Submit(header, null, 0) == NetResult.Ok, "Remove B");
            ReplayCorrection();
            Require(Inspect(initialPower, false) == predicted, "Removing B left stale effects");

            header.Revision++;
            Require(tape.Submit(header, &b, 1) == NetResult.Ok, "Restore B");
            ReplayCorrection();
            Require(Inspect(initialPower + 7, true) == corrected, "Replayed state differs");
            Console.WriteLine($"PASS two units, A@2 B@5, power {initialPower} -> {initialPower + 7}, " +
                $"timeline 1 at tick {corrected.ClipTick}, corrected replay matched inp, sv, Bond and tl");

            void ReplayCorrection()
            {
                Require(tape.DirtyFrom == 5 && tape.Head == End, "Expected a correction at tick 5");
                bool replayed = driver.RewindAndReplay((uint)tape.DirtyFrom, End, out uint restored);
                Require(replayed && restored == 4, driver.RefusedBy ?? "Expected the sv epoch beginning at tick 4");
            }

            (ulong Input, ulong Sv, ulong Bond, uint ClipTick) Inspect(int power, bool playing)
            {
                Require(bridge.Tick == End && tape.Head == End && simulation.Frame == End &&
                    bond.NextFrame == End && tape.DirtyFrom == long.MaxValue, "Simulation clocks diverged");
                Require(driver.LastApply == FrameResult.Ok && driver.LastObserve == FrameResult.Ok &&
                    driver.UntakenOps == 0 && bond.Stats.DerivedDropped == 0 &&
                    bond.Stats.DerivedRejected == 0 && bond.Stats.Suppressed == 0, "Gameplay operation lost");
                uint clipTick = 0;
                var view = players.View;
                foreach (int unit in new[] { first, second })
                {
                    Require(simulation.Read(unit, (int)Stat.Power) == power, "Unexpected sv Power");
                    Require(view.SlotCountOf(unit) == (playing ? 1 : 0), "Unexpected timeline count");
                    if (!playing) continue;
                    var clip = view.RunOf(unit)[0];
                    Require(clip.Timeline == 1 && clip.Tick > 0, "Timeline did not advance");
                    Require(unit == first || clip.Tick == clipTick, "Timeline ticks differ");
                    clipTick = clip.Tick;
                }
                return (bridge.Digest, simulation.LastDigest, bond.StateHash(), clipTick);
            }
        }
        finally
        {
            bond.Dispose();
        }
    }

    static void Arm(BondLoop bond, LiveBondTables tables)
    {
        RuleDraft draft = default;
        Require(draft.When(EdgeKind.Input, HitButton) == RuleReason.None, "Input trigger");
        Require(draft.Then((ushort)tables.VerbIndex("boost_power"), 7, 20) == RuleReason.None, "Power effect");
        Require(draft.Then((ushort)tables.VerbIndex("play_tl"), 1, 20) == RuleReason.None, "Timeline effect");
        Require(draft.Build(ref tables.Tables, out var rule) == RuleReason.None, "Build reactor");
        int id = bond.DefineReactor(ref rule.On);
        Require(id >= 0, "Define reactor");
        var command = new BondCommand
        {
            Verb = (ushort)tables.VerbIndex("arm_reactor"), Who = Who.None, Presence = Has.Arg0, Arg0 = (uint)id
        };
        var context = BondContext.Empty(0);
        Require(bond.Admit(ref command, ref context, 0, 10000, 0).Verdict == Verdict.Accepted, "Arm reactor");
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    sealed class InputBridge : IHostBridge
    {
        World input;
        NetTape tape;
        Checkpoints checkpoints;

        public InputBridge(World input, NetTape tape, Checkpoints checkpoints)
        {
            this.input = input;
            this.tape = tape;
            this.checkpoints = checkpoints;
        }

        public string Name => "inp";
        public long Tick => input.Tick;
        public ulong Digest => input.Digest();
        public bool Takes(byte kind) => false;
        public void Handle(ref BondOp op, uint target) { }
        public void Dispose() { }

        public void CaptureSnapshot(uint frame)
        {
            Require(input.Tick == frame && checkpoints.Save(input), "Snapshot tick differs");
        }

        public bool CanRestore(uint frame) =>
            input.Tick == tape.Head && tape.CanRewind(frame) && checkpoints.CanRestore(input, frame);

        public bool RestoreSnapshot(uint frame) => checkpoints.Rewind(ref input, ref tape, frame, out _);

        public void Step(uint frame, float deltaTime, List<Edge> outEdges)
        {
            Step* combo = stackalloc Step[] { Inp.Step.Press(0), Inp.Step.Press(1).Within(4) };
            Rule rule = new Rule
            {
                Route = -1, Id = 1, Start = 4, End = 7, StepCount = 2, Lookback = 4,
                Consume = 1, Outcome = Outcome.Action, Argument = HitButton
            };
            var data = new Frame { Rules = &rule, RuleCount = 1, Steps = combo, StepCount = 2 };
            InputEvent* events = stackalloc InputEvent[2];
            var read = input.AdvanceNetwork(ref tape, data, events, 2, out var result, out _);
            Require(read == NetResult.Ok && result == Inp.Status.Ok, "Input frame refused");
            for (int i = 0; i < input.SignalCount; i++)
            {
                Signal signal = input.Signals[i];
                Require(signal.Tick == frame && frame == 5 && signal.TargetGeneration == 1 &&
                    signal.Outcome == Outcome.Action && signal.Argument == HitButton, "Unexpected input match");
                outEdges.Add(new Edge(EdgeKind.Input, (ushort)signal.Argument, signal.Target));
            }
        }
    }
}
