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
