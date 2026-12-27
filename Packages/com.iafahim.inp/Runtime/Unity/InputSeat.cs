using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Inp.UnityHost
{
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(100)]
    public sealed class InputSeat : MonoBehaviour
    {
        public InputSession Session;
        public InputBindings Profile;
        [Tooltip("Assign a PlayerInput to use its paired devices and current action map.")]
        public PlayerInput Player;
        public ushort Seat;
        public uint Generation = 1;
        InputFeed feed;
        InputSession owner;

        void OnEnable()
        {
            if (Session == null || !Session.IsLive || Profile == null)
                throw new InvalidOperationException("Assign a live session and an action bindings asset.");
            var manager = Session.Simulation.EntityManager;
            if (manager.GetComponentData<InputClock>(Session.Entity).Mode != ClockMode.FixedStep)
                throw new InvalidOperationException("Use InputFeed with a tick-stamping transport for external sessions.");
            owner = Session;
            feed = owner.OpenLocal(Profile, Seat, Generation, Queue, Player);
        }

        void Queue(InputEvent input)
        {
            if (owner == null || !owner.IsLive) return;
            var manager = owner.Simulation.EntityManager;
            var runtime = manager.GetComponentData<InputRuntime>(owner.Entity);
            if (!runtime.State.Connected(input.Seat, input.Generation)) return;
            var clock = manager.GetComponentData<InputClock>(owner.Entity);
            if (clock.Overflow == 0 && !InputSimulation.Enqueue(manager, owner.Entity, clock.NextTick, input))
                Debug.LogError("Input queue overflow. Recover the pending frame before advancing.", this);
        }

        void OnApplicationFocus(bool focused) => feed?.Focus(focused);

        void OnDisable()
        {
            feed?.Dispose();
            feed = null;
            owner = null;
        }
    }
}
