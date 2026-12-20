namespace Inp
{
    public struct Audience
    {
        public uint Target, TargetGeneration;
        public int First, Count;
    }

    public struct Recipient
    {
        public uint Target, TargetGeneration;
    }

    public static unsafe class Fanout
    {
        public static Status Expand(Signal* signals, int count, Audience* audiences, int routes,
            Recipient* recipients, int members, Signal* output, int capacity, out int written)
        {
            written = 0;
            if (count < 0 || routes < 0 || members < 0 || capacity < 0 ||
                (count > 0 && (signals == null || audiences == null)) ||
                (members > 0 && recipients == null) || (capacity > 0 && output == null))
                return Status.InvalidFrame;

            int required = 0;
            for (int i = 0; i < count; i++)
            {
                ref Signal signal = ref signals[i];
                if ((uint)signal.Route >= (uint)routes) return Status.InvalidFrame;
                Audience group = audiences[signal.Route];
                if (group.Target != signal.Target || group.TargetGeneration == 0 ||
                    group.TargetGeneration != signal.TargetGeneration) return Status.StaleSource;
                if (group.First < 0 || group.Count < 0 || group.First > members - group.Count)
                    return Status.InvalidFrame;
                if (group.Count > capacity - required) return Status.SignalsFull;
                required += group.Count;
                for (int j = group.First; j < group.First + group.Count; j++)
                {
                    if (recipients[j].TargetGeneration == 0 ||
                        (j != group.First && recipients[j].Target <= recipients[j - 1].Target))
                        return Status.AmbiguousBinding;
                }
            }

            if ((byte*)output < (byte*)(signals + count) && (byte*)signals < (byte*)(output + required))
                return Status.InvalidFrame;
            for (int i = 0; i < count; i++)
            {
                Signal signal = signals[i];
                Audience group = audiences[signal.Route];
                for (int j = group.First; j < group.First + group.Count; j++)
                {
                    signal.Target = recipients[j].Target;
                    signal.TargetGeneration = recipients[j].TargetGeneration;
                    signal.Order = (uint)written;
                    output[written++] = signal;
                }
            }
            return Status.Ok;
        }
    }
}
