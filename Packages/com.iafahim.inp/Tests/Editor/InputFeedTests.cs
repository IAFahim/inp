using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Inp.UnityHost.Tests
{
    public class InputFeedTests : InputTestFixture
    {
        NativeLeakDetectionMode previousLeakMode;
        InputActionAsset asset;
        Unity.Entities.World world;
        InputProgram program;
        InputSession session;
        InputBindings profile;
        Gamepad first;
        Gamepad second;

        public override void Setup()
        {
            previousLeakMode = NativeLeakDetection.Mode;
            try
            {
                base.Setup();
                CreateSession();
            }
            catch
            {
                NativeLeakDetection.Mode = previousLeakMode;
                throw;
            }
        }

        void CreateSession()
        {
            world = new Unity.Entities.World("Local players");
            var host = new GameObject("Session");
            host.SetActive(false);
            session = host.AddComponent<InputSession>();
            program = ScriptableObject.CreateInstance<InputProgram>();
            program.Limits.Seats = 1024;
            session.Program = program;
            session.Initialize(world);
            var runtime = world.EntityManager.GetComponentData<InputRuntime>(session.Entity);
            for (ushort i = 0; i < 16; i++) Assert.IsTrue(runtime.State.Join(i, 1));
            Assert.IsTrue(runtime.State.Join(1023, 2));
            first = InputSystem.AddDevice<Gamepad>();
            second = InputSystem.AddDevice<Gamepad>();
            asset = ScriptableObject.CreateInstance<InputActionAsset>();
            var map = asset.AddActionMap("Gameplay");
            var fire = map.AddAction("Fire", InputActionType.Button, "<Gamepad>/buttonSouth");
            var move = map.AddAction("Move", InputActionType.Value, "<Gamepad>/leftStick");
            profile = ScriptableObject.CreateInstance<InputBindings>();
            profile.Bindings = new[]
            {
                new ActionBinding { Source = InputActionReference.Create(fire), Action = 1, Shape = InputShape.Button },
                new ActionBinding { Source = InputActionReference.Create(move), Action = 2, Shape = InputShape.Vector2 }
            };
        }

        public override void TearDown()
        {
            try
            {
                foreach (var mapping in profile.Bindings) Object.DestroyImmediate(mapping.Source);
                Object.DestroyImmediate(session.gameObject);
                world.Dispose();
                Object.DestroyImmediate(program);
                Object.DestroyImmediate(profile);
                Object.DestroyImmediate(asset);
            }
            finally
            {
                try
                {
                    base.TearDown();
                }
                finally
                {
                    NativeLeakDetection.Mode = previousLeakMode;
                }
            }
        }

        [Test]
        public void SeparateDeviceCopiesKeepEveryIntraTickTransition()
        {
            var events = new List<InputEvent>();
            using var one = session.OpenLocal(profile, 0, 1, events.Add, device: first);
            using var two = session.OpenLocal(profile, 1023, 2, events.Add, device: second);
            PressAndRelease(first.buttonSouth);
            Press(second.buttonSouth);
            Assert.AreEqual(3, events.Count);
            Assert.AreEqual(Phase.Down, events[0].Value.Phase);
            Assert.AreEqual(Phase.Up, events[1].Value.Phase);
            Assert.AreEqual(1023, events[2].Seat);
            Assert.AreEqual(2u, events[2].Generation);
            two.Focus(false);
            two.Focus(false);
            Release(second.buttonSouth);
            Assert.AreEqual(4, events.Count);
            Assert.AreEqual(Phase.Cancel, events[3].Value.Phase);
            Assert.IsFalse(asset.enabled);
        }

        [Test]
        public void SixteenActiveLocalUsersCanChooseAnyOfThe1024Seats()
        {
            var feeds = new List<InputFeed>();
            try
            {
                for (ushort i = 0; i < 16; i++) feeds.Add(session.OpenLocal(profile, i, 1, _ => { }, device: first));
                Assert.Throws<System.InvalidOperationException>(() => session.OpenLocal(profile, 1023, 2, _ => { }, device: first));
                feeds[5].Dispose();
                feeds.Add(session.OpenLocal(profile, 1023, 2, _ => { }, device: second));
                var runtime = world.EntityManager.GetComponentData<InputRuntime>(session.Entity);
                Assert.AreEqual(16, runtime.State.LocalPlayers);
                Assert.IsTrue(runtime.State.Connected(5, 1));
            }
            finally
            {
                foreach (var feed in feeds) feed.Dispose();
            }
            Assert.AreEqual(0, world.EntityManager.GetComponentData<InputRuntime>(session.Entity).State.LocalPlayers);
        }

        static void Lifecycle(InputSeat seat, string callback)
        {
            var method = typeof(InputSeat).GetMethod(callback, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, callback);
            method.Invoke(seat, null);
        }

        [Test]
        public void RetiringAnEnabledSeatCannotCancelAReplacement()
        {
            var manager = world.EntityManager;
            var neighbor = program.Create(manager);
            var state = manager.GetComponentData<InputRuntime>(neighbor);
            Assert.IsTrue(state.State.Join(0, 9));
            var seat = session.gameObject.AddComponent<InputSeat>();
            seat.Session = session;
            seat.Profile = profile;
            try
            {
                var prior = session.Entity;
                Lifecycle(seat, "OnEnable");
                Press(first.buttonSouth);
                Assert.AreEqual(1, manager.GetBuffer<QueuedInput>(prior).Length);
                Assert.AreEqual(Phase.Down, manager.GetBuffer<QueuedInput>(prior)[0].Value.Value.Phase);
                InputSimulation.Destroy(manager, prior);
                session.Initialize(world);
                var replacement = session.Entity;
                Assert.AreNotEqual(prior, replacement);
                var next = manager.GetComponentData<InputRuntime>(replacement);
                Assert.IsTrue(next.State.Join(0, 1));
                Lifecycle(seat, "OnDisable");
                Assert.AreEqual(0, manager.GetBuffer<QueuedInput>(replacement).Length);
                Assert.IsTrue(manager.GetComponentData<InputRuntime>(neighbor).State.Connected(0, 9));
                Assert.AreEqual(0, manager.GetBuffer<QueuedInput>(neighbor).Length);
                Release(first.buttonSouth);
                Lifecycle(seat, "OnEnable");
                Press(first.buttonSouth);
                Lifecycle(seat, "OnDisable");
                var queue = manager.GetBuffer<QueuedInput>(replacement);
                Assert.AreEqual(2, queue.Length);
                Assert.AreEqual(Phase.Down, queue[0].Value.Value.Phase);
                Assert.AreEqual(Phase.Cancel, queue[1].Value.Value.Phase);
                Assert.AreEqual(0, manager.GetComponentData<InputRuntime>(replacement).State.LocalPlayers);
            }
            finally
            {
                Lifecycle(seat, "OnDisable");
                InputSimulation.Destroy(manager, neighbor);
            }
        }

        [Test]
        public void ClosingAnOldFeedDoesNotReleaseTheSameSeatInAnotherWorld()
        {
            var oldEvents = new List<InputEvent>();
            var nextEvents = new List<InputEvent>();
            using var prior = session.OpenLocal(profile, 0, 1, oldEvents.Add, device: first);
            Press(first.buttonSouth);
            Assert.AreEqual(1, oldEvents.Count);
            using var other = new Unity.Entities.World("Next match");
            InputSimulation.Destroy(world.EntityManager, session.Entity);
            session.Initialize(other);
            var manager = other.EntityManager;
            try
            {
                var runtime = manager.GetComponentData<InputRuntime>(session.Entity);
                Assert.IsTrue(runtime.State.Join(0, 1));
                using var current = session.OpenLocal(profile, 0, 1, nextEvents.Add, device: second);
                prior.Dispose();
                Assert.AreEqual(1, oldEvents.Count);
                Assert.AreEqual(1, runtime.State.LocalPlayers);
                Assert.Throws<System.InvalidOperationException>(() => session.OpenLocal(profile, 0, 1, oldEvents.Add, device: first));
                Release(first.buttonSouth);
                PressAndRelease(first.buttonSouth);
                Assert.AreEqual(1, oldEvents.Count);
                Assert.IsEmpty(nextEvents);
                PressAndRelease(second.buttonSouth);
                Assert.AreEqual(2, nextEvents.Count);
                Assert.AreEqual(Phase.Down, nextEvents[0].Value.Phase);
                Assert.AreEqual(Phase.Up, nextEvents[1].Value.Phase);
            }
            finally
            {
                InputSimulation.Destroy(manager, session.Entity);
            }
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void CancellationReceiverCanDisposeItsOwnFeed(int path)
        {
            var events = new List<InputEvent>();
            var neighborEvents = new List<InputEvent>();
            var replacementEvents = new List<InputEvent>();
            var manager = world.EntityManager;
            InputFeed feed = null;
            using var neighbor = session.OpenLocal(profile, 1023, 2, neighborEvents.Add, device: second);
            try
            {
                feed = session.OpenLocal(profile, 0, 1, input =>
                {
                    events.Add(input);
                    if (input.Value.Phase == Phase.Cancel) feed.Dispose();
                }, device: first);
                Press(first.buttonSouth);
                Press(second.buttonSouth);
                Assert.AreEqual(2, manager.GetComponentData<InputRuntime>(session.Entity).State.LocalPlayers);
                if (path == 0) Assert.DoesNotThrow(() => feed.Dispose());
                else if (path == 1) Assert.DoesNotThrow(() => feed.Focus(false));
                else
                {
                    var deviceChanged = typeof(InputFeed).GetMethod("DeviceChanged", BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert.IsNotNull(deviceChanged);
                    Assert.DoesNotThrow(() => deviceChanged.Invoke(feed, new object[] { first, InputDeviceChange.Disabled }));
                }
                Assert.AreEqual(2, events.Count);
                Assert.AreEqual(Phase.Down, events[0].Value.Phase);
                Assert.AreEqual(Phase.Cancel, events[1].Value.Phase);
                Assert.AreEqual(1, manager.GetComponentData<InputRuntime>(session.Entity).State.LocalPlayers);
                Release(first.buttonSouth);
                PressAndRelease(first.buttonSouth);
                Assert.AreEqual(2, events.Count);
                Assert.AreEqual(1, neighborEvents.Count);
                using var replacement = session.OpenLocal(profile, 0, 1, replacementEvents.Add, device: first);
                feed.Dispose();
                PressAndRelease(first.buttonSouth);
                Assert.AreEqual(2, replacementEvents.Count);
                Assert.AreEqual(Phase.Down, replacementEvents[0].Value.Phase);
                Assert.AreEqual(Phase.Up, replacementEvents[1].Value.Phase);
                Release(second.buttonSouth);
                Assert.AreEqual(2, neighborEvents.Count);
                Assert.AreEqual(Phase.Down, neighborEvents[0].Value.Phase);
                Assert.AreEqual(Phase.Up, neighborEvents[1].Value.Phase);
                Assert.AreEqual(2, manager.GetComponentData<InputRuntime>(session.Entity).State.LocalPlayers);
            }
            finally
            {
                feed?.Dispose();
            }
        }

        [Test]
        public void ClosingFeedReleasesItsReservationEvenWhenCancelReceiverThrows()
        {
            var events = new List<InputEvent>();
            var neighborEvents = new List<InputEvent>();
            var replacementEvents = new List<InputEvent>();
            var manager = world.EntityManager;
            var expected = new System.InvalidOperationException("cancel receiver");
            using var neighbor = session.OpenLocal(profile, 1023, 2, neighborEvents.Add, device: second);
            using var feed = session.OpenLocal(profile, 0, 1, input =>
            {
                events.Add(input);
                if (input.Value.Phase == Phase.Cancel) throw expected;
            }, device: first);
            Press(first.buttonSouth);
            Press(second.buttonSouth);
            Assert.AreEqual(2, manager.GetComponentData<InputRuntime>(session.Entity).State.LocalPlayers);
            Assert.AreSame(expected, Assert.Throws<System.InvalidOperationException>(() => feed.Dispose()));
            Assert.AreEqual(2, events.Count);
            Assert.AreEqual(Phase.Down, events[0].Value.Phase);
            Assert.AreEqual(Phase.Cancel, events[1].Value.Phase);
            Assert.AreEqual(1, manager.GetComponentData<InputRuntime>(session.Entity).State.LocalPlayers);
            Release(first.buttonSouth);
            PressAndRelease(first.buttonSouth);
            Assert.AreEqual(2, events.Count);
            Assert.AreEqual(1, neighborEvents.Count);
            using var replacement = session.OpenLocal(profile, 0, 1, replacementEvents.Add, device: first);
            feed.Dispose();
            PressAndRelease(first.buttonSouth);
            Assert.AreEqual(2, replacementEvents.Count);
            Assert.AreEqual(Phase.Down, replacementEvents[0].Value.Phase);
            Assert.AreEqual(Phase.Up, replacementEvents[1].Value.Phase);
            Release(second.buttonSouth);
            Assert.AreEqual(2, neighborEvents.Count);
            Assert.AreEqual(Phase.Down, neighborEvents[0].Value.Phase);
            Assert.AreEqual(Phase.Up, neighborEvents[1].Value.Phase);
            Assert.AreEqual(2, manager.GetComponentData<InputRuntime>(session.Entity).State.LocalPlayers);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LosingTheBoundDeviceReleasesOnlyItsOwnSeat(bool remove)
        {
            var retired = new List<InputEvent>();
            var adjacent = new List<InputEvent>();
            var reopened = new List<InputEvent>();
            var manager = world.EntityManager;
            var runtime = manager.GetComponentData<InputRuntime>(session.Entity);
            InputFeed old = null;
            InputActionAsset owned = null;
            var survivedDispatch = false;
            var reservedAfterCancel = -1;
            using (var neighbor = session.OpenLocal(profile, 1023, 2, adjacent.Add, device: second))
            {
                try
                {
                    old = session.OpenLocal(profile, 0, 1, input =>
                    {
                        retired.Add(input);
                        if (input.Value.Phase != Phase.Cancel) return;
                        old.Dispose();
                        survivedDispatch = owned != null;
                        reservedAfterCancel = runtime.State.LocalPlayers;
                    }, device: first);
                    owned = OwnedCopy(old);
                    Press(first.buttonSouth);
                    Press(second.buttonSouth);
                    Assert.AreEqual(2, runtime.State.LocalPlayers);
                    Assert.IsTrue(first.added && first.enabled);
                    if (remove)
                    {
                        InputSystem.RemoveDevice(first);
                        Assert.IsFalse(first.added);
                    }
                    else
                    {
                        InputSystem.DisableDevice(first);
                        Assert.IsFalse(first.enabled);
                    }
                    Assert.IsTrue(survivedDispatch, "Unity still needs the action state during the callback.");
                    Assert.AreEqual(1, reservedAfterCancel, "The callback releases its reservation synchronously.");
                    Assert.AreEqual(2, retired.Count);
                    Assert.AreEqual(Phase.Down, retired[0].Value.Phase);
                    Assert.AreEqual(Phase.Cancel, retired[1].Value.Phase);
                    Assert.AreEqual(0, retired[1].Seat);
                    Assert.AreEqual(1u, retired[1].Generation);
                    Assert.AreEqual(1, runtime.State.LocalPlayers);
                    Assert.IsTrue(runtime.State.Connected(0, 1));
                    Assert.IsTrue(runtime.State.Connected(1023, 2));
                    Assert.AreEqual(1, adjacent.Count);
                    Assert.AreEqual(Phase.Down, adjacent[0].Value.Phase);

                    var replacementDevice = InputSystem.AddDevice<Gamepad>();
                    using (var replacement = session.OpenLocal(profile, 0, 1, reopened.Add, device: replacementDevice))
                    {
                        Assert.IsTrue(owned != null, "The seat can reopen before its retired asset is destroyed.");
                        old.Dispose();
                        Assert.AreEqual(2, runtime.State.LocalPlayers);
                        InputSystem.Update();
                        Assert.IsTrue(owned == null, "The retired copy is destroyed at the next safe dispatch boundary.");
                        old.Dispose();
                        if (!remove)
                        {
                            InputSystem.EnableDevice(first);
                            PressAndRelease(first.buttonSouth);
                        }
                        Assert.AreEqual(2, runtime.State.LocalPlayers);
                        Assert.AreEqual(2, retired.Count);
                        Assert.IsEmpty(reopened);
                        Release(second.buttonSouth);
                        Assert.AreEqual(2, adjacent.Count);
                        Assert.AreEqual(Phase.Up, adjacent[1].Value.Phase);
                        Assert.AreEqual(1023, adjacent[1].Seat);
                        Assert.AreEqual(2u, adjacent[1].Generation);
                        PressAndRelease(replacementDevice.buttonSouth);
                        Assert.AreEqual(2, reopened.Count);
                        Assert.AreEqual(Phase.Down, reopened[0].Value.Phase);
                        Assert.AreEqual(Phase.Up, reopened[1].Value.Phase);
                        Assert.AreEqual(0, reopened[0].Seat);
                        Assert.AreEqual(1u, reopened[0].Generation);
                        Assert.AreEqual(2, adjacent.Count);
                        Assert.AreEqual(2, retired.Count);
                    }
                    Assert.AreEqual(1, runtime.State.LocalPlayers);
                }
                finally
                {
                    old?.Dispose();
                }
            }
            Assert.AreEqual(0, runtime.State.LocalPlayers);
            Assert.IsFalse(asset.enabled);
        }

        InputActionAsset OwnedCopy(InputFeed feed)
        {
            var copies = typeof(InputFeed).GetField("copies", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(copies);
            return ((Dictionary<InputActionAsset, InputActionAsset>)copies.GetValue(feed))[asset];
        }

        [Test]
        public void RetiringTheSessionFromNativeCancellationLeavesItsReplacementLive()
        {
            var retired = new List<InputEvent>();
            var reopened = new List<InputEvent>();
            using var nextWorld = new Unity.Entities.World("Replacement during cancellation");
            var oldEntity = session.Entity;
            var oldManager = world.EntityManager;
            using var prior = session.OpenLocal(profile, 0, 1, input =>
            {
                retired.Add(input);
                if (input.Value.Phase != Phase.Cancel) return;
                InputSimulation.Destroy(oldManager, oldEntity);
                session.Initialize(nextWorld);
            }, device: first);
            var owned = OwnedCopy(prior);
            Press(first.buttonSouth);
            InputSystem.DisableDevice(first);
            Assert.AreEqual(2, retired.Count);
            Assert.AreEqual(Phase.Down, retired[0].Value.Phase);
            Assert.AreEqual(Phase.Cancel, retired[1].Value.Phase);
            Assert.IsFalse(oldManager.Exists(oldEntity));
            Assert.AreSame(nextWorld, session.Simulation);
            Assert.IsTrue(owned != null);

            var runtime = nextWorld.EntityManager.GetComponentData<InputRuntime>(session.Entity);
            Assert.IsTrue(runtime.State.Join(0, 1));
            using var current = session.OpenLocal(profile, 0, 1, reopened.Add, device: second);
            prior.Dispose();
            Assert.AreEqual(1, runtime.State.LocalPlayers);
            InputSystem.Update();
            Assert.IsTrue(owned == null);
            prior.Dispose();
            InputSystem.EnableDevice(first);
            PressAndRelease(first.buttonSouth);
            Assert.AreEqual(2, retired.Count);
            Assert.IsEmpty(reopened);
            PressAndRelease(second.buttonSouth);
            Assert.AreEqual(2, reopened.Count);
            Assert.AreEqual(Phase.Down, reopened[0].Value.Phase);
            Assert.AreEqual(Phase.Up, reopened[1].Value.Phase);
            Assert.AreEqual(1, runtime.State.LocalPlayers);
        }

        [Test]
        public void WarmFeedDispatchDoesNotAllocate()
        {
            var received = 0;
            using var feed = session.OpenLocal(profile, 0, 1, _ => received++, device: first);
            var send = typeof(InputFeed).GetMethod("Send", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(send);
            var dispatch = (System.Action<Sample, bool>)send.CreateDelegate(typeof(System.Action<Sample, bool>), feed);
            var sample = new Sample { Action = 1, Phase = Phase.Pulse };
            for (var i = 0; i < 32; i++) dispatch(sample, true);
            var before = System.GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 1024; i++) dispatch(sample, true);
            var bytes = System.GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.AreEqual(0L, bytes);
            Assert.AreEqual(1056, received);
        }

        [Test]
        public void VectorAndNeutralUseTheSameAction()
        {
            var events = new List<InputEvent>();
            using var feed = session.OpenLocal(profile, 0, 1, events.Add, device: first);
            Set(first.leftStick, Vector2.up);
            Set(first.leftStick, Vector2.zero);
            Assert.AreEqual(2, events.Count);
            Assert.AreEqual(2, events[0].Value.Action);
            Assert.AreEqual(32767, events[0].Value.Y);
            Assert.AreEqual(0, events[1].Value.Y);
            Assert.AreEqual(Phase.Value, events[1].Value.Phase);
            Assert.AreEqual(-32767, InputFeed.Quantize(-2, 0));
            Assert.AreEqual(2048, InputFeed.Quantize(204.8f, 10));
        }
    }
}
