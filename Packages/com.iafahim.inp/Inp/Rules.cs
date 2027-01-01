namespace Inp
{
    public unsafe partial struct World
    {
        bool Evaluate(int route, int orderRoute, Frame frame, ref int written)
        {
            int* matches = stackalloc int[Matcher.MaxSteps];
            int* order = ruleOrder + orderRoute * config.Rules;
            Memory* memories = next.Rules + route * config.Rules;
            HistoryEvent* history = next.Events + route * config.History;
            ActionState* states = next.States + route * config.Actions;
            RouteState binding = next.Routes[route];
            for (int i = 0; i < ruleCounts[orderRoute]; i++)
            {
                Rule rule = frame.Rules[order[i]];
                if (rule.Window != 0)
                {
                    Window window = frame.Windows[FindWindow(frame, route, rule.Window)];
                    rule.Start += window.Start;
                    rule.Activation = window.Activation;
                }
                Step* steps = frame.Steps + rule.FirstStep;
                ref Memory m = ref memories[rule.Slot];
                if (m.Seen == 0 || m.LastSeen != tick - 1 || m.Start != rule.Start ||
                    m.Activation != rule.Activation || m.Id != rule.Id)
                {
                    m = new Memory
                    {
                        Start = rule.Start, Id = rule.Id, Activation = rule.Activation,
                        Seen = 1, TerminalTick = -1, Floor = m.Floor
                    };
                }
                long floor = m.Floor;
                if (m.GroupDiscardAge != 0)
                {
                    long discarded = tick - (m.GroupDiscardAge - 1L);
                    if (floor < discarded) floor = discarded;
                    m.GroupDiscardAge = m.GroupDiscardAge < config.HistoryTicks ? m.GroupDiscardAge + 1 : 0;
                }
                m.LastSeen = tick;
                m.WonGroup = 0;
                if (rule.Fire == Fire.Once && m.Fired != 0) continue;
                long earliest = tick - rule.Lookback;
                if (earliest < floor) earliest = floor;
                bool lostGroup = rule.Group != 0 && GroupTaken(rule.Group, frame.Rules, order, memories, i);
                if (lostGroup)
                {
                    m.Pending = 0;
                    m.GroupDiscardAge = 1;
                    if (rule.Fire != Fire.OnRise) continue;
                }
                if (Masked(route, steps, rule.StepCount))
                {
                    m.True = 0;
                    m.Pending = 0;
                    continue;
                }
                bool previous = m.True != 0;
                m.True = 0;
                while (Matcher.MatchValidated(steps, rule.StepCount, history, binding.Count, states,
                    tick, earliest, m.TerminalTick, m.TerminalOrder, matches, out int matched))
                {
                    m.True = 1;
                    if (rule.Fire == Fire.OnRise && (lostGroup || (previous && m.Pending == 0))) break;
                    if (m.Fired != 0 && tick - m.FiredTick < rule.RepeatTicks) break;
                    HistoryEvent terminal = matched == 0 ? default : history[matches[matched - 1]];
                    if (rule.DeferTicks != 0)
                    {
                        long since = matched > 0 ? terminal.Tick : m.Pending != 0 ? m.PendingSince : tick;
                        m.PendingSince = since;
                        m.Pending = 1;
                        if (tick - since < rule.DeferTicks) break;
                    }
                    if (written == config.Signals) return false;
                    Sample value = matched > 0 ? terminal.Value : states[steps[rule.StepCount - 1].Action].Value;
                    if (matched == 0) value.Action = steps[rule.StepCount - 1].Action;
                    output[written] = new Signal
                    {
                        Tick = tick, Route = route, Slot = rule.Slot, Target = binding.Target,
                        TargetGeneration = binding.TargetGeneration, Seat = binding.Seat, Generation = binding.Generation,
                        Id = rule.Id, Outcome = rule.Outcome, Argument = rule.Argument, Value = value,
                        Order = (uint)written, Activation = rule.Activation
                    };
                    written++;
                    m.Fired = 1;
                    m.FiredTick = tick;
                    m.WonGroup = rule.Group;
                    m.Pending = 0;
                    if (rule.Consume != 0)
                        for (int k = 0; k < matched; k++) history[matches[k]].Consumed = 1;
                    if (matched == 0 || rule.Fire != Fire.EachMatch) break;
                    m.TerminalTick = terminal.Tick;
                    m.TerminalOrder = terminal.Order;
                    if (rule.Group != 0 || rule.RepeatTicks > 0) break;
                }
                if (m.True == 0) m.Pending = 0;
            }
            return true;
        }

        static bool GroupTaken(int group, Rule* rules, int* order, Memory* memories, int count)
        {
            for (int i = 0; i < count; i++)
                if (memories[rules[order[i]].Slot].WonGroup == group) return true;
            return false;
        }

        bool Masked(int route, Step* steps, int count)
        {
            Gate* gates = next.Gates + route * config.Actions;
            for (int i = 0; i < count; i++)
            {
                Step step = steps[i];
                if (step.Kind == StepKind.Cancel) continue;
                if ((gates[step.Action].Mask & Blocked) != 0) return true;
                if (step.Kind == StepKind.Chord && (gates[step.Qualifier].Mask & Blocked) != 0) return true;
            }
            return false;
        }
    }
}
