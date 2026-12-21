using System.Collections.Generic;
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
