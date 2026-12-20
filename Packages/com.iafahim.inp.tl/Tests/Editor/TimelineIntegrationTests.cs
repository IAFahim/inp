using Inp.UnityHost;
using NUnit.Framework;
using Tl;
using Tl.Unity;
using Unity.Entities;

namespace Inp.Timeline.Tests
{
    public unsafe class TimelineIntegrationTests
    {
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
