using System;
using System.Linq;
using Inp.UnityHost;
using NUnit.Framework;
using Tl.Generated;
using Tl.Unity;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace Inp.Timeline.Tests
{
    public sealed class InputWindowActorTests
    {
        GameObject root;
        GameObject effect;
        InputProgram program;
        TimelineAsset asset;
        PlayableDirector player;
        TlDirector director;
        InputWindowActor actor;

        [SetUp]
        public void CreateScene()
        {
            root = new GameObject("Fight");
            effect = new GameObject("Finisher");
            effect.transform.SetParent(root.transform);
            effect.SetActive(false);
            program = ScriptableObject.CreateInstance<InputProgram>();
            program.Routes = new[] { new RouteBinding { Generation = 1, Target = 45, TargetGeneration = 1 } };
            program.Checks = new[] { Check(0, 17), Check(1, 18) };
            asset = ScriptableObject.CreateInstance<TimelineAsset>();
            asset.durationMode = TimelineAsset.DurationMode.FixedLength;
            asset.fixedDuration = 3;
            player = root.AddComponent<PlayableDirector>();
            player.playOnAwake = false;
            player.timeUpdateMode = DirectorUpdateMode.Manual;
            player.playableAsset = asset;
            director = root.AddComponent<TlDirector>();
            actor = Actor();
            actor.OnMatch.AddListener(() => effect.SetActive(true));
        }

        static InputCheck Check(int slot, uint window)
        {
            return new InputCheck
            {
                Rule = new Rule { Slot = slot, Window = window, Id = window, Fire = Fire.EachMatch },
                Sequence = new[] { Step.Press(0) }
            };
        }

        InputWindowActor Actor()
        {
            var target = new GameObject("Listener");
            target.transform.SetParent(root.transform);
            var listener = target.AddComponent<InputWindowActor>();
            listener.Program = program;
            listener.CheckId = 17;
            return listener;
        }

        TlTrack Window(InputWindowActor listener, uint id, int start, int end)
        {
            var track = asset.CreateTrack<TlTrack>(null, "Input");
            track.Template = new Inp_Timeline_InputWindowClip_TlData();
            var clip = track.CreateClip<TlClip>();
            clip.start = start / 60.0;
            clip.duration = (end - start) / 60.0;
            ((Inp_Timeline_InputWindowClip_TlData)((TlClip)clip.asset).Data).Window = id;
            player.SetGenericBinding(track, listener.gameObject);
            return track;
        }

        void At(int tick)
        {
            director.Seek(tick / 60.0);
            Assert.IsNull(director.BindingError);
            Assert.AreEqual(tick, director.Tick);
            Assert.AreEqual(Status.Ok, actor.LastStatus);
        }

        [TearDown]
        public void Dispose()
        {
            Object.DestroyImmediate(root);
            foreach (var track in asset.GetOutputTracks().ToArray())
            {
                foreach (var clip in track.GetClips()) Object.DestroyImmediate(clip.asset);
                Object.DestroyImmediate(track);
            }
            Object.DestroyImmediate(asset);
            Object.DestroyImmediate(program);
        }

        [Test]
        public void PressChangesTheSceneOnlyOnEligibleTicksAndRewindReconstructsBothGates()
        {
            Window(actor, 17, 2, 6);
            Window(actor, 18, 4, 8);
            int count = 0;
            Signal last = default;
            actor.Emitted += signal => { count++; last = signal; };
            director.Play();
            At(0);
            actor.Press();
            At(2);
            Assert.IsFalse(effect.activeSelf);
            actor.Press();
            At(3);
            Assert.IsTrue(effect.activeSelf);
            Assert.AreEqual(45u, last.Target);
            Assert.AreEqual(3, last.Tick);
            Assert.AreEqual(1, count);
            actor.Press();
            At(3);
            Assert.AreEqual(1, count);
            At(5);
            Assert.AreEqual(4, last.Tick);
            Assert.AreEqual(2, count);
            actor.Press();
            At(6);
            Assert.AreEqual(4, count);
            actor.Press();
            At(7);
            Assert.AreEqual(18u, last.Id);
            Assert.AreEqual(5, count);
            actor.Press();
            At(10);
            Assert.AreEqual(6, count);
            actor.Press();
            At(11);
            Assert.AreEqual(6, count);
            effect.SetActive(false);
            actor.Press();
            At(4);
            Assert.AreEqual(6, count);
            Assert.IsFalse(effect.activeSelf);
            actor.Press();
            At(5);
            Assert.AreEqual(8, count);
            Assert.IsTrue(effect.activeSelf);
            director.Stop();
            Assert.IsFalse(actor.Enqueue(Sample.Button(0, true)));
        }

        [Test]
        public void DisableDestroyAndRebindLeaveAnotherTargetIndependent()
        {
            var other = Actor();
            var track = Window(actor, 17, 1, 60);
            Window(other, 18, 1, 60);
            int hits = 0;
            other.Emitted += value => hits += (int)value.Id;
            director.Play();
            At(3);
            actor.Press();
            actor.enabled = false;
            other.Press();
            At(4);
            Assert.AreEqual(18, hits);
            Assert.IsFalse(effect.activeSelf);
            actor.enabled = true;
            actor.Press();
            At(5);
            Assert.IsFalse(effect.activeSelf);
            actor.Press();
            At(6);
            Assert.IsTrue(effect.activeSelf);
            actor.Press();
            Object.DestroyImmediate(actor.gameObject);
            other.Press();
            director.Seek(7 / 60.0);
            Assert.AreEqual(36, hits);
            actor = Actor();
            player.SetGenericBinding(track, actor.gameObject);
            player.RebuildGraph();
            At(8);
            actor.Press();
            At(9);
            Assert.AreEqual(36, hits);
            int replacements = 0;
            actor.OnMatch.AddListener(() => replacements++);
            actor.Press();
            At(10);
            Assert.AreEqual(1, replacements);
            director.enabled = false;
            Assert.IsFalse(actor.Enqueue(Sample.Button(0, true)));
        }

        [Test]
        public void WarmDirectorAndInputChecksAllocateNoManagedMemory()
        {
            Window(actor, 17, 0, 120);
            director.Play();
            At(8);
            actor.Press();
            At(9);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 10; tick < 30; tick++)
            {
                actor.Press();
                director.Seek(tick / 60.0);
            }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.AreEqual(0L, bytes);
            Assert.AreEqual(29, director.Tick);
            Assert.AreEqual(Status.Ok, actor.LastStatus);
        }
    }
}
