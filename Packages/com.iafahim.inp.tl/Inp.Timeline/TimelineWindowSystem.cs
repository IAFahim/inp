using Inp.UnityHost;
using Tl;
using Tl.Unity;
using Unity.Burst;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace Inp.Timeline
{
    public struct InputTimelineBinding : IComponentData
    {
        public Entity Session;
        public int Route;
    }

    [InternalBufferCapacity(0)]
    public struct PreviousWindow : IBufferElementData
    {
        public Window Value;
    }

    public struct WindowClock : IComponentData
    {
        public long LastTick;
    }

    public static class TimelineBinding
    {
        public static bool Bind(EntityManager manager, Entity playback, Entity session, int route)
        {
            if (!manager.Exists(playback) || !manager.Exists(session) ||
                !manager.HasComponent<InputClock>(session) || !manager.HasComponent<InputRuntime>(session) ||
                !manager.HasBuffer<InputWindow>(session)) return false;
            var runtime = manager.GetComponentData<InputRuntime>(session);
            if ((uint)route >= (uint)runtime.State.Limits.Routes) return false;
            if (!manager.HasComponent<WindowClock>(session))
            {
                manager.AddComponentData(session, new WindowClock { LastTick = -1 });
                int capacity = manager.GetBuffer<InputWindow>(session).Capacity;
                manager.AddBuffer<PreviousWindow>(session).EnsureCapacity(capacity);
            }
            var binding = new InputTimelineBinding { Session = session, Route = route };
            if (manager.HasComponent<InputTimelineBinding>(playback)) manager.SetComponentData(playback, binding);
            else manager.AddComponentData(playback, binding);
            return true;
        }
    }

    [BurstCompile]
    [UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
    [UpdateAfter(typeof(TlSimulationGroup))]
    public unsafe partial struct TimelineWindowSystem : ISystem
    {
        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            foreach (var (stamp, time, windows, previous) in
                SystemAPI.Query<RefRW<WindowClock>, RefRO<InputClock>, DynamicBuffer<InputWindow>, DynamicBuffer<PreviousWindow>>())
            {
                if (time.ValueRO.LastStatus != Status.Ok || time.ValueRO.Overflow != 0 ||
                    stamp.ValueRO.LastTick == time.ValueRO.NextTick) continue;
                stamp.ValueRW.LastTick = time.ValueRO.NextTick;
                previous.ResizeUninitialized(windows.Length);
                if (windows.Length != 0)
                    UnsafeUtility.MemCpy(previous.GetUnsafePtr(), windows.GetUnsafeReadOnlyPtr(), (long)windows.Length * sizeof(Window));
                windows.Clear();
            }
            foreach (var (link, events) in SystemAPI.Query<RefRO<InputTimelineBinding>, DynamicBuffer<TimelineEvent<WindowVisit>>>())
            {
                Entity session = link.ValueRO.Session;
                if (!SystemAPI.HasComponent<InputClock>(session) || !SystemAPI.HasBuffer<PreviousWindow>(session))
                {
                    events.Clear();
                    continue;
                }
                ref InputClock clock = ref SystemAPI.GetComponentRW<InputClock>(session).ValueRW;
                if (clock.LastStatus != Status.Ok || clock.Overflow != 0) continue;
                var windows = SystemAPI.GetBuffer<InputWindow>(session);
                var previous = SystemAPI.GetBuffer<PreviousWindow>(session);
                int count = windows.Length;
                for (int i = 0; i < events.Length; i++)
                {
                    if (!WindowSchedule.Visit((Window*)previous.GetUnsafeReadOnlyPtr(), previous.Length,
                        (Window*)windows.GetUnsafePtr(), windows.Capacity, ref count, clock.NextTick,
                        link.ValueRO.Route, events[i].Record.Value))
                    {
                        clock.Overflow = 1;
                        break;
                    }
                }
                windows.ResizeUninitialized(count);
                events.Clear();
            }
        }
    }
}
