using System;
using System.Collections.Generic;
using UnityEngine.InputSystem;
using Unity.Entities;
using UnityEngine;
using SimulationWorld = Unity.Entities.World;

namespace Inp.UnityHost
{
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-100)]
    public sealed class InputSession : MonoBehaviour
    {
        public InputProgram Program;
        public SimulationWorld Simulation { get; private set; }
        public Entity Entity { get; private set; }
        public bool IsLive => Simulation != null && Simulation.IsCreated &&
            Simulation.EntityManager.Exists(Entity) && Simulation.EntityManager.HasComponent<InputClock>(Entity);

        readonly HashSet<ushort> attached = new HashSet<ushort>();

        public InputFeed OpenLocal(InputBindings profile, ushort seat, uint generation, Action<InputEvent> receiver,
            PlayerInput player = null, InputDevice device = null)
        {
            if (!IsLive || profile == null) throw new InvalidOperationException("Initialize a session and assign action bindings.");
            var runtime = Simulation.EntityManager.GetComponentData<InputRuntime>(Entity);
            string error = profile.Validate(runtime.State.Limits.Actions);
            if (error != null) throw new ArgumentException(error);
            if (!runtime.State.Connected(seat, generation) || !attached.Add(seat))
                throw new InvalidOperationException("The seat must be connected and have no existing local feed.");
            if (!runtime.State.JoinLocal(seat, generation))
            {
                attached.Remove(seat);
                throw new InvalidOperationException($"At most {World.MaxLocalPlayers} local players can join this session.");
            }
            try
            {
                var feed = new InputFeed(profile, seat, generation, receiver, player, device);
                feed.OnClosed = () => CloseLocal(seat, generation);
                return feed;
            }
            catch
            {
                CloseLocal(seat, generation);
                throw;
            }
        }

        void CloseLocal(ushort seat, uint generation)
        {
            attached.Remove(seat);
            if (IsLive)
                Simulation.EntityManager.GetComponentData<InputRuntime>(Entity).State.ReleaseLocal(seat, generation);
        }

        void Awake()
        {
            if (Simulation == null) Initialize(SimulationWorld.DefaultGameObjectInjectionWorld);
        }

        public void Initialize(SimulationWorld simulation)
        {
            if (IsLive) throw new InvalidOperationException("This session already has an input world.");
            if (Program == null || simulation == null || !simulation.IsCreated)
                throw new InvalidOperationException("Assign an input program and initialize an ECS world first.");
            Entity = Program.Create(simulation.EntityManager);
            Simulation = simulation;
        }

        void OnDestroy()
        {
            if (Simulation != null && Simulation.IsCreated)
                InputSimulation.Destroy(Simulation.EntityManager, Entity);
        }
    }
}
