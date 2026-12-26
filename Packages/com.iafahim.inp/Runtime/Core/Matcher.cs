namespace Inp
{
    public static unsafe class Matcher
    {
        public const int MaxSteps = 64;
        public const int MaxHistory = 1024;

        public static bool Valid(Step* steps, int stepCount, int actionCount)
        {
            if (steps == null || stepCount < 1 || stepCount > MaxSteps || actionCount < 1) return false;
            bool hasEdge = false;
            for (int i = 0; i < stepCount; i++)
            {
                ref Step step = ref steps[i];
                if (step.Action >= actionCount || step.Kind > StepKind.Cancel || step.Axis > Axis.W) return false;
                if (step.IsLevel)
                {
                    if ((step.Flags & ~(StepFlags.Contact | StepFlags.Negated)) != 0) return false;
                }
                else
                {
                    const StepFlags allowed = StepFlags.Contact | StepFlags.Gap | StepFlags.Span |
                                              StepFlags.Strict | StepFlags.PressOnly;
                    if ((step.Flags & ~allowed) != 0) return false;
                    if (!hasEdge && (step.Flags & (StepFlags.Gap | StepFlags.Strict)) != 0) return false;
                    if ((step.Flags & StepFlags.PressOnly) != 0 && (step.Flags & StepFlags.Strict) == 0) return false;
                    if ((step.Flags & StepFlags.Gap) != 0 && (step.MinGap < 0 || step.MaxGap < step.MinGap)) return false;
                    if ((step.Flags & StepFlags.Span) != 0 && step.MaxSpan < 0) return false;
                    hasEdge = true;
                }
                switch (step.Kind)
                {
                    case StepKind.Value:
                    case StepKind.Cross:
                    case StepKind.Moved:
                        if (step.Min > step.Max) return false;
                        break;
                    case StepKind.Chord:
                        if (step.Qualifier >= actionCount || step.Qualifier == step.Action) return false;
                        goto case StepKind.Hold;
                    case StepKind.Hold:
                    case StepKind.Release:
                        if (step.Min < 0 || (step.Max != 0 && step.Max < step.Min)) return false;
                        break;
                    case StepKind.Tap:
                        if (step.Min < 0 || step.Max < step.Min) return false;
                        break;
                    case StepKind.Quiet:
                        if (step.Min < 1) return false;
                        break;
                }
            }
            return true;
        }

        public static bool TryMatch(Step* steps, int stepCount, HistoryEvent* history, int count,
            ActionState* states, int actionCount, long tick, long earliest, int* indices, out int matched)
        {
            return TryMatchAfter(steps, stepCount, history, count, states, actionCount, tick, earliest,
                -1, 0, indices, out matched);
        }

        public static bool TryMatchAfter(Step* steps, int stepCount, HistoryEvent* history, int count,
            ActionState* states, int actionCount, long tick, long earliest, long afterTick, uint afterOrder,
            int* indices, out int matched)
        {
            matched = 0;
            if (tick < 0 || earliest > tick || count < 0 || count > MaxHistory ||
                (count > 0 && history == null) || !Valid(steps, stepCount, actionCount)) return false;

            while (count > 0 && history[count - 1].Tick > tick) count--;
            return MatchValidated(steps, stepCount, history, count, states, tick, earliest, afterTick, afterOrder,
                indices, out matched);
        }

        internal static bool MatchValidated(Step* steps, int stepCount, HistoryEvent* history, int count,
            ActionState* states, long tick, long earliest, long afterTick, uint afterOrder, int* indices, out int matched)
        {
            matched = 0;
            int first = 0;
            if (count > 0 && history[0].Tick < earliest)
            {
                first = count;
                while (first > 0 && history[first - 1].Tick >= earliest) first--;
            }
            if (stepCount == 1 && !steps->IsLevel && steps->Kind != StepKind.Chord)
                return SingleEdge(*steps, history, first, count, afterTick, afterOrder, indices, out matched);
            int* edges = stackalloc int[MaxSteps];
            int edgeCount = 0;
            for (int i = 0; i < stepCount; i++)
            {
                ref Step step = ref steps[i];
                if (states == null && (step.Kind == StepKind.Hold || step.Kind == StepKind.Value ||
                                       step.Kind == StepKind.Chord)) return false;
                if (step.IsLevel)
                {
                    bool active = Level(step, history, first, count, states, tick);
                    if (active == ((step.Flags & StepFlags.Negated) != 0)) return false;
                }
                else edges[edgeCount++] = i;
            }
            if (edgeCount == 0) return true;
            if (edgeCount == 1 && steps[edges[0]].Kind != StepKind.Chord)
                return SingleEdge(steps[edges[0]], history, first, count, afterTick, afterOrder, indices, out matched);
            if (count - first < edgeCount || indices == null) return false;
            if (!Sequence(steps, edges, edgeCount, history, first, count, states, afterTick, afterOrder, indices))
                return false;
            matched = edgeCount;
            return true;
        }

        static bool SingleEdge(in Step step, HistoryEvent* history, int first, int count, long afterTick,
            uint afterOrder, int* indices, out int matched)
        {
            matched = 0;
            if (indices == null) return false;
            for (int i = first; i < count; i++)
            {
                if (!After(history[i], afterTick, afterOrder) || !Edge(step, history[i], -1)) continue;
                indices[0] = i;
                matched = 1;
                return true;
            }
            return false;
        }

        static bool Level(in Step step, HistoryEvent* history, int first, int count, ActionState* states, long tick)
        {
            if (step.Kind == StepKind.Quiet)
            {
                for (int i = count - 1; i >= first && tick - history[i].Tick < step.Min; i--)
                    if (history[i].Consumed == 0 && Accepts(step, history[i].Value)) return false;
                return true;
            }
            ref ActionState state = ref states[step.Action];
            if ((step.Flags & StepFlags.Contact) != 0 && state.Value.Contact != step.Contact) return false;
            if (step.Kind == StepKind.Hold)
                return state.Held != 0 && Held(step, tick, state.HeldSince);
            return InRange(step, state.Value);
        }

        static bool After(in HistoryEvent input, long tick, uint order)
        {
            return input.Tick > tick || (input.Tick == tick && input.Order > order);
        }

        static bool Accepts(in Step step, in Sample value)
        {
            return value.Action == step.Action &&
                   ((step.Flags & StepFlags.Contact) == 0 || value.Contact == step.Contact);
        }

        static bool InRange(in Step step, in Sample value)
        {
            int component;
            switch (step.Axis)
            {
                case Axis.X: component = value.X; break;
                case Axis.Y: component = value.Y; break;
                case Axis.Z: component = value.Z; break;
                default: component = value.W; break;
            }
            return component >= step.Min && component <= step.Max;
        }

        static bool Held(in Step step, long tick, long since)
        {
            if (since < 0 || since > tick) return false;
            long age = tick - since;
            return age >= step.Min - 1L && (step.Max == 0 || age < step.Max);
        }

        static bool Edge(in Step step, in HistoryEvent input, long qualifierSince)
        {
            if (input.Consumed != 0 || !Accepts(step, input.Value)) return false;
            Phase phase = input.Value.Phase;
            switch (step.Kind)
            {
                case StepKind.Press: return phase == Phase.Down;
                case StepKind.Pulse: return phase == Phase.Pulse;
                case StepKind.Cancel: return phase == Phase.Cancel;
                case StepKind.Chord: return phase == Phase.Down && Held(step, input.Tick, qualifierSince);
                case StepKind.Release:
                case StepKind.Tap:
                    if (phase != Phase.Up || input.HeldSince < 0 || input.HeldSince > input.Tick) return false;
                    long duration = input.Tick - input.HeldSince;
                    return duration >= step.Min && (duration <= step.Max ||
                           (step.Kind == StepKind.Release && step.Max == 0));
                case StepKind.Cross:
                    return phase == Phase.Value && InRange(step, input.Value) && !InRange(step, input.Previous);
                case StepKind.Moved:
                    return phase == Phase.Delta && InRange(step, input.Value);
                default: return false;
            }
        }

        static bool Sequence(Step* steps, int* edges, int edgeCount, HistoryEvent* history,
            int first, int count, ActionState* states, long afterTick, uint afterOrder, int* indices)
        {
            ulong* reachable = stackalloc ulong[count];
            ushort* starts = stackalloc ushort[count];
            for (int i = first; i < count; i++) reachable[i] = 0;
            int terminal = -1;
            for (int depth = 0; depth < edgeCount; depth++)
            {
                ref Step step = ref steps[edges[depth]];
                long qualifierSince = -1;
                if (step.Kind == StepKind.Chord && states[step.Qualifier].Held != 0)
                    qualifierSince = states[step.Qualifier].HeldSince;
                int previous = count - 1;
                ulong bit = 1UL << depth;
                terminal = -1;
                for (int i = count - 1; i >= first; i--)
                {
                    ref HistoryEvent input = ref history[i];
                    if (step.Kind == StepKind.Chord && input.Value.Action == step.Qualifier)
                    {
                        Phase phase = input.Value.Phase;
                        if (phase == Phase.Down) qualifierSince = -1;
                        if (phase == Phase.Up || phase == Phase.Cancel) qualifierSince = input.HeldSince;
                    }
                    if (!Edge(step, input, qualifierSince)) continue;
                    if (depth == edgeCount - 1 && !After(input, afterTick, afterOrder)) continue;
                    if (depth == 0)
                        starts[i] = (ushort)i;
                    else
                    {
                        if (!FindPrevious(step, history, first, i, reachable, bit >> 1, ref previous)) continue;
                        starts[i] = starts[previous];
                        if ((step.Flags & StepFlags.Span) != 0 && input.Tick - history[starts[i]].Tick > step.MaxSpan)
                            continue;
                    }
                    reachable[i] |= bit;
                    terminal = i;
                }
                if (terminal < 0) return false;
            }

            indices[edgeCount - 1] = terminal;
            for (int depth = edgeCount - 1; depth > 0; depth--)
            {
                int previous = terminal - 1;
                if (!FindPrevious(steps[edges[depth]], history, first, terminal, reachable,
                    1UL << (depth - 1), ref previous)) return false;
                indices[depth - 1] = previous;
                terminal = previous;
            }
            return true;
        }

        static bool FindPrevious(in Step step, HistoryEvent* history, int first, int current,
            ulong* reachable, ulong bit, ref int previous)
        {
            if (previous >= current) previous = current - 1;
            bool strict = (step.Flags & StepFlags.Strict) != 0;
            bool pressesOnly = (step.Flags & StepFlags.PressOnly) != 0;
            bool gap = (step.Flags & StepFlags.Gap) != 0;
            for (; previous >= first; previous--)
            {
                ref HistoryEvent candidate = ref history[previous];
                if (candidate.Consumed != 0 || (pressesOnly && candidate.Value.Phase != Phase.Down)) continue;
                long distance = history[current].Tick - candidate.Tick;
                if (gap && distance > step.MaxGap) return false;
                if ((reachable[previous] & bit) != 0 && (!gap || distance >= step.MinGap)) return true;
                if (strict) return false;
            }
            return false;
        }
    }
}
