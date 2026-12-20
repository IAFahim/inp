using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace Inp.UnityHost
{
    public enum ClockMode : byte { FixedStep, External }

    public struct InputClock : IComponentData
    {
        public ClockMode Mode;
        public int QueueCapacity;
        public long NextTick;
        public Status LastStatus;
        public byte Ready;
        public byte Overflow;
        public byte RanInBurst;
    }

    public unsafe struct InputRuntime : ICleanupComponentData
    {
        public World State;
        internal void* Memory;

        internal void Release()
        {
            if (Memory != null) UnsafeUtility.Free(Memory, Allocator.Persistent);
            this = default;
        }
    }

    [InternalBufferCapacity(0)]
    public struct QueuedInput : IBufferElementData { public InputEvent Value; }

    [InternalBufferCapacity(0)]
    public struct InputRule : IBufferElementData { public Rule Value; }

    [InternalBufferCapacity(0)]
    public struct InputStep : IBufferElementData { public Step Value; }

    [InternalBufferCapacity(0)]
    public struct InputBlock : IBufferElementData { public Block Value; }

    [InternalBufferCapacity(0)]
    public struct InputSignal : IBufferElementData { public Signal Value; }

    [InternalBufferCapacity(0)]
    public struct InputWindow : IBufferElementData { public Window Value; }

    public static unsafe class InputSimulation
    {
        public static Entity Create(EntityManager manager, Config limits, int queueCapacity,
            ClockMode mode = ClockMode.FixedStep, long startTick = 0)
        {
            long bytes = World.Bytes(limits);
            if (bytes <= 0 || startTick < 0 || queueCapacity <= 0)
                throw new ArgumentException("Invalid input limits, queue capacity or start tick.");

            manager.World.GetOrCreateSystem<InputSimulationSystem>();
            Entity entity = manager.CreateEntity();
            InputRuntime runtime = default;
            try
            {
                runtime.Memory = UnsafeUtility.Malloc(bytes, 16, Allocator.Persistent);
                if (!World.TryCreate(runtime.Memory, bytes, limits, startTick, out runtime.State))
                    throw new InvalidOperationException("Failed to initialize the input simulation.");

                manager.AddComponentData(entity, new InputClock
                {
                    NextTick = startTick, Mode = mode, QueueCapacity = queueCapacity
                });
                manager.AddBuffer<QueuedInput>(entity).EnsureCapacity(queueCapacity);
                manager.AddBuffer<InputSignal>(entity).EnsureCapacity(limits.Signals);
                manager.AddBuffer<InputWindow>(entity).EnsureCapacity(limits.Routes * limits.Rules);
                manager.AddBuffer<InputRule>(entity);
                manager.AddBuffer<InputStep>(entity);
                manager.AddBuffer<InputBlock>(entity);
                manager.AddComponentData(entity, runtime);
                return entity;
            }
            catch
            {
                runtime.Release();
                manager.DestroyEntity(entity);
                throw;
            }
        }

        public static void Destroy(EntityManager manager, Entity entity)
        {
            if (!manager.Exists(entity) || !manager.HasComponent<InputRuntime>(entity)) return;
            InputRuntime runtime = manager.GetComponentData<InputRuntime>(entity);
            manager.RemoveComponent<InputRuntime>(entity);
            runtime.Release();
            if (manager.Exists(entity)) manager.DestroyEntity(entity);
        }

        public static bool Enqueue(EntityManager manager, Entity entity, long tick, in InputEvent input)
        {
            InputClock clock = manager.GetComponentData<InputClock>(entity);
            if (tick != clock.NextTick || clock.Ready != 0 || clock.Overflow != 0) return false;
            var queue = manager.GetBuffer<QueuedInput>(entity);
            if (queue.Length >= clock.QueueCapacity)
            {
                clock.Overflow = 1;
                manager.SetComponentData(entity, clock);
                return false;
            }
            queue.Add(new QueuedInput { Value = input });
            return true;
        }

        public static bool Seal(EntityManager manager, Entity entity, long tick)
        {
            InputClock clock = manager.GetComponentData<InputClock>(entity);
            if (clock.Mode != ClockMode.External || clock.NextTick != tick ||
                clock.Ready != 0 || clock.Overflow != 0) return false;
            clock.Ready = 1;
            manager.SetComponentData(entity, clock);
            return true;
        }

        public static bool Restore(EntityManager manager, Entity entity, void* image, long bytes, ulong schema)
        {
            InputRuntime runtime = manager.GetComponentData<InputRuntime>(entity);
            if (!runtime.State.Restore(image, bytes, schema)) return false;
            manager.SetComponentData(entity, runtime);
            manager.GetBuffer<InputSignal>(entity).Clear();
            DiscardFrame(manager, entity);
            return true;
        }

        public static void DiscardFrame(EntityManager manager, Entity entity)
        {
            var clock = manager.GetComponentData<InputClock>(entity);
            manager.GetBuffer<QueuedInput>(entity).Clear();
            clock.NextTick = manager.GetComponentData<InputRuntime>(entity).State.Tick;
            clock.Ready = 0;
            clock.Overflow = 0;
            clock.LastStatus = Status.Ok;
            manager.SetComponentData(entity, clock);
        }
    }

    [BurstCompile]
    [WorldSystemFilter(WorldSystemFilterFlags.LocalSimulation | WorldSystemFilterFlags.ClientSimulation |
        WorldSystemFilterFlags.ServerSimulation)]
    [UpdateInGroup(typeof(FixedStepSimulationSystemGroup), OrderFirst = true)]
    public unsafe partial struct InputSimulationSystem : ISystem
    {
        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            released = SystemAPI.QueryBuilder().WithAll<InputRuntime>().WithNone<InputClock>().Build();
            state.RequireForUpdate<InputRuntime>();
        }

        [BurstDiscard]
        static void MarkManaged(ref byte native) => native = 0;

        [BurstCompile(CompileSynchronously = true)]
        public void OnUpdate(ref SystemState state)
        {
            foreach (var runtime in SystemAPI.Query<RefRW<InputRuntime>>().WithNone<InputClock>())
            {
                runtime.ValueRW.Release();
            }
            foreach (var (runtime, clock, entity) in SystemAPI.Query<RefRW<InputRuntime>, RefRW<InputClock>>().WithEntityAccess())
            {
                ref InputClock time = ref clock.ValueRW;
                var output = SystemAPI.GetBuffer<InputSignal>(entity);
                output.Clear();
                if (time.Overflow != 0 || (time.Mode == ClockMode.External && time.Ready == 0)) continue;
                var inbox = SystemAPI.GetBuffer<QueuedInput>(entity);
                var rules = SystemAPI.GetBuffer<InputRule>(entity);
                var steps = SystemAPI.GetBuffer<InputStep>(entity);
                var blocks = SystemAPI.GetBuffer<InputBlock>(entity);
                var windows = SystemAPI.GetBuffer<InputWindow>(entity);
                var frame = new Frame
                {
                    Inputs = (InputEvent*)inbox.GetUnsafeReadOnlyPtr(), InputCount = inbox.Length,
                    Rules = (Rule*)rules.GetUnsafeReadOnlyPtr(), RuleCount = rules.Length,
                    Steps = (Step*)steps.GetUnsafeReadOnlyPtr(), StepCount = steps.Length,
                    Blocks = (Block*)blocks.GetUnsafeReadOnlyPtr(), BlockCount = blocks.Length,
                    Windows = (Window*)windows.GetUnsafeReadOnlyPtr(), WindowCount = windows.Length
                };
                ref World simulation = ref runtime.ValueRW.State;
                time.RanInBurst = 1;
                MarkManaged(ref time.RanInBurst);
                time.LastStatus = simulation.Advance(frame);
                if (time.LastStatus != Status.Ok) continue;
                time.NextTick = simulation.Tick;
                time.Ready = 0;
                inbox.Clear();
                output.ResizeUninitialized(simulation.SignalCount);
                if (simulation.SignalCount != 0)
                    UnsafeUtility.MemCpy(output.GetUnsafePtr(), simulation.Signals, (long)simulation.SignalCount * sizeof(Signal));
            }
            if (!released.IsEmptyIgnoreFilter) state.EntityManager.RemoveComponent<InputRuntime>(released);
        }

        EntityQuery released;

        public void OnDestroy(ref SystemState state)
        {
            foreach (var runtime in SystemAPI.Query<RefRW<InputRuntime>>().WithOptions(EntityQueryOptions.IncludeDisabledEntities))
                runtime.ValueRW.Release();
        }
    }
}
