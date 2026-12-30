using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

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
                InputSystem.Update();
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
        public void DestroyedNeverActiveSessionCannotRecreateAnInputWorld()
        {
            var manager = world.EntityManager;
            using var sessions = manager.CreateEntityQuery(ComponentType.ReadOnly<InputClock>());
            int baseline = sessions.CalculateEntityCount();
            var neighbor = session.Entity;
            ulong digest = manager.GetComponentData<InputRuntime>(neighbor).State.Digest();
            var template = new GameObject("Inactive session template");
            template.SetActive(false);
            var host = Object.Instantiate(template);
            Object.DestroyImmediate(template);
            var retired = host.AddComponent<InputSession>();
            retired.Program = program;
            try
            {
                Assert.IsFalse(host.activeInHierarchy);
                retired.Initialize(world);
                Assert.IsTrue(retired.IsLive);
                Assert.AreEqual(baseline + 1, sessions.CalculateEntityCount());
                InputSimulation.Destroy(manager, retired.Entity);
                Assert.IsFalse(retired.IsLive);
                Assert.AreEqual(baseline, sessions.CalculateEntityCount());

                Object.DestroyImmediate(retired);
                Assert.IsTrue(retired == null);
                Assert.IsFalse(ReferenceEquals(retired, null));
                System.Exception error = null;
                try { retired.Initialize(world); }
                catch (System.Exception caught) { error = caught; }
                int count = sessions.CalculateEntityCount();
                var actual = new[] { error?.GetType().Name ?? "No exception", count.ToString() };
                Assert.IsTrue(manager.Exists(neighbor));
                Assert.AreEqual(digest, manager.GetComponentData<InputRuntime>(neighbor).State.Digest());
                CollectionAssert.AreEqual(new[] { "ObjectDisposedException", baseline.ToString() },
                    actual, "Destroyed never-active component must not create another input entity");
            }
            finally
            {
                if (retired != null) Object.DestroyImmediate(retired);
                InputSimulation.Destroy(manager, retired.Entity);
                Object.DestroyImmediate(host);
            }
            Assert.AreEqual(baseline, sessions.CalculateEntityCount());
            Assert.AreEqual(digest, manager.GetComponentData<InputRuntime>(neighbor).State.Digest());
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

        [Test]
        public void ThrowingOneCancelDoesNotLeaveAnotherActionHeldAfterReopening()
        {
            var guard = asset.actionMaps[0].AddAction("Guard", InputActionType.Button, "<Gamepad>/buttonNorth");
            Object.DestroyImmediate(profile.Bindings[1].Source);
            profile.Bindings[1] = new ActionBinding { Source = InputActionReference.Create(guard), Action = 2, Shape = InputShape.Button };
            var manager = world.EntityManager;
            var entity = session.Entity;
            var runtime = manager.GetComponentData<InputRuntime>(entity);
            Assert.IsTrue(runtime.State.Bind(0, 0, 1, 42, 1));
            var phases = new List<(ushort action, Phase phase)>();
            var expected = new System.InvalidOperationException("fire cancel receiver");

            void Queue(InputEvent input)
            {
                phases.Add((input.Value.Action, input.Value.Phase));
                var tick = manager.GetComponentData<InputClock>(entity).NextTick;
                Assert.IsTrue(InputSimulation.Enqueue(manager, entity, tick, input));
            }

            void TickAndCheck(bool fireHeld, bool guardHeld)
            {
                world.GetExistingSystem<InputSimulationSystem>().Update(world.Unmanaged);
                Assert.AreEqual(Status.Ok, manager.GetComponentData<InputClock>(entity).LastStatus);
                var state = manager.GetComponentData<InputRuntime>(entity).State;
                Assert.IsTrue(state.TryRead(0, 1, out var fire));
                Assert.IsTrue(state.TryRead(0, 2, out var guardState));
                Assert.AreEqual(fireHeld, fire.Held != 0);
                Assert.AreEqual(guardHeld, guardState.Held != 0);
            }

            using var prior = session.OpenLocal(profile, 0, 1, input =>
            {
                Queue(input);
                if (input.Value.Action == 1 && input.Value.Phase == Phase.Cancel) throw expected;
            }, device: first);
            Press(first.buttonSouth);
            Press(first.buttonNorth);
            TickAndCheck(fireHeld: true, guardHeld: true);
            Assert.AreSame(expected, Assert.Throws<System.InvalidOperationException>(() => prior.Dispose()));
            Assert.AreEqual(0, runtime.State.LocalPlayers);

            using var current = session.OpenLocal(profile, 0, 1, Queue, device: second);
            TickAndCheck(fireHeld: false, guardHeld: false);
            CollectionAssert.AreEqual(new[] { ((ushort)1, Phase.Down), ((ushort)2, Phase.Down), ((ushort)1, Phase.Cancel), ((ushort)2, Phase.Cancel) }, phases);
            prior.Dispose();
            Assert.AreEqual(1, runtime.State.LocalPlayers);
            Release(first.buttonSouth);
            Release(first.buttonNorth);
            Press(second.buttonNorth);
            TickAndCheck(fireHeld: false, guardHeld: true);
            Release(second.buttonNorth);
            TickAndCheck(fireHeld: false, guardHeld: false);
            Assert.AreEqual(6, phases.Count);
            Assert.AreEqual(((ushort)2, Phase.Down), phases[4]);
            Assert.AreEqual(((ushort)2, Phase.Up), phases[5]);
        }

        [Test]
        public void ClosingBeforeTheFirstUpdateDoesNotPerformTheRetiredValueAction()
        {
            Set(first.leftStick, Vector2.up);
            Assert.AreEqual(Vector2.up, first.leftStick.ReadValue());
            var retired = new List<InputEvent>();
            var current = new List<InputEvent>();
            using var previous = session.OpenLocal(profile, 0, 1, retired.Add, device: first);
            var owned = OwnedCopy(previous);
            var action = owned.FindAction(profile.Bindings[1].Source.action.id);
            Assert.IsTrue(action.wantsInitialStateCheck);
            Assert.IsEmpty(retired);
            previous.Dispose();
            using var replacement = session.OpenLocal(profile, 0, 1, current.Add, device: first);
            var retiredActuations = 0;
            void ObserveRetiredAction(object candidate, InputActionChange change)
            {
                if (ReferenceEquals(candidate, action) && change == InputActionChange.ActionPerformed)
                    retiredActuations++;
            }

            InputSystem.onActionChange += ObserveRetiredAction;
            try
            {
                InputSystem.Update();
            }
            finally
            {
                InputSystem.onActionChange -= ObserveRetiredAction;
            }

            Assert.IsTrue(owned == null);
            Assert.IsEmpty(retired);
            Assert.AreEqual(1, current.Count, "The replacement must observe the same already-held control.");
            Assert.AreEqual(2, current[0].Value.Action);
            Assert.AreEqual(Phase.Value, current[0].Value.Phase);
            Assert.AreEqual(32767, current[0].Value.Y);
            Assert.AreEqual(0, retiredActuations, "The retired action must not perform its initial state check.");
        }

        [Test]
        public void ClosingFromGlobalActionChangeDefersDestructionAndDropsTheOldOwner()
        {
            var retired = new List<InputEvent>();
            var adjacent = new List<InputEvent>();
            var replacement = new List<InputEvent>();
            var runtime = world.EntityManager.GetComponentData<InputRuntime>(session.Entity);
            using var neighbor = session.OpenLocal(profile, 1023, 2, adjacent.Add, device: second);
            Press(second.buttonSouth);
            var previous = CloseFromGlobalActionChange(retired, out var owned, out var stayedAlive);
            Assert.IsTrue(stayedAlive, "The owned copy must outlive the native callback.");
            Assert.AreEqual(1, runtime.State.LocalPlayers);
            var oldAction = owned.FindAction(profile.Bindings[0].Source.action.id);
            var oldActuations = 0;
            void ObserveOldAction(object action, InputActionChange change)
            {
                if (ReferenceEquals(action, oldAction) && change == InputActionChange.ActionPerformed)
                    oldActuations++;
            }

            InputSystem.onActionChange += ObserveOldAction;
            try
            {
                Release(first.buttonSouth, queueEventOnly: true);
                Press(first.buttonSouth, queueEventOnly: true);
                Release(first.buttonSouth, queueEventOnly: true);
                InputSystem.Update();
            }
            finally
            {
                InputSystem.onActionChange -= ObserveOldAction;
            }
            Assert.AreEqual(0, oldActuations, "The retired asset must be disabled before processing new input.");
            Assert.IsTrue(owned == null);
            System.GC.Collect();
            Assert.IsFalse(previous.IsAlive, "No session or deferred callback may retain the closed feed.");

            using var current = session.OpenLocal(profile, 0, 1, replacement.Add, device: first);
            PressAndRelease(first.buttonSouth);
            Release(second.buttonSouth);
            Assert.AreEqual(2, retired.Count);
            Assert.AreEqual(Phase.Down, retired[0].Value.Phase);
            Assert.AreEqual(Phase.Cancel, retired[1].Value.Phase);
            Assert.AreEqual(2, replacement.Count);
            Assert.AreEqual(Phase.Down, replacement[0].Value.Phase);
            Assert.AreEqual(Phase.Up, replacement[1].Value.Phase);
            Assert.AreEqual(0, replacement[0].Seat);
            Assert.AreEqual(1u, replacement[0].Generation);
            Assert.AreEqual(2, adjacent.Count);
            Assert.AreEqual(Phase.Down, adjacent[0].Value.Phase);
            Assert.AreEqual(Phase.Up, adjacent[1].Value.Phase);
            Assert.AreEqual(2, runtime.State.LocalPlayers);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        System.WeakReference CloseFromGlobalActionChange(List<InputEvent> retired, out InputActionAsset owned, out bool stayedAlive)
        {
            using var prior = session.OpenLocal(profile, 0, 1, retired.Add, device: first);
            var copy = OwnedCopy(prior);
            using var trigger = new InputAction(binding: "<Gamepad>/buttonWest", type: InputActionType.Button);
            trigger.Enable();
            Press(first.buttonSouth);
            Press(second.buttonWest);
            var calls = 0;
            var survived = false;
            void OnActionChange(object action, InputActionChange change)
            {
                if (!ReferenceEquals(action, trigger) || change != InputActionChange.ActionCanceled) return;
                calls++;
                prior.Dispose();
                survived = copy != null;
            }

            InputSystem.onActionChange += OnActionChange;
            try
            {
                Release(second.buttonWest);
            }
            finally
            {
                InputSystem.onActionChange -= OnActionChange;
            }
            Assert.AreEqual(1, calls);
            owned = copy;
            stayedAlive = survived;
            return new System.WeakReference(prior);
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

    public sealed class InputSessionLifecycleTests
    {
        [UnityTearDown]
        public IEnumerator ReturnToEditMode()
        {
            if (Application.isPlaying) yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator DestroyedSessionCannotRecreateAnInputWorld()
        {
            bool reload = !UnityEditor.EditorSettings.enterPlayModeOptionsEnabled ||
                (UnityEditor.EditorSettings.enterPlayModeOptions & UnityEditor.EnterPlayModeOptions.DisableDomainReload) == 0;
            yield return new EnterPlayMode(reload);
            Assert.IsTrue(Application.isPlaying);
            using var world = new Unity.Entities.World("Session retirement lifecycle");
            var program = ScriptableObject.CreateInstance<InputProgram>();
            var neighborHost = new GameObject("Live session neighbor");
            neighborHost.SetActive(false);
            var neighborOwner = neighborHost.AddComponent<InputSession>();
            try
            {
                program.Limits.Seats = 1024;
                neighborOwner.Program = program;
                neighborOwner.Initialize(world);
                var runtime = world.EntityManager.GetComponentData<InputRuntime>(neighborOwner.Entity);
                for (ushort i = 0; i < 16; i++) Assert.IsTrue(runtime.State.Join(i, 1));
                Assert.IsTrue(runtime.State.Join(1023, 2));
                var manager = world.EntityManager;
                using var sessions = manager.CreateEntityQuery(ComponentType.ReadOnly<InputClock>());
                int baseline = sessions.CalculateEntityCount();
                var neighbor = neighborOwner.Entity;
                ulong digest = manager.GetComponentData<InputRuntime>(neighbor).State.Digest();
                var host = new GameObject("Retired session");
                host.SetActive(false);
                var retired = host.AddComponent<InputSession>();
                retired.Program = program;
                try
                {
                    retired.Initialize(world);
                    host.SetActive(true);
                    Assert.IsTrue(retired.IsLive);
                    Assert.AreEqual(baseline + 1, sessions.CalculateEntityCount());

                    var firstEntity = retired.Entity;
                    InputSimulation.Destroy(manager, firstEntity);
                    Assert.IsFalse(retired.IsLive);
                    retired.Initialize(world);
                    var replacement = retired.Entity;
                    Assert.AreNotEqual(firstEntity, replacement);
                    Assert.IsTrue(retired.IsLive);
                    Assert.AreEqual(baseline + 1, sessions.CalculateEntityCount());

                    Object.DestroyImmediate(retired);
                    Assert.IsTrue(retired == null);
                    Assert.IsFalse(ReferenceEquals(retired, null));
                    Assert.IsFalse(manager.Exists(replacement));
                    Assert.AreEqual(baseline, sessions.CalculateEntityCount());

                    System.Exception error = null;
                    try { retired.Initialize(world); }
                    catch (System.Exception caught) { error = caught; }
                    int count = sessions.CalculateEntityCount();
                    var actual = new[] { error?.GetType().Name ?? "No exception", count.ToString() };
                    Assert.IsTrue(manager.Exists(neighbor));
                    Assert.AreEqual(digest, manager.GetComponentData<InputRuntime>(neighbor).State.Digest());
                    CollectionAssert.AreEqual(new[] { "ObjectDisposedException", baseline.ToString() },
                        actual, "Destroyed component must not create another input entity");
                }
                finally
                {
                    if (retired != null) Object.DestroyImmediate(retired);
                    InputSimulation.Destroy(manager, retired.Entity);
                    Object.DestroyImmediate(host);
                }
                Assert.AreEqual(baseline, sessions.CalculateEntityCount());
                Assert.AreEqual(digest, manager.GetComponentData<InputRuntime>(neighbor).State.Digest());
            }
            finally
            {
                InputSimulation.Destroy(world.EntityManager, neighborOwner.Entity);
                Object.DestroyImmediate(neighborHost);
                Object.DestroyImmediate(program);
            }
        }
    }

}
