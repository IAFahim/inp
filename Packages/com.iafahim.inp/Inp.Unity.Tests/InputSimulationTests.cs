using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using UnityEngine;
using EcsWorld = Unity.Entities.World;

namespace Inp.UnityHost.Tests
{
    public class InputSimulationTests
    {
        EcsWorld world;
        EntityManager manager;
        InputProgram program;

        [SetUp]
        public void Create()
        {
            world = new EcsWorld("inp");
            manager = world.EntityManager;
            program = ScriptableObject.CreateInstance<InputProgram>();
            program.Limits.Routes = 2;
            program.Routes = new[]
            {
                new RouteBinding { Route = 0, Seat = 0, Generation = 1, Target = 50, TargetGeneration = 3 },
                new RouteBinding { Route = 1, Seat = 0, Generation = 1, Target = 51, TargetGeneration = 3 }
            };
            program.Checks = new[]
            {
                new InputCheck
                {
                    Rule = new Rule { Route = -1, Fire = Fire.EachMatch, Id = 11, Outcome = Outcome.Play, Argument = 13 },
                    Sequence = new[] { Step.Press(0) }
                }
            };
        }

        [TearDown]
        public void Dispose()
        {
            world.Dispose();
            Object.DestroyImmediate(program);
        }

        void Tick() => world.GetExistingSystem<InputSimulationSystem>().Update(world.Unmanaged);

        static InputEvent Edge(bool down) => new InputEvent { Generation = 1, Value = Sample.Button(0, down) };

        [Test]
        public void GroupedPulsesRiseAgainAfterLosingInBurst()
        {
            program.Checks = new[]
            {
                new InputCheck
                {
                    Rule = new Rule { Group = 1, Id = 11, Fire = Fire.OnRise },
                    Sequence = new[] { Step.Pulse(1) }
                },
                new InputCheck
                {
                    Rule = new Rule { Group = 1, Id = 12, Slot = 1, Fire = Fire.OnRise },
                    Sequence = new[] { Step.Pulse(0) }
                }
            };
            Entity entity = program.Create(manager);
            for (int tick = 0; tick < 3; tick++)
            {
                var input = new InputEvent
                {
                    Generation = 1, Value = new Sample { Action = (ushort)(tick % 2), Phase = Phase.Pulse }
                };
                Assert.IsTrue(InputSimulation.Enqueue(manager, entity, tick, input));
                Tick();
                var signals = manager.GetBuffer<InputSignal>(entity);
                Assert.AreEqual(1, signals.Length);
                Assert.AreEqual(tick == 1 ? 11u : 12u, signals[0].Value.Id);
            }
            Assert.AreEqual(1, manager.GetComponentData<InputClock>(entity).RanInBurst);
            InputSimulation.Destroy(manager, entity);
        }

        [Test]
        public void ProviderValidationAndRecreationIsolateLiveNeighbor()
        {
            Entity neighbor = program.Create(manager);
            ulong digest = manager.GetComponentData<InputRuntime>(neighbor).State.Digest();
            Block down = new Block { Kind = BlockKind.Provide, Value = Sample.Button(0, true) };
            Block up = new Block { Kind = BlockKind.Provide, Value = Sample.Button(0, false), Route = -1 };
            program.Blocks = new[] { down, up };
            Assert.Throws<System.InvalidOperationException>(() => program.Create(manager));
            up.Route = 1;
            program.Blocks[1] = up;
            Assert.IsNull(program.Validate());
            up.Route = -1;
            Block winner = down;
            winner.Slot = -1;
            winner.Route = -1;
            winner.End = 2;
            program.Blocks = new[] { down, up, winner };
            Assert.IsNotNull(program.Validate());
            winner.End = 0;
            program.Blocks = new[] { down, up, winner };
            Assert.IsNull(program.Validate());
            Entity first = program.Create(manager);
            InputSimulation.Destroy(manager, first);
            Assert.AreEqual(digest, manager.GetComponentData<InputRuntime>(neighbor).State.Digest());
            Entity replacement = program.Create(manager);
            Tick();
            var signals = manager.GetBuffer<InputSignal>(replacement);
            Assert.AreEqual(2, signals.Length);
            Assert.AreEqual(50u, signals[0].Value.Target);
            Assert.AreEqual(51u, signals[1].Value.Target);
            Assert.AreEqual(0, manager.GetBuffer<InputSignal>(neighbor).Length);
            InputSimulation.Destroy(manager, replacement);
            Assert.IsTrue(InputSimulation.Enqueue(manager, neighbor, 1, Edge(true)));
            Tick();
            Assert.AreEqual(2, manager.GetBuffer<InputSignal>(neighbor).Length);
            InputSimulation.Destroy(manager, neighbor);
        }


        [Test]
        public void OneSeatCanDriveTwoTargetsInBurstWithoutRepeatingEdges()
        {
            Entity entity = program.Create(manager);
            Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 0, Edge(true)));
            Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 0, Edge(false)));
            Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 0, Edge(true)));
            Tick();
            var signals = manager.GetBuffer<InputSignal>(entity);
            Assert.AreEqual(4, signals.Length);
            Assert.AreEqual(50u, signals[0].Value.Target);
            Assert.AreEqual(51u, signals[2].Value.Target);
            Assert.AreEqual(13, signals[2].Value.Argument);
            Assert.AreEqual(1, manager.GetComponentData<InputClock>(entity).RanInBurst);
            Tick();
            Assert.AreEqual(0, manager.GetBuffer<InputSignal>(entity).Length);
            manager.DestroyEntity(entity);
            Tick();
            Assert.IsFalse(manager.Exists(entity));
        }

        [Test]
        public void SealedExternalFrameIsAtomicOnOverflowAndFailure()
        {
            program.Mode = ClockMode.External;
            program.QueueCapacity = 1;
            Entity entity = program.Create(manager, 71);
            Tick();
            Assert.IsFalse(InputSimulation.Enqueue(manager, entity, 70, Edge(true)));
            Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 71, Edge(true)));
            Assert.IsFalse(InputSimulation.Enqueue(manager, entity, 71, Edge(false)));
            Assert.IsFalse(InputSimulation.Seal(manager, entity, 71));
            Tick();
            Assert.AreEqual(71, manager.GetComponentData<InputClock>(entity).NextTick);
            InputSimulation.DiscardFrame(manager, entity);
            var stale = Edge(true);
            stale.Generation = 2;
            Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 71, stale));
            Assert.IsTrue(InputSimulation.Seal(manager, entity, 71));
            Tick();
            Assert.AreEqual(Status.StaleSource, manager.GetComponentData<InputClock>(entity).LastStatus);
            Assert.AreEqual(1, manager.GetBuffer<QueuedInput>(entity).Length);
            InputSimulation.DiscardFrame(manager, entity);
            Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 71, Edge(true)));
            Assert.IsTrue(InputSimulation.Seal(manager, entity, 71));
            Assert.IsFalse(InputSimulation.Seal(manager, entity, 71));
            Assert.IsFalse(InputSimulation.Enqueue(manager, entity, 71, Edge(false)));
            Tick();
            Assert.AreEqual(2, manager.GetBuffer<InputSignal>(entity).Length);
            Tick();
            Assert.AreEqual(72, manager.GetComponentData<InputClock>(entity).NextTick);
            Assert.AreEqual(0, manager.GetBuffer<InputSignal>(entity).Length);
        }

        [Test]
        public unsafe void SnapshotReplaysProviderAndIsolatesWorlds()
        {
            program.Blocks = new[] { new Block { Kind = BlockKind.Provide, Route = 0, Value = Sample.Button(0, true), End = 1 } };
            using var second = new EcsWorld("other");
            var other = program.Create(second.EntityManager);
            Entity entity = program.Create(manager);
            var before = manager.GetComponentData<InputRuntime>(entity).State;
            using var image = new NativeArray<byte>((int)before.SnapshotBytes, Allocator.Temp);
            Assert.IsTrue(before.Capture(image.GetUnsafePtr(), image.Length, 99));
            Tick();
            Assert.AreEqual(1, manager.GetBuffer<InputSignal>(entity).Length);
            Assert.AreEqual(0, second.EntityManager.GetComponentData<InputClock>(other).NextTick);
            ulong digest = manager.GetComponentData<InputRuntime>(entity).State.Digest();
            Assert.IsFalse(InputSimulation.Restore(manager, entity, image.GetUnsafePtr(), image.Length, 100));
            Assert.IsTrue(InputSimulation.Restore(manager, entity, image.GetUnsafePtr(), image.Length, 99));
            Assert.AreEqual(0, manager.GetComponentData<InputClock>(entity).NextTick);
            Assert.AreEqual(0, manager.GetBuffer<InputSignal>(entity).Length);
            Tick();
            Assert.AreEqual(digest, manager.GetComponentData<InputRuntime>(entity).State.Digest());
            InputSimulation.Destroy(manager, entity);
            Assert.IsFalse(manager.Exists(entity));
        }

        void AssertProviderTick(Entity entity, long nextTick)
        {
            var clock = manager.GetComponentData<InputClock>(entity);
            Assert.AreEqual(Status.Ok, clock.LastStatus);
            Assert.AreEqual(nextTick, clock.NextTick);
            Assert.AreEqual(1, clock.RanInBurst);
        }

        [TestCase(true, false, 0, 1, false)]
        [TestCase(true, true, 0, 1, false)]
        [TestCase(true, false, int.MinValue, int.MaxValue, false)]
        [TestCase(true, true, int.MinValue, int.MaxValue, false)]
        [TestCase(false, false, 0, 1, false)]
        [TestCase(false, true, 0, 1, false)]
        [TestCase(false, false, int.MinValue, int.MaxValue, false)]
        [TestCase(false, true, int.MinValue, int.MaxValue, false)]
        [TestCase(true, false, 0, 1, true)]
        public unsafe void ProviderHandoffResetsHeldIdentityInBurst(
            bool sameSlot, bool reverse, int firstPriority, int secondPriority, bool blocked)
        {
            program.Limits.Seats = 2;
            program.Routes[1].Seat = 1;
            Block first = new Block
            {
                Kind = BlockKind.Provide, Route = 0, Slot = 0, End = 1,
                Priority = firstPriority, Value = Sample.Button(0, true)
            };
            Block second = first;
            second.End = 2;
            second.Slot = sameSlot ? 0 : 1;
            second.Priority = secondPriority;
            Block gate = new Block { Kind = BlockKind.Block, Route = 0, Action = 0, Start = 1, End = 2 };
            program.Blocks = blocked ? new[] { first, second, gate } :
                reverse ? new[] { second, first } : new[] { first, second };
            program.Checks = new[]
            {
                new InputCheck
                {
                    Rule = new Rule { Route = 0, Id = 11, Fire = Fire.EachMatch },
                    Sequence = new[] { Step.Release(0) }
                },
                new InputCheck
                {
                    Rule = new Rule { Route = 0, Slot = 1, Id = 12, Fire = Fire.EachMatch },
                    Sequence = new[] { Step.Press(0) }
                },
                new InputCheck
                {
                    Rule = new Rule { Route = 0, Slot = 2, Id = 13, Fire = Fire.EachMatch },
                    Sequence = new[] { Step.Cancel(0) }
                }
            };
            Assert.IsNull(program.Validate());
            Entity entity = program.Create(manager);
            try
            {
                Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 0, Edge(true)));
                var adjacency = Edge(true);
                adjacency.Seat = 1;
                Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 0, adjacency));
                Tick();
                AssertProviderTick(entity, 1);
                var signals = manager.GetBuffer<InputSignal>(entity);
                Assert.AreEqual(1, signals.Length);
                Assert.AreEqual(12u, signals[0].Value.Id);
                var initial = manager.GetComponentData<InputRuntime>(entity).State;
                Assert.AreEqual(1, initial.HistoryCount(0));
                Assert.AreEqual(1, initial.HistoryCount(1));
                using var image = new NativeArray<byte>((int)initial.SnapshotBytes, Allocator.Temp);
                Assert.IsTrue(initial.Capture(image.GetUnsafePtr(), image.Length, 99));

                ulong replayDigest = 0;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    if (attempt != 0)
                    {
                        Assert.IsTrue(InputSimulation.Restore(manager, entity, image.GetUnsafePtr(), image.Length, 99));
                        Assert.AreEqual(1L, manager.GetComponentData<InputClock>(entity).NextTick);
                        Assert.AreEqual(0, manager.GetBuffer<InputSignal>(entity).Length);
                        Assert.AreEqual(0, manager.GetBuffer<QueuedInput>(entity).Length);
                    }
                    Tick();
                    AssertProviderTick(entity, 2);
                    var state = manager.GetComponentData<InputRuntime>(entity).State;
                    signals = manager.GetBuffer<InputSignal>(entity);
                    Assert.AreEqual(blocked ? 1 : 2, signals.Length);
                    Assert.AreEqual(blocked ? 13u : 11u, signals[0].Value.Id);
                    Assert.AreEqual(blocked ? Phase.Cancel : Phase.Up, signals[0].Value.Value.Phase);
                    Assert.AreEqual(blocked ? 2 : 3, state.HistoryCount(0));
                    Assert.IsTrue(state.TryHistory(0, 1, out var ended));
                    Assert.AreEqual(1L, ended.Tick);
                    Assert.AreEqual(0u, ended.Order);
                    Assert.AreEqual(blocked ? Phase.Cancel : Phase.Up, ended.Value.Phase);
                    Assert.AreEqual(0L, ended.HeldSince);
                    Assert.IsTrue(state.TryRead(0, 0, out var held));
                    Assert.AreEqual(blocked ? 0 : 1, held.Held);
                    if (!blocked)
                    {
                        Assert.AreEqual(12u, signals[1].Value.Id);
                        Assert.AreEqual(Phase.Down, signals[1].Value.Value.Phase);
                        Assert.IsTrue(state.TryHistory(0, 2, out var started));
                        Assert.AreEqual(1L, started.Tick);
                        Assert.AreEqual(1u, started.Order);
                        Assert.AreEqual(Phase.Down, started.Value.Phase);
                        Assert.AreEqual(1L, started.HeldSince);
                        Assert.AreEqual(1L, held.HeldSince);
                    }
                    Assert.IsTrue(state.TryRead(1, 0, out var neighbor));
                    Assert.AreEqual(1, neighbor.Held);
                    Assert.AreEqual(0L, neighbor.HeldSince);
                    Assert.AreEqual(1, state.HistoryCount(1));
                    if (attempt == 0) replayDigest = state.Digest();
                    else Assert.AreEqual(replayDigest, state.Digest());
                }

                Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 2, Edge(true)));
                Tick();
                AssertProviderTick(entity, 3);
                signals = manager.GetBuffer<InputSignal>(entity);
                Assert.AreEqual(blocked ? 0 : 1, signals.Length);
                if (!blocked) Assert.AreEqual(Phase.Up, signals[0].Value.Value.Phase);
                Assert.IsTrue(manager.GetComponentData<InputRuntime>(entity).State.TryRead(0, 0, out var neutral));
                Assert.AreEqual(0, neutral.Held);
                Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 3, Edge(false)));
                Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 3, Edge(true)));
                Tick();
                AssertProviderTick(entity, 4);
                signals = manager.GetBuffer<InputSignal>(entity);
                Assert.AreEqual(1, signals.Length);
                Assert.AreEqual(12u, signals[0].Value.Id);
                Assert.AreEqual(Phase.Down, signals[0].Value.Value.Phase);
            }
            finally
            {
                InputSimulation.Destroy(manager, entity);
            }
        }

        [TestCase(0x494E500000000001UL)]
        [TestCase(0x494E500000000002UL)]
        public unsafe void PriorLocalSnapshotVersionIsRejectedBeforeChangingTheEcsHost(ulong priorVersion)
        {
            program.Blocks = new[]
            {
                new Block { Kind = BlockKind.Provide, Route = 0, Priority = 7, Value = Sample.Button(0, true) }
            };
            program.Checks = new[]
            {
                new InputCheck
                {
                    Rule = new Rule { Route = 0, Id = 11, Fire = Fire.EachMatch },
                    Sequence = new[] { Step.Press(0) }
                },
                new InputCheck
                {
                    Rule = new Rule { Route = 0, Slot = 1, Id = 12, Fire = Fire.EachMatch },
                    Sequence = new[] { Step.Press(1) }
                }
            };
            Entity entity = program.Create(manager);
            try
            {
                Tick();
                AssertProviderTick(entity, 1);
                Assert.AreEqual(1, manager.GetBuffer<InputSignal>(entity).Length);
                var captured = manager.GetComponentData<InputRuntime>(entity).State;
                ulong capturedDigest = captured.Digest();
                using var image = new NativeArray<byte>((int)captured.SnapshotBytes, Allocator.Temp);
                void* data = image.GetUnsafePtr();
                Assert.IsTrue(captured.Capture(data, image.Length, 99));
                ulong currentVersion = *(ulong*)data;
                Assert.AreEqual(0x494E500000000003UL, currentVersion);

                var input = new InputEvent { Generation = 1, Value = Sample.Button(1, true) };
                Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 1, input));
                Tick();
                AssertProviderTick(entity, 2);
                var live = manager.GetComponentData<InputRuntime>(entity).State;
                ulong digest = live.Digest();
                Assert.AreNotEqual(capturedDigest, digest);
                Assert.AreEqual(1, manager.GetBuffer<InputSignal>(entity).Length);
                Assert.AreEqual(12u, manager.GetBuffer<InputSignal>(entity)[0].Value.Id);
                input.Value = Sample.Button(1, false);
                Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 2, input));

                var pendingClock = manager.GetComponentData<InputClock>(entity);
                *(ulong*)data = priorVersion;
                Assert.IsFalse(live.CanRestore(data, image.Length, 99));
                Assert.IsFalse(InputSimulation.Restore(manager, entity, data, image.Length, 99));
                AssertProviderTick(entity, 2);
                var unchangedClock = manager.GetComponentData<InputClock>(entity);
                Assert.AreEqual(pendingClock.Mode, unchangedClock.Mode);
                Assert.AreEqual(pendingClock.QueueCapacity, unchangedClock.QueueCapacity);
                Assert.AreEqual(pendingClock.Ready, unchangedClock.Ready);
                Assert.AreEqual(pendingClock.Overflow, unchangedClock.Overflow);
                Assert.AreEqual(digest, manager.GetComponentData<InputRuntime>(entity).State.Digest());
                Assert.AreEqual(1, manager.GetBuffer<InputSignal>(entity).Length);
                Assert.AreEqual(12u, manager.GetBuffer<InputSignal>(entity)[0].Value.Id);
                Assert.AreEqual(1, manager.GetBuffer<QueuedInput>(entity).Length);
                Assert.AreEqual(Phase.Up, manager.GetBuffer<QueuedInput>(entity)[0].Value.Value.Phase);
                Assert.AreEqual(1, manager.GetBuffer<QueuedInput>(entity)[0].Value.Value.Action);

                *(ulong*)data = currentVersion;
                Assert.IsTrue(manager.GetComponentData<InputRuntime>(entity).State.CanRestore(data, image.Length, 99));
                Assert.IsTrue(InputSimulation.Restore(manager, entity, data, image.Length, 99));
                Assert.AreEqual(1L, manager.GetComponentData<InputClock>(entity).NextTick);
                Assert.AreEqual(capturedDigest, manager.GetComponentData<InputRuntime>(entity).State.Digest());
                Assert.AreEqual(0, manager.GetBuffer<InputSignal>(entity).Length);
                Assert.AreEqual(0, manager.GetBuffer<QueuedInput>(entity).Length);
                Tick();
                AssertProviderTick(entity, 2);
                Assert.AreEqual(0, manager.GetBuffer<InputSignal>(entity).Length);
                var replay = manager.GetComponentData<InputRuntime>(entity).State;
                Assert.IsTrue(replay.TryRead(0, 0, out var held));
                Assert.AreEqual(1, held.Held);
                Assert.AreEqual(0L, held.HeldSince);
                Assert.AreEqual(1, replay.HistoryCount(0));
            }
            finally
            {
                InputSimulation.Destroy(manager, entity);
            }
        }

        [TestCase(true, -1, false)]
        [TestCase(true, -1, true)]
        [TestCase(false, -1, false)]
        [TestCase(true, 1, false)]
        [TestCase(true, 1, true)]
        [TestCase(true, 2, false)]
        public unsafe void SeparateWindowGroupsRetainEligibleReleaseWhenReusingSlotsInBurst(
            bool reuseSlot, int resetTick, bool reverse)
        {
            program.Mode = ClockMode.External;
            int newSlot = reuseSlot ? 1 : 2;
            program.Checks = new[]
            {
                new InputCheck
                {
                    Rule = new Rule { Route = 0, Slot = 0, Id = 11, Group = 7, Priority = -1,
                        Window = 10, End = 1, Fire = Fire.EachMatch },
                    Sequence = new[] { Step.Pulse(1) }
                },
                new InputCheck
                {
                    Rule = new Rule { Route = 0, Slot = 1, Id = 12, Group = 7,
                        Window = 10, End = 1, Lookback = 2, Fire = Fire.OnRise },
                    Sequence = new[] { Step.Release(0, 1) }
                },
                new InputCheck
                {
                    Rule = new Rule { Route = 0, Slot = newSlot, Id = 13, Group = 9,
                        Window = 20, End = 2, Lookback = 4, Fire = Fire.OnRise,
                        Outcome = Outcome.Play, Argument = 17 },
                    Sequence = new[] { Step.Release(0, 1) }
                }
            };
            if (reverse) System.Array.Reverse(program.Checks);
            if (resetTick >= 0)
                program.Blocks = new[] { new Block { Route = 0, Slot = 1, Action = -1,
                    Kind = BlockKind.Reset, Start = resetTick, End = resetTick + 1 } };
            Assert.IsNull(program.Validate());

            Entity entity = program.Create(manager);
            var oldWindow = new InputWindow { Value = new Window { Route = 0, Id = 10,
                Activation = 91, Start = 2 } };
            var nextWindow = new InputWindow { Value = new Window { Route = 0, Id = 20,
                Activation = 92, Start = 3 } };
            try
            {
                for (int tick = 0; tick < 3; tick++)
                {
                    if (tick == 2) manager.GetBuffer<InputWindow>(entity).Add(oldWindow);
                    var input = tick < 2 ? Edge(tick == 0) :
                        new InputEvent { Generation = 1, Value = new Sample { Action = 1, Phase = Phase.Pulse } };
                    Assert.IsTrue(InputSimulation.Enqueue(manager, entity, tick, input));
                    Assert.IsTrue(InputSimulation.Seal(manager, entity, tick));
                    Tick();
                    AssertProviderTick(entity, tick + 1);
                    Assert.AreEqual(0, manager.GetBuffer<QueuedInput>(entity).Length);
                    var signals = manager.GetBuffer<InputSignal>(entity);
                    Assert.AreEqual(tick == 2 ? 1 : 0, signals.Length);
                    if (tick == 2)
                    {
                        Assert.AreEqual(11u, signals[0].Value.Id);
                        Assert.AreEqual(0, signals[0].Value.Route);
                        Assert.AreEqual(91u, signals[0].Value.Activation);
                        Assert.AreEqual(2L, signals[0].Value.Tick);
                        Assert.AreEqual(0u, signals[0].Value.Order);
                        Assert.AreEqual(Phase.Pulse, signals[0].Value.Value.Phase);
                    }
                }

                var before = manager.GetComponentData<InputRuntime>(entity).State;
                using var image = new NativeArray<byte>((int)before.SnapshotBytes, Allocator.Temp);
                Assert.IsTrue(before.Capture(image.GetUnsafePtr(), image.Length, 99));
                ulong boundaryDigest = before.Digest();
                ulong replayDigest = 0;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    if (attempt != 0)
                    {
                        Assert.IsTrue(InputSimulation.Restore(manager, entity, image.GetUnsafePtr(), image.Length, 99));
                        Assert.AreEqual(3L, manager.GetComponentData<InputClock>(entity).NextTick);
                        Assert.AreEqual(boundaryDigest, manager.GetComponentData<InputRuntime>(entity).State.Digest());
                        Assert.AreEqual(0, manager.GetBuffer<InputSignal>(entity).Length);
                        Assert.AreEqual(0, manager.GetBuffer<QueuedInput>(entity).Length);
                    }

                    var windows = manager.GetBuffer<InputWindow>(entity);
                    windows.Clear();
                    windows.Add(oldWindow);
                    windows.Add(nextWindow);
                    Assert.IsTrue(InputSimulation.Seal(manager, entity, 3));
                    Tick();
                    AssertProviderTick(entity, 4);

                    var signals = manager.GetBuffer<InputSignal>(entity);
                    int expected = resetTick == 2 ? 0 : 1;
                    Assert.AreEqual(expected, signals.Length);
                    if (expected == 1)
                    {
                        Signal signal = signals[0].Value;
                        Assert.AreEqual(13u, signal.Id);
                        Assert.AreEqual(newSlot, signal.Slot);
                        Assert.AreEqual(0, signal.Route);
                        Assert.AreEqual(3L, signal.Tick);
                        Assert.AreEqual(92u, signal.Activation);
                        Assert.AreEqual(50u, signal.Target);
                        Assert.AreEqual(3u, signal.TargetGeneration);
                        Assert.AreEqual(0, signal.Seat);
                        Assert.AreEqual(1u, signal.Generation);
                        Assert.AreEqual(0u, signal.Order);
                        Assert.AreEqual(Phase.Up, signal.Value.Phase);
                        Assert.AreEqual(0, signal.Value.Action);
                        Assert.AreEqual(Outcome.Play, signal.Outcome);
                        Assert.AreEqual(17, signal.Argument);
                    }

                    var state = manager.GetComponentData<InputRuntime>(entity).State;
                    for (int route = 0; route < 2; route++)
                    {
                        Assert.AreEqual(3, state.HistoryCount(route));
                        Assert.IsTrue(state.TryHistory(route, 1, out var release));
                        Assert.AreEqual(1L, release.Tick);
                        Assert.AreEqual(Phase.Up, release.Value.Phase);
                        Assert.AreEqual(0, release.Consumed);
                        Assert.AreEqual(0L, release.HeldSince);
                    }

                    Assert.IsTrue(InputSimulation.Seal(manager, entity, 4));
                    Tick();
                    AssertProviderTick(entity, 5);
                    Assert.AreEqual(0, manager.GetBuffer<InputSignal>(entity).Length);
                    ulong digest = manager.GetComponentData<InputRuntime>(entity).State.Digest();
                    if (attempt == 0) replayDigest = digest;
                    else Assert.AreEqual(replayDigest, digest);
                }
            }
            finally
            {
                InputSimulation.Destroy(manager, entity);
            }
        }

        [Test]
        public void LateWindowExpandsTheSharedOrderInBurst()
        {
            program.Limits = new Config
            {
                Seats = 1, Routes = 4, Actions = 1, Rules = 5,
                History = 16, HistoryTicks = 8, Signals = 16
            };
            program.Mode = ClockMode.External;
            program.Routes = new[]
            {
                new RouteBinding { Route = 1, Seat = 0, Generation = 1, Target = 51, TargetGeneration = 3 },
                new RouteBinding { Route = 3, Seat = 0, Generation = 1, Target = 53, TargetGeneration = 3 }
            };
            InputCheck Check(uint id, int slot, int priority, uint window = 0) => new InputCheck
            {
                Rule = new Rule { Route = -1, Slot = slot, Id = id, Priority = priority,
                    Window = window, Fire = Fire.EachMatch },
                Sequence = new[] { Step.Pulse(0) }
            };
            program.Checks = new[]
            {
                Check(20, 2, 2), Check(10, 0, 1), Check(30, 3, 3),
                Check(41, 1, -2, 17), Check(44, 4, -1)
            };
            Assert.IsNull(program.Validate());
            Entity mixed = program.Create(manager);
            Entity local = Entity.Null;
            try
            {
                var explicitChecks = new System.Collections.Generic.List<InputCheck>();
                foreach (var check in program.Checks)
                    foreach (var binding in program.Routes)
                    {
                        InputCheck copy = check;
                        copy.Rule.Route = binding.Route;
                        explicitChecks.Add(copy);
                    }
                program.Checks = explicitChecks.ToArray();
                Assert.IsNull(program.Validate());
                local = program.Create(manager);

                var rules = manager.GetBuffer<InputRule>(mixed);
                uint[] ids = { 20, 10, 30, 41, 44 };
                Assert.AreEqual(ids.Length, rules.Length);
                for (int i = 0; i < ids.Length; i++)
                {
                    Rule rule = rules[i].Value;
                    Assert.AreEqual(ids[i], rule.Id);
                    Assert.AreEqual(-1, rule.Route);
                    Assert.AreEqual(i == 3 ? 17u : 0u, rule.Window);
                }
                Assert.AreEqual(10, manager.GetBuffer<InputRule>(local).Length);
                Assert.AreEqual(1, manager.GetBuffer<InputRule>(local)[0].Value.Route);

                void Prepare(Entity entity, int tick)
                {
                    var clock = manager.GetComponentData<InputClock>(entity);
                    Assert.AreEqual((long)tick, clock.NextTick);
                    clock.RanInBurst = 0;
                    manager.SetComponentData(entity, clock);
                    var windows = manager.GetBuffer<InputWindow>(entity);
                    windows.Clear();
                    if (tick == 0)
                        windows.Add(new InputWindow { Value = new Window
                            { Route = 3, Id = 17, Start = 0, Activation = 91 } });
                    Assert.IsTrue(InputSimulation.Enqueue(manager, entity, tick, new InputEvent
                        { Generation = 1, Value = new Sample { Action = 0, Phase = Phase.Pulse } }));
                    Assert.IsTrue(InputSimulation.Seal(manager, entity, tick));
                }
                for (int tick = 0; tick < 2; tick++)
                {
                    Prepare(mixed, tick);
                    Prepare(local, tick);
                    Tick();
                    manager.CompleteAllTrackedJobs();
                    AssertProviderTick(mixed, tick + 1);
                    AssertProviderTick(local, tick + 1);
                    var a = manager.GetBuffer<InputSignal>(mixed);
                    var b = manager.GetBuffer<InputSignal>(local);
                    uint[] expected = tick == 0
                        ? new uint[] { 44, 10, 20, 30, 41, 44, 10, 20, 30 }
                        : new uint[] { 44, 10, 20, 30, 44, 10, 20, 30 };
                    Assert.AreEqual(expected.Length, a.Length);
                    Assert.AreEqual(a.Length, b.Length);
                    for (int i = 0; i < expected.Length; i++)
                    {
                        Signal value = a[i].Value;
                        Assert.AreEqual(expected[i], value.Id);
                        Assert.AreEqual(i < 4 ? 1 : 3, value.Route);
                        Assert.AreEqual(i < 4 ? 51u : 53u, value.Target);
                        Assert.AreEqual(value.Id == 41 ? 91u : 0u, value.Activation);
                        Assert.AreEqual((long)tick, value.Tick);
                        Assert.AreEqual((uint)i, value.Order);
                        Assert.AreEqual(Phase.Pulse, value.Value.Phase);
                        Assert.AreEqual(value, b[i].Value);
                    }
                    var x = manager.GetComponentData<InputRuntime>(mixed).State;
                    var y = manager.GetComponentData<InputRuntime>(local).State;
                    Assert.AreEqual(x.Digest(), y.Digest());
                    Assert.AreEqual(tick + 1, x.HistoryCount(1));
                    Assert.AreEqual(tick + 1, x.HistoryCount(3));
                    Assert.AreEqual(0, manager.GetBuffer<QueuedInput>(mixed).Length);
                    Assert.AreEqual(0, manager.GetBuffer<QueuedInput>(local).Length);
                }
                TestContext.WriteLine("Inp26NativeMixedOrder prefix=3 bound=2 open=9 closed=8 burst=1 parity=equal");
            }
            finally
            {
                if (local != Entity.Null) InputSimulation.Destroy(manager, local);
                InputSimulation.Destroy(manager, mixed);
            }
        }

        [Test]
        public void AWindowActivatesOnlyItsRouteAndAllowsBufferedPresses()
        {
            program.Checks[0].Rule.Window = 7;
            program.Checks[0].Rule.Lookback = 2;
            Entity entity = program.Create(manager);
            Assert.IsTrue(InputSimulation.Enqueue(manager, entity, 0, Edge(true)));
            Tick();
            Assert.AreEqual(0, manager.GetBuffer<InputSignal>(entity).Length);
            manager.GetBuffer<InputWindow>(entity).Add(new InputWindow
            {
                Value = new Window { Route = 1, Id = 7, Activation = 3, Start = 1 }
            });
            Tick();
            var output = manager.GetBuffer<InputSignal>(entity);
            Assert.AreEqual(1, output.Length);
            Assert.AreEqual(1, output[0].Value.Route);
            Assert.AreEqual(3u, output[0].Value.Activation);
        }

        [Test]
        public void InvalidAuthoringIsRejectedBeforeCreatingAnEntity()
        {
            program.Checks = new[] { program.Checks[0], program.Checks[0] };
            Assert.That(program.Validate(), Does.Contain("overlap"));
            program.Checks = new[] { new InputCheck { Sequence = new[] { Step.Chord(0, 0) } } };
            Assert.That(program.Validate(), Does.Contain("sequence"));
        }
    }
}
