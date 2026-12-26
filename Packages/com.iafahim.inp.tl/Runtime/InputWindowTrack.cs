using Tl;

[assembly: Tl.Unity.TlMenuEntries]

namespace Inp.Timeline
{
    [TlClip("Input/Window")]
    public struct InputWindowClip
    {
        public uint Window;
    }

    public struct WindowVisit
    {
        public uint Window;
        public byte Enter;
    }

    public struct InputWindowTrack : ITlTrack<InputWindowClip>
    {
        public static void ExecuteActive(in TlFrame<InputWindowClip> frame, ref Events<WindowVisit> visits)
        {
            if (frame.Direction < 0 || frame.Has(FrameFlags.Synthetic) || frame.Has(FrameFlags.Interrupted)) return;
            visits.Raise(new WindowVisit
            {
                Window = frame.Clip.Window,
                Enter = (byte)(frame.WithinClip == 0 ? 1 : 0)
            });
        }
    }

    public static unsafe class WindowSchedule
    {
        static int Find(Window* values, int length, int route, uint id)
        {
            int lo = 0;
            int hi = length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                Window w = values[mid];
                if (w.Route < route || (w.Route == route && w.Id < id)) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        public static bool Visit(Window* previous, int oldCount, Window* output, int capacity, ref int count,
            long tick, int route, WindowVisit visit)
        {
            if (tick < 0 || route < 0 || visit.Window == 0 || oldCount < 0 || count < 0 || count > capacity ||
                (oldCount != 0 && previous == null) || output == null || previous == output) return false;
            int at = Find(output, count, route, visit.Window);
            bool exists = at < count && output[at].Route == route && output[at].Id == visit.Window;
            if (exists && visit.Enter == 0) return true;
            if (!exists)
            {
                if (count == capacity) return false;
                for (int i = count; i > at; i--) output[i] = output[i - 1];
                count++;
            }
            int old = Find(previous, oldCount, route, visit.Window);
            if (visit.Enter == 0 && old < oldCount && previous[old].Route == route && previous[old].Id == visit.Window)
                output[at] = previous[old];
            else
                output[at] = new Window { Route = route, Id = visit.Window, Activation = unchecked((uint)tick + 1), Start = tick };
            return true;
        }
    }
}
