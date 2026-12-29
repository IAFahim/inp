using System;
using Inp.UnityHost;
using Tl.Unity;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Playables;

namespace Inp.Timeline
{
    [DisallowMultipleComponent, AddComponentMenu("inp/Input Window Actor")]
    public sealed unsafe class InputWindowActor : TlBinding<InputWindowClip>, ITlTickEnd
    {
        [Tooltip("Input checks and controls for this actor. Assign a program with one route.")]
        public InputProgram Program;
        [Tooltip("Run when the input program emits this check ID.")]
        public uint CheckId;
        public UnityEvent OnMatch = new UnityEvent();

        public event Action<Signal> Emitted;
        public override ITlTickEnd TickEnd => this;
        public Status LastStatus { get; private set; }

        TlDirector owner;
        PlayableDirector player;
        uint rateAtBind;
        RouteBinding route;
        Config limits;
        void* memory;
        World world;
        Rule[] rules;
        Step[] steps;
        Block[] blocks;
        InputEvent[] inputs;
        Window[] previous;
        Window[] current;
        int previousCount;
        int currentCount;
        int queued;
        int revision;
        int silentThrough;

        public bool TryBeginTicks(TlDirector director, uint rate)
        {
            if (owner != null && owner != director) return false;
            if (!Application.isPlaying) return true;
            if (Program == null || Program.Validate() != null || Program.Routes.Length != 1)
            {
                Debug.LogError("Assign a valid Input Program with one bound route to Input Window Actor.", this);
                return false;
            }
            ReleaseMemory();
            owner = director;
            rateAtBind = rate;
            player = director.GetComponent<PlayableDirector>();
            route = Program.Routes[0];
            limits = Program.Limits;
            inputs = new InputEvent[Program.QueueCapacity];
            previous = new Window[Program.QueueCapacity];
            current = new Window[Program.QueueCapacity];
            blocks = Program.Blocks;
            rules = new Rule[Program.Checks.Length];
            int length = 0;
            foreach (var check in Program.Checks) length += check.Sequence.Length;
            steps = new Step[length];
            int offset = 0;
            for (int i = 0; i < rules.Length; i++)
            {
                var check = Program.Checks[i];
                rules[i] = check.Rule;
                rules[i].FirstStep = offset;
                rules[i].StepCount = check.Sequence.Length;
                check.Sequence.CopyTo(steps, offset);
                offset += check.Sequence.Length;
            }
            memory = UnsafeUtility.Malloc(World.Bytes(limits), 16, Allocator.Persistent);
            silentThrough = (int)Math.Round(player.time * rate);
            return true;
        }

        public bool Enqueue(Sample sample)
        {
            if (owner == null || !isActiveAndEnabled || LastStatus != Status.Ok ||
                queued == inputs.Length || sample.Action >= limits.Actions || sample.Phase > Phase.Cancel) return false;
            inputs[queued++] = new InputEvent { Seat = route.Seat, Generation = route.Generation, Value = sample };
            return true;
        }

        public void Press()
        {
            if (owner == null || !isActiveAndEnabled) return;
            if (inputs.Length - queued < 2)
            {
                LastStatus = Status.InvalidFrame;
                return;
            }
            Enqueue(Sample.Button(0, true));
            Enqueue(Sample.Button(0, false));
        }

        protected override void Apply(in InputWindowClip value, int tick, int within, int length)
        {
            if (owner == null || LastStatus != Status.Ok) return;
            var visit = new WindowVisit { Window = value.Window, Enter = (byte)(within == 0 ? 1 : 0) };
            fixed (Window* old = previous, next = current)
                if (!WindowSchedule.Visit(old, previousCount, next, current.Length, ref currentCount,
                    (long)tick + 1, route.Route, visit))
                    LastStatus = Status.InvalidFrame;
        }

        public void EndTick(TlDirector director, int tick, uint rate)
        {
            if (owner == null || owner != director || memory == null || LastStatus != Status.Ok) return;
            if (!world.IsCreated)
            {
                long size = World.Bytes(limits);
                if (!World.TryCreate(memory, size, limits, tick, out world) ||
                    !world.Join(route.Seat, route.Generation) ||
                    !world.Bind(route.Route, route.Seat, route.Generation, route.Target, route.TargetGeneration))
                {
                    LastStatus = Status.InvalidFrame;
                    return;
                }
            }
            fixed (InputEvent* changes = inputs)
            fixed (Rule* checks = rules)
            fixed (Step* sequence = steps)
            fixed (Block* controls = blocks)
            fixed (Window* gates = previous)
                LastStatus = world.Advance(new Frame
                {
                    Inputs = changes, InputCount = queued,
                    Rules = checks, RuleCount = rules.Length,
                    Steps = sequence, StepCount = steps.Length,
                    Blocks = controls, BlockCount = blocks.Length,
                    Windows = gates, WindowCount = previousCount
                });
            if (LastStatus != Status.Ok) return;
            queued = 0;
            Window[] scratch = previous;
            previous = current;
            previousCount = currentCount;
            current = scratch;
            currentCount = 0;
            if (tick <= silentThrough) return;
            int token = revision;
            for (int i = 0; revision == token && i < world.SignalCount; i++)
            {
                Signal signal = world.Signals[i];
                Emitted?.Invoke(signal);
                if (revision == token && signal.Id == CheckId) OnMatch.Invoke();
            }
        }

        public override void ResetState() => Clear();

        public void ResetTicks(TlDirector director)
        {
            if (owner != director || player == null) return;
            Clear();
            silentThrough = (int)Math.Round(player.time * rateAtBind);
        }

        public void ReleaseTicks(TlDirector director)
        {
            if (owner != director) return;
            owner = null;
            player = null;
            ReleaseMemory();
        }

        void OnDisable() => Clear();

        void OnDestroy() => ReleaseMemory();

        void ReleaseMemory()
        {
            Clear();
            if (memory != null) UnsafeUtility.Free(memory, Allocator.Persistent);
            memory = null;
        }

        void Clear()
        {
            revision++;
            world = default;
            previousCount = currentCount = queued = 0;
            LastStatus = Status.Ok;
            silentThrough = -1;
        }
    }
}
