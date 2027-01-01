using Inp.UnityHost;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tl.Generated;
using Tl.Unity.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Timeline;
using NUnit.Framework;
using Tl;
using Tl.Unity;
using Unity.Entities;

namespace Inp.Timeline.Tests
{
    public unsafe class TimelineIntegrationTests
    {
        [Test]
        public void InputWindowAppearsInTheTimelineMenu()
        {
            const string stub = "Inp_Timeline_InputWindowClip_TlMenu";
            const string mirror = "Tl.Generated.Inp_Timeline_InputWindowClip_TlData, Inp.Timeline";
            var wanted = TlMenuStubFiles.Wanted();
            Assert.IsTrue(wanted.ContainsKey(stub + ".cs"));
            Assert.AreEqual(TlMenuStubFiles.Text(stub, "Input/Window", mirror), wanted[stub + ".cs"]);
            var template = TlMenuStubs.Template(mirror);
            Assert.AreEqual("Input/Window", template.MenuName);
            Assert.AreEqual(typeof(InputWindowClip), template.ClipType);
        }

        static TlLibrary BakeWindow(out string libraryName)
        {
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/InputWindowTest.playable");
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            AssetDatabase.CreateAsset(timeline, path);
            try
            {
                Undo.IncrementCurrentGroup();
                var menu = System.Type.GetType("Tl.Generated.Inp_Timeline_InputWindowClip_TlMenu, Tl.Generated.Menus.Editor", true);
                var track = TlTrackSwap.Replace((TlMenuTrack)timeline.CreateTrack(menu, null, "Window"));
                var clip = track.CreateClip<TlClip>();
                clip.start = 2 / 60.0;
                clip.duration = 3 / 60.0;
                var asset = (TlClip)clip.asset;
                var data = (Inp_Timeline_InputWindowClip_TlData)asset.Data;
                Assert.AreEqual(0u, data.Window);
                data.Window = 17;
                EditorUtility.SetDirty(asset);
                EditorUtility.SetDirty(track);
                EditorUtility.SetDirty(timeline);
                AssetDatabase.SaveAssetIfDirty(timeline);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                var reopened = AssetDatabase.LoadAssetAtPath<TimelineAsset>(path);
                libraryName = reopened.name;
                var saved = reopened.GetOutputTracks().Single().GetClips().Single();
                var restored = (Inp_Timeline_InputWindowClip_TlData)((TlClip)saved.asset).Data;
                Assert.AreEqual(17u, restored.Window);
                Assert.AreEqual(2, TlTimelinePacker.Ticks(saved.start, 60));
                Assert.AreEqual(5, TlTimelinePacker.Ticks(saved.end, 60));

                string directory = Path.Combine(Path.GetTempPath(), System.Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                try
                {
                    string name = TlExport.ExportJson(new[] { reopened }, directory).Single();
                    string json = File.ReadAllText(Path.Combine(directory, name + ".json"));
                    StringAssert.IsMatch(@"""Window""\s*:\s*17\b", json);
                }
                finally
                {
                    Directory.Delete(directory, true);
                }

                var baker = default(TlBaker);
                using var blob = TlTimelinePacker.Pack(reopened, 60, TlTimelinePacker.Catalog, ref baker, reopened, out _);
                using var library = new TlLibrary();
                var errors = new List<string>();
                Assert.IsTrue(library.Add(new[] { blob }, errors), string.Join("\n", errors));
                return TlLibrary.FromBytes(library.Bytes);
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
            }
        }

        [Test]
        public void SavedWindowGatesLivePressesAcrossPlaybackSeekRebindAndDespawn()
        {
            using var library = BakeWindow(out string libraryName);
            using var ecs = new Unity.Entities.World("Input Window playback");
            var manager = ecs.EntityManager;
            library.Publish(manager);
            ushort id = library.Find(libraryName);
            Assert.AreNotEqual(0, id);
            var session = InputSimulation.Create(manager, new Config
            {
                Seats = 1, Actions = 1, Routes = 2, Rules = 1, History = 32, HistoryTicks = 8, Signals = 4
            }, 8);
            var runtime = manager.GetComponentData<InputRuntime>(session);
            Assert.IsTrue(runtime.State.Join(0, 1));
            Assert.IsTrue(runtime.State.Bind(0, 0, 1, 13, 1));
            Assert.IsTrue(runtime.State.Bind(1, 0, 1, 14, 1));
            manager.GetBuffer<InputRule>(session).Add(new InputRule
            {
                Value = new Rule { Route = -1, Window = 17, StepCount = 1, Id = 5, Fire = Fire.EachMatch }
            });
            manager.GetBuffer<InputStep>(session).Add(new InputStep { Value = Step.Press(0) });

            Entity Play(int route)
            {
                var scene = new TlSceneData();
                scene.Entities.Add(new TlSceneData.EntityData());
                var actor = TlSceneRun.Spawn(manager, scene)[0];
                manager.AddBuffer<TimelineEvent<WindowVisit>>(actor);
                Assert.IsTrue(TimelineBinding.Bind(manager, actor, session, route));
                manager.GetBuffer<TimelineRequest>(actor).Add(TimelineRequest.Start(0, id));
                return actor;
            }

            var actor = Play(0);
            var input = ecs.GetExistingSystem<InputSimulationSystem>();
            var reach = ecs.CreateSystem<TlKindReachSystem>();
            var requests = ecs.CreateSystem<TimelineRequestSystem>();
            var advance = ecs.CreateSystem<TimelineAdvanceSystem>();
            var kinds = ecs.CreateSystem<TimelineKindTickSystem>();
            var events = ecs.CreateSystem<TlKindSystem<TlAuto_Inp_Timeline_Jobs>>();
            var gates = ecs.CreateSystem<TimelineWindowSystem>();

            void Tick(params uint[] targets)
            {
                long tick = manager.GetComponentData<InputClock>(session).NextTick;
                Assert.IsTrue(InputSimulation.Enqueue(manager, session, tick,
                    new InputEvent { Generation = 1, Value = Sample.Button(0, true) }));
                Assert.IsTrue(InputSimulation.Enqueue(manager, session, tick,
                    new InputEvent { Generation = 1, Value = Sample.Button(0, false) }));
                input.Update(ecs.Unmanaged);
                Assert.AreEqual(tick + 1, manager.GetComponentData<InputClock>(session).NextTick);
                var signals = manager.GetBuffer<InputSignal>(session);
                Assert.AreEqual(targets.Length, signals.Length, "input tick " + tick);
                for (int i = 0; i < targets.Length; i++)
                {
                    Assert.AreEqual(targets[i], signals[i].Value.Target);
                    Assert.AreEqual(5u, signals[i].Value.Id);
                    Assert.AreEqual(tick, signals[i].Value.Tick);
                }
                reach.Update(ecs.Unmanaged);
                requests.Update(ecs.Unmanaged);
                advance.Update(ecs.Unmanaged);
                kinds.Update(ecs.Unmanaged);
                events.Update(ecs.Unmanaged);
                gates.Update(ecs.Unmanaged);
                manager.CompleteAllTrackedJobs();
                Assert.AreEqual(0, manager.GetComponentData<InputClock>(session).Overflow);
            }

            Tick();
            Assert.AreEqual(0, manager.GetBuffer<InputWindow>(session).Length);
            Tick();
            var opened = manager.GetBuffer<InputWindow>(session)[0].Value;
            Assert.AreEqual(17u, opened.Id);
            Assert.AreEqual(2, opened.Start);
            Tick(13);
            Assert.AreEqual(opened.Activation, manager.GetBuffer<InputWindow>(session)[0].Value.Activation);
            Tick(13);
            Tick(13);
            Assert.AreEqual(0, manager.GetBuffer<InputWindow>(session).Length);
            Tick();

            manager.GetBuffer<TimelineRequest>(actor).Add(TimelineRequest.Start(0, id));
            Tick();
            Tick();
            Tick(13);
            manager.GetBuffer<TimelineRequest>(actor).Add(TimelineRequest.Seek(0, id, 0));
            Tick(13);
            Assert.AreEqual(0, manager.GetBuffer<InputWindow>(session).Length);
            Tick();
            Assert.AreEqual(1, TimelineTicks.Dense(manager).TickOf(manager.GetBuffer<Tl.Unity.Playback>(actor), id));
            manager.DestroyEntity(actor);

            actor = Play(0);
            var neighbour = Play(1);
            Tick();
            Tick();
            Tick(13, 14);
            manager.DestroyEntity(neighbour);
            Assert.IsTrue(TimelineBinding.Bind(manager, actor, session, 1));
            Tick(13, 14);
            Tick(14);
            manager.DestroyEntity(actor);
            Tick();
        }

        static TlLibrary BakeGroupWindows(out string libraryName)
        {
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/InputGroupWindowTest.playable");
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            AssetDatabase.CreateAsset(timeline, path);
            try
            {
                Undo.IncrementCurrentGroup();
                var menu = System.Type.GetType("Tl.Generated.Inp_Timeline_InputWindowClip_TlMenu, Tl.Generated.Menus.Editor", true);
                var track = TlTrackSwap.Replace((TlMenuTrack)timeline.CreateTrack(menu, null, "Window"));

                void Add(uint window, int start)
                {
                    var clip = track.CreateClip<TlClip>();
                    clip.start = start / 60.0;
                    clip.duration = 2 / 60.0;
                    var asset = (TlClip)clip.asset;
                    var data = (Inp_Timeline_InputWindowClip_TlData)asset.Data;
                    data.Window = window;
                    EditorUtility.SetDirty(asset);
                }

                Add(10, 2);
                Add(20, 4);
                EditorUtility.SetDirty(track);
                EditorUtility.SetDirty(timeline);
                AssetDatabase.SaveAssetIfDirty(timeline);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                var reopened = AssetDatabase.LoadAssetAtPath<TimelineAsset>(path);
                libraryName = reopened.name;
                var clips = reopened.GetOutputTracks().Single().GetClips().OrderBy(c => c.start).ToArray();
                Assert.AreEqual(2, clips.Length);
                for (int i = 0; i < clips.Length; i++)
                {
                    var data = (Inp_Timeline_InputWindowClip_TlData)((TlClip)clips[i].asset).Data;
                    Assert.AreEqual(10u + (uint)i * 10u, data.Window);
                    Assert.AreEqual(2u + (uint)i * 2u, TlTimelinePacker.Ticks(clips[i].start, 60));
                    Assert.AreEqual(4u + (uint)i * 2u, TlTimelinePacker.Ticks(clips[i].end, 60));
                }

                var baker = default(TlBaker);
                using var blob = TlTimelinePacker.Pack(reopened, 60, TlTimelinePacker.Catalog, ref baker, reopened, out _);
                using var library = new TlLibrary();
                var errors = new List<string>();
                Assert.IsTrue(library.Add(new[] { blob }, errors), string.Join("\n", errors));
                return TlLibrary.FromBytes(library.Bytes);
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SavedGroupWindowsRetainTheBufferedReleaseAcrossSlotHandover(bool reuse)
        {
            using var library = BakeGroupWindows(out string libraryName);
            using var ecs = new Unity.Entities.World("Input group window handover");
            var manager = ecs.EntityManager;
            library.Publish(manager);
            ushort id = library.Find(libraryName);
            Assert.AreNotEqual(0, id);
            var session = InputSimulation.Create(manager, new Config
            {
                Seats = 1, Actions = 2, Routes = 1, Rules = 3, History = 16, HistoryTicks = 8, Signals = 4
            }, 8);
            var runtime = manager.GetComponentData<InputRuntime>(session);
            Assert.IsTrue(runtime.State.Join(0, 1));
            Assert.IsTrue(runtime.State.Bind(0, 0, 1, 42, 7));

            Rule Check(uint ruleId, int slot, uint window, int group, int priority, int step, int lookback)
                => new Rule
                {
                    Route = 0, Id = ruleId, Slot = slot, Window = window, Group = group, Priority = priority,
                    FirstStep = step, StepCount = 1, Lookback = lookback, Fire = Fire.EachMatch
                };

            int freshSlot = reuse ? 1 : 2;
            var rules = manager.GetBuffer<InputRule>(session);
            rules.Add(new InputRule { Value = Check(101, 0, 10, 7, -1, 0, 0) });
            rules.Add(new InputRule { Value = Check(202, 1, 10, 7, 0, 1, 4) });
            rules.Add(new InputRule { Value = Check(303, freshSlot, 20, 9, 0, 1, 5) });
            var steps = manager.GetBuffer<InputStep>(session);
            steps.Add(new InputStep { Value = Step.Pulse(1) });
            steps.Add(new InputStep { Value = Step.Release(0, 1) });

            var scene = new TlSceneData();
            scene.Entities.Add(new TlSceneData.EntityData());
            var actor = TlSceneRun.Spawn(manager, scene)[0];
            manager.AddBuffer<TimelineEvent<WindowVisit>>(actor);
            Assert.IsTrue(TimelineBinding.Bind(manager, actor, session, 0));
            manager.GetBuffer<TimelineRequest>(actor).Add(TimelineRequest.Start(0, id));

            var input = ecs.GetExistingSystem<InputSimulationSystem>();
            var reach = ecs.CreateSystem<TlKindReachSystem>();
            var requests = ecs.CreateSystem<TimelineRequestSystem>();
            var advance = ecs.CreateSystem<TimelineAdvanceSystem>();
            var kinds = ecs.CreateSystem<TimelineKindTickSystem>();
            var events = ecs.CreateSystem<TlKindSystem<TlAuto_Inp_Timeline_Jobs>>();
            var gates = ecs.CreateSystem<TimelineWindowSystem>();

            void InputTick(long tick, Sample? sample = null)
            {
                Assert.AreEqual(tick, manager.GetComponentData<InputClock>(session).NextTick);
                if (sample.HasValue)
                    Assert.IsTrue(InputSimulation.Enqueue(manager, session, tick, new InputEvent
                    {
                        Seat = 0, Generation = 1, Value = sample.Value
                    }));
                input.Update(ecs.Unmanaged);
                manager.CompleteAllTrackedJobs();
                var clock = manager.GetComponentData<InputClock>(session);
                Assert.AreEqual(Status.Ok, clock.LastStatus);
                Assert.AreEqual(tick + 1, clock.NextTick);
                Assert.AreEqual(0, clock.Overflow);
                Assert.AreEqual(1, clock.RanInBurst);
                Assert.AreEqual(0, manager.GetBuffer<QueuedInput>(session).Length);
            }

            void WindowIs(uint window, long start)
            {
                var windows = manager.GetBuffer<InputWindow>(session);
                Assert.AreEqual(window == 0 ? 0 : 1, windows.Length);
                if (window == 0) return;
                var w = windows[0].Value;
                Assert.AreEqual(0, w.Route);
                Assert.AreEqual(window, w.Id);
                Assert.AreEqual(start, w.Start);
                Assert.AreEqual((uint)start + 1u, w.Activation);
            }

            void TimelineTick(uint window, long start, byte enter)
            {
                reach.Update(ecs.Unmanaged);
                requests.Update(ecs.Unmanaged);
                advance.Update(ecs.Unmanaged);
                kinds.Update(ecs.Unmanaged);
                events.Update(ecs.Unmanaged);
                manager.CompleteAllTrackedJobs();
                var visits = manager.GetBuffer<TimelineEvent<WindowVisit>>(actor);
                Assert.AreEqual(window == 0 ? 0 : 1, visits.Length, "Generated visit count");
                if (window != 0)
                {
                    Assert.AreEqual(window, visits[0].Record.Value.Window);
                    Assert.AreEqual(enter, visits[0].Record.Value.Enter);
                }
                var tick = manager.GetComponentData<TimelineKindTick>(kinds);
                Assert.AreEqual(0, tick.ManagedRuns, "Require synchronous native TL tick");
                Assert.AreEqual(0, tick.DroppedStarts);
                Assert.AreEqual(0, tick.DroppedPulses);
                gates.Update(ecs.Unmanaged);
                manager.CompleteAllTrackedJobs();
                Assert.AreEqual(0, manager.GetBuffer<TimelineEvent<WindowVisit>>(actor).Length);
                Assert.AreEqual(0, manager.GetComponentData<InputClock>(session).Overflow);
                Assert.AreEqual(manager.GetComponentData<InputClock>(session).NextTick,
                    manager.GetComponentData<WindowClock>(session).LastTick);
                WindowIs(window, start);
            }

            void SignalIs(Signal signal, long tick, uint ruleId, int slot, uint activation, ushort action, Phase phase)
            {
                Assert.AreEqual(tick, signal.Tick);
                Assert.AreEqual(0, signal.Route);
                Assert.AreEqual(0, signal.Seat);
                Assert.AreEqual(1u, signal.Generation);
                Assert.AreEqual(42u, signal.Target);
                Assert.AreEqual(7u, signal.TargetGeneration);
                Assert.AreEqual(ruleId, signal.Id);
                Assert.AreEqual(slot, signal.Slot);
                Assert.AreEqual(activation, signal.Activation);
                Assert.AreEqual(0u, signal.Order);
                Assert.AreEqual(Outcome.Action, signal.Outcome);
                Assert.AreEqual(0, signal.Argument);
                Assert.AreEqual(action, signal.Value.Action);
                Assert.AreEqual(phase, signal.Value.Phase);
                Assert.AreEqual(0, signal.Value.X);
                Assert.AreEqual(0, signal.Value.Y);
                Assert.AreEqual(0, signal.Value.Z);
                Assert.AreEqual(0, signal.Value.W);
                Assert.AreEqual(0u, signal.Value.Contact);
            }

            void Winner(long tick)
            {
                var signals = manager.GetBuffer<InputSignal>(session);
                Assert.AreEqual(1, signals.Length);
                SignalIs(signals[0].Value, tick, 101, 0, 3, 1, Phase.Pulse);
            }

            void BufferedRelease()
            {
                var live = manager.GetComponentData<InputRuntime>(session).State;
                int count = 0;
                for (int i = 0; i < live.HistoryCount(0); i++)
                {
                    Assert.IsTrue(live.TryHistory(0, i, out HistoryEvent row));
                    if (row.Value.Action != 0 || row.Value.Phase != Phase.Up) continue;
                    Assert.AreEqual(1L, row.Tick);
                    Assert.AreEqual(0L, row.HeldSince);
                    Assert.AreEqual(0, row.Consumed);
                    count++;
                }
                Assert.AreEqual(1, count);
            }

            InputTick(0, Sample.Button(0, true));
            Assert.AreEqual(0, manager.GetBuffer<InputSignal>(session).Length);
            TimelineTick(0, 0, 0);
            InputTick(1, Sample.Button(0, false));
            Assert.AreEqual(0, manager.GetBuffer<InputSignal>(session).Length);
            TimelineTick(10, 2, 1);
            InputTick(2, new Sample { Action = 1, Phase = Phase.Pulse });
            Winner(2);
            TimelineTick(10, 2, 0);
            InputTick(3, new Sample { Action = 1, Phase = Phase.Pulse });
            Winner(3);
            TimelineTick(20, 4, 1);
            BufferedRelease();

            void FrozenGate()
            {
                WindowIs(20, 4);
                Assert.AreEqual(4L, manager.GetComponentData<WindowClock>(session).LastTick);
                var previous = manager.GetBuffer<PreviousWindow>(session);
                Assert.AreEqual(1, previous.Length);
                Assert.AreEqual(10u, previous[0].Value.Id);
                Assert.AreEqual(0, previous[0].Value.Route);
                Assert.AreEqual(2L, previous[0].Value.Start);
                Assert.AreEqual(3u, previous[0].Value.Activation);
                Assert.AreEqual(0, manager.GetBuffer<TimelineEvent<WindowVisit>>(actor).Length);
            }

            FrozenGate();
            var before = manager.GetComponentData<InputRuntime>(session).State;
            int playingTick = TimelineTicks.Dense(manager).TickOf(manager.GetBuffer<Tl.Unity.Playback>(actor), id);
            Assert.GreaterOrEqual(playingTick, 0);
            using var image = new Unity.Collections.NativeArray<byte>(checked((int)before.SnapshotBytes), Unity.Collections.Allocator.Temp);
            void* bytes = Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafePtr(image);
            const ulong schema = 26;
            Assert.IsTrue(before.Capture(bytes, image.Length, schema));

            int Fresh()
            {
                InputTick(4);
                FrozenGate();
                Assert.AreEqual(playingTick, TimelineTicks.Dense(manager).TickOf(manager.GetBuffer<Tl.Unity.Playback>(actor), id));
                BufferedRelease();
                var signals = manager.GetBuffer<InputSignal>(session);
                Assert.That(signals.Length, Is.InRange(0, 1));
                if (signals.Length == 1)
                    SignalIs(signals[0].Value, 4, 303, freshSlot, 5, 0, Phase.Up);
                return signals.Length;
            }

            int first = Fresh();
            ulong digest = manager.GetComponentData<InputRuntime>(session).State.Digest();
            Assert.IsTrue(InputSimulation.Restore(manager, session, bytes, image.Length, schema));
            Assert.AreEqual(4L, manager.GetComponentData<InputClock>(session).NextTick);
            FrozenGate();
            int replayed = Fresh();
            Assert.AreEqual(first, replayed);
            Assert.AreEqual(digest, manager.GetComponentData<InputRuntime>(session).State.Digest());
            TestContext.WriteLine($"Inp26NativeGroup reuse={reuse} slot={freshSlot} first={first} replay={replayed} gate=20/4/5 burst={manager.GetComponentData<InputClock>(session).RanInBurst}");
            Assert.AreEqual(1, first, "Fresh window must retain the unconsumed release despite old group loss");
            TimelineTick(20, 4, 0);
            InputTick(5);
            Assert.AreEqual(0, manager.GetBuffer<InputSignal>(session).Length);
        }

        static void Execute(ref Events<WindowVisit> stream, ushort offset, FrameFlags flags)
        {
            var clip = new InputWindowClip { Window = 17 };
            var raw = new Tl.Frame<TlNoSettings<InputWindowClip>, InputWindowClip>(
                default, clip, (ushort)(10 + offset), 3, offset, 0, flags);
            var frame = new TlFrame<InputWindowClip>(raw);
            InputWindowTrack.ExecuteActive(frame, ref stream);
        }

        [Test]
        public void ReverseSyntheticAndInterruptedFramesDoNotOpenChecks()
        {
            byte* header = stackalloc byte[Events<WindowVisit>.HeaderBytes];
            EventRecord<WindowVisit>* rows = stackalloc EventRecord<WindowVisit>[3];
            var stream = new Events<WindowVisit>(header, rows, 3);
            stream.Bind(8, 1);
            Execute(ref stream, 0, FrameFlags.Reverse);
            Execute(ref stream, 0, FrameFlags.Synthetic);
            Execute(ref stream, 0, FrameFlags.Interrupted);
            Assert.AreEqual(0, stream.Count);
            Execute(ref stream, 0, FrameFlags.ClipStart);
            Execute(ref stream, 1, FrameFlags.None);
            Execute(ref stream, 2, FrameFlags.ClipEnd);
            Assert.AreEqual(3, stream.Count);
            Assert.AreEqual(0, stream.Dropped);
            Assert.AreEqual(1, stream.Item(0).Value.Enter);
            Assert.AreEqual(0, stream.Item(1).Value.Enter);
            Assert.AreEqual(0, stream.Item(2).Value.Enter);
            Assert.AreEqual(17u, stream.Item(2).Value.Window);
        }

        [Test]
        public void AWindowConsumesEarlierInputOnTheBoundRouteOnly()
        {
            using var ecs = new Unity.Entities.World("inp timeline");
            var manager = ecs.EntityManager;
            var config = new Config
            {
                Seats = 1, Actions = 4, Routes = 2, Rules = 2, History = 16, HistoryTicks = 8, Signals = 8
            };
            var session = InputSimulation.Create(manager, config, 16);
            var source = manager.CreateEntity();
            var runtime = manager.GetComponentData<InputRuntime>(session);
            Assert.IsTrue(runtime.State.Join(0, 1));
            Assert.IsTrue(runtime.State.Bind(0, 0, 1, 13, 2));
            Assert.IsTrue(runtime.State.Bind(1, 0, 1, 14, 2));
            Assert.IsTrue(TimelineBinding.Bind(manager, source, session, 1));
            manager.AddBuffer<TimelineEvent<WindowVisit>>(source);
            manager.GetBuffer<InputRule>(session).Add(new InputRule
            {
                Value = new Rule { Window = 17, Route = -1, StepCount = 1, Lookback = 3, Consume = 1, Id = 5 }
            });
            manager.GetBuffer<InputStep>(session).Add(new InputStep { Value = Step.Press(0) });
            Assert.IsTrue(InputSimulation.Enqueue(manager, session, 0,
                new InputEvent { Generation = 1, Value = Sample.Button(0, true) }));
            var input = ecs.GetExistingSystem<InputSimulationSystem>();
            var timeline = ecs.GetOrCreateSystem<TimelineWindowSystem>();
            input.Update(ecs.Unmanaged);
            Assert.AreEqual(0, manager.GetBuffer<InputSignal>(session).Length);
            var visits = manager.GetBuffer<TimelineEvent<WindowVisit>>(source);
            byte* header = stackalloc byte[Events<WindowVisit>.HeaderBytes];
            EventRecord<WindowVisit>* rows = stackalloc EventRecord<WindowVisit>[3];
            var stream = new Events<WindowVisit>(header, rows, 3);
            stream.Bind(source.Index, 0);
            for (ushort i = 0; i < 3; i++)
            {
                Execute(ref stream, i, FrameFlags.None);
                visits.Add(new TimelineEvent<WindowVisit> { Record = stream.Item(i) });
            }
            timeline.Update(ecs.Unmanaged);
            Assert.AreEqual(1, manager.GetBuffer<InputWindow>(session).Length);
            input.Update(ecs.Unmanaged);
            var signals = manager.GetBuffer<InputSignal>(session);
            Assert.AreEqual(1, signals.Length);
            Assert.AreEqual(14u, signals[0].Value.Target);
            timeline.Update(ecs.Unmanaged);
            Assert.AreEqual(0, manager.GetBuffer<InputWindow>(session).Length);
            input.Update(ecs.Unmanaged);
            Assert.AreEqual(0, manager.GetBuffer<InputSignal>(session).Length);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BindingRejectsDestroyedSessionDuringCleanupAndPreservesLiveRoutes(bool hadWindowBinding)
        {
            using var ecs = new Unity.Entities.World("inp timeline retired session");
            var manager = ecs.EntityManager;
            var config = new Config
            {
                Seats = 1, Actions = 1, Routes = 2, Rules = 1, History = 16, HistoryTicks = 8, Signals = 4
            };

            Entity Session(uint firstTarget)
            {
                var entity = InputSimulation.Create(manager, config, 8);
                var runtime = manager.GetComponentData<InputRuntime>(entity);
                Assert.IsTrue(runtime.State.Join(0, 1));
                Assert.IsTrue(runtime.State.Bind(0, 0, 1, firstTarget, 1));
                Assert.IsTrue(runtime.State.Bind(1, 0, 1, firstTarget + 1, 1));
                manager.GetBuffer<InputRule>(entity).Add(new InputRule
                {
                    Value = new Rule { Route = -1, Window = 17, StepCount = 1, Id = 5, Fire = Fire.EachMatch }
                });
                manager.GetBuffer<InputStep>(entity).Add(new InputStep { Value = Step.Press(0) });
                return entity;
            }

            Entity Source(Entity session, int route)
            {
                var source = manager.CreateEntity();
                manager.AddBuffer<TimelineEvent<WindowVisit>>(source);
                Assert.IsTrue(TimelineBinding.Bind(manager, source, session, route));
                return source;
            }

            void Visit(Entity source)
            {
                byte* header = stackalloc byte[Events<WindowVisit>.HeaderBytes];
                EventRecord<WindowVisit>* rows = stackalloc EventRecord<WindowVisit>[1];
                var stream = new Events<WindowVisit>(header, rows, 1);
                stream.Bind(source.Index, 0);
                Execute(ref stream, 0, FrameFlags.ClipStart);
                manager.GetBuffer<TimelineEvent<WindowVisit>>(source).Add(new TimelineEvent<WindowVisit> { Record = stream.Item(0) });
            }

            void Press(Entity session)
            {
                long tick = manager.GetComponentData<InputClock>(session).NextTick;
                Assert.IsTrue(InputSimulation.Enqueue(manager, session, tick, new InputEvent
                {
                    Generation = 1, Value = Sample.Button(0, true)
                }));
                Assert.IsTrue(InputSimulation.Enqueue(manager, session, tick, new InputEvent
                {
                    Generation = 1, Value = Sample.Button(0, false)
                }));
            }

            var live = Session(13);
            var retired = Session(90);
            var actor = Source(live, 1);
            var neighbor = Source(live, 0);
            if (hadWindowBinding) Source(retired, 0);
            var digest = manager.GetComponentData<InputRuntime>(live).State.Digest();
            manager.DestroyEntity(retired);

            // DestroyEntity leaves ICleanupComponentData until InputSimulationSystem retires it.
            Assert.IsTrue(manager.Exists(retired));
            Assert.IsTrue(manager.HasComponent<InputRuntime>(retired));
            Assert.IsTrue(manager.GetComponentData<InputRuntime>(retired).State.IsCreated);
            Assert.IsFalse(manager.HasComponent<InputClock>(retired));
            Assert.IsFalse(manager.HasBuffer<InputWindow>(retired));
            Assert.IsFalse(manager.HasComponent<WindowClock>(retired));
            Assert.IsFalse(manager.HasBuffer<PreviousWindow>(retired));
            TestContext.WriteLine("Retired session is a cleanup-only entity with its runtime still present");

            for (int attempt = 0; attempt < 3; attempt++)
            {
                bool bound = true;
                Assert.DoesNotThrow(() => { bound = TimelineBinding.Bind(manager, actor, retired, 0); });
                Assert.IsFalse(bound, "a destroyed session cannot own a playback binding");
                var binding = manager.GetComponentData<InputTimelineBinding>(actor);
                Assert.AreEqual(live, binding.Session);
                Assert.AreEqual(1, binding.Route);
                Assert.IsFalse(manager.HasComponent<WindowClock>(retired));
                Assert.IsFalse(manager.HasBuffer<PreviousWindow>(retired));
                Assert.AreEqual(digest, manager.GetComponentData<InputRuntime>(live).State.Digest());
            }

            var input = ecs.GetExistingSystem<InputSimulationSystem>();
            var timeline = ecs.GetOrCreateSystem<TimelineWindowSystem>();
            input.Update(ecs.Unmanaged);
            Assert.IsFalse(manager.Exists(retired), "the runtime is still cleaned up normally");
            Assert.IsFalse(TimelineBinding.Bind(manager, actor, retired, 0));

            Visit(actor);
            Visit(neighbor);
            timeline.Update(ecs.Unmanaged);
            Assert.AreEqual(2, manager.GetBuffer<InputWindow>(live).Length);
            Press(live);
            input.Update(ecs.Unmanaged);
            var signals = manager.GetBuffer<InputSignal>(live);
            Assert.AreEqual(2, signals.Length);
            Assert.AreEqual(13u, signals[0].Value.Target);
            Assert.AreEqual(14u, signals[1].Value.Target);

            var replacement = Session(23);
            Assert.IsTrue(TimelineBinding.Bind(manager, actor, replacement, 1));
            var neighborBinding = manager.GetComponentData<InputTimelineBinding>(neighbor);
            Assert.AreEqual(live, neighborBinding.Session);
            Assert.AreEqual(0, neighborBinding.Route);
            Visit(actor);
            Visit(neighbor);
            timeline.Update(ecs.Unmanaged);
            Assert.AreEqual(1, manager.GetBuffer<InputWindow>(live).Length);
            Assert.AreEqual(0, manager.GetBuffer<InputWindow>(live)[0].Value.Route);
            Assert.AreEqual(1, manager.GetBuffer<InputWindow>(replacement).Length);
            Assert.AreEqual(1, manager.GetBuffer<InputWindow>(replacement)[0].Value.Route);
            Press(live);
            Press(replacement);
            input.Update(ecs.Unmanaged);
            Assert.AreEqual(1, manager.GetBuffer<InputSignal>(live).Length);
            Assert.AreEqual(13u, manager.GetBuffer<InputSignal>(live)[0].Value.Target);
            Assert.AreEqual(1, manager.GetBuffer<InputSignal>(replacement).Length);
            Assert.AreEqual(24u, manager.GetBuffer<InputSignal>(replacement)[0].Value.Target);
        }

        [Test]
        public void MultipleCrossingsAreSortedAndARealRestartRearmsTheWindow()
        {
            Window* previous = stackalloc Window[1];
            previous[0] = new Window { Route = 1, Id = 7, Activation = 1, Start = 0 };
            Window* output = stackalloc Window[2];
            int count = 0;
            WindowVisit visit = new WindowVisit { Window = 7 };
            Assert.IsTrue(WindowSchedule.Visit(previous, 1, output, 2, ref count, 8, 1, visit));
            Assert.AreEqual(0, output[0].Start);
            Assert.IsTrue(WindowSchedule.Visit(previous, 1, output, 2, ref count, 8, 0, visit));
            visit.Enter = 1;
            Assert.IsTrue(WindowSchedule.Visit(previous, 1, output, 2, ref count, 8, 1, visit));
            Assert.AreEqual(2, count);
            Assert.AreEqual(0, output[0].Route);
            Assert.AreEqual(8, output[1].Start);
            Assert.IsFalse(WindowSchedule.Visit(previous, 1, output, 2, ref count, 8, 2, visit));
        }
    }
}
