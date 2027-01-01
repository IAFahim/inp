namespace Inp
{
    public unsafe partial struct World
    {
        const byte Blocked = 1, SyntheticOnly = 2, Recording = 4, Tied = 8;

        public Status Advance(Frame frame)
        {
            emitted = 0;
            if (!IsCreated) return Status.InvalidFrame;
            if (tick == long.MaxValue) return Status.TimeExhausted;
            Status result = Prepare(frame, out int sharedOrder);
            if (result != Status.Ok) return result;

            Copy(live.Base, next.Base, bankSize);
            for (int r = 0; r < config.Routes; r++)
            {
                if (next.Routes[r].Generation == 0) continue;
                Age(r);
                result = Configure(r, frame);
                if (result != Status.Ok) return result;
            }

            for (int i = 0; i < frame.InputCount; i++)
            {
                InputEvent e = frame.Inputs[i];
                ref ActionState source = ref next.Sources[e.Seat * config.Actions + e.Value.Action];
                if (!Transition(ref source, e.Value)) continue;
                for (int r = firstRoute[e.Seat]; r >= 0; r = nextRoute[r])
                {
                    ref Gate gate = ref next.Gates[r * config.Actions + e.Value.Action];
                    if (gate.Muted != 0 || gate.Rearm != 0)
                    {
                        gate.Rearm = source.Held;
                        continue;
                    }
                    if (!Record(r, e.Value)) return Status.HistoryFull;
                }
            }

            int written = 0;
            for (int r = 0; r < config.Routes; r++)
            {
                if (next.Routes[r].Generation == 0) continue;
                if (!Evaluate(r, sharedOrder < 0 ? r : sharedOrder, frame, ref written)) return Status.SignalsFull;
            }

            Bank old = live;
            live = next;
            next = old;
            emitted = written;
            tick++;
            return Status.Ok;
        }

        static int FindWindow(Frame frame, int route, uint id)
        {
            int lo = 0;
            int hi = frame.WindowCount;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                Window w = frame.Windows[mid];
                if (w.Route < route || (w.Route == route && w.Id < id)) lo = mid + 1;
                else hi = mid;
            }
            if (lo == frame.WindowCount) return -1;
            Window result = frame.Windows[lo];
            return result.Route == route && result.Id == id ? lo : -1;
        }

        bool Open(Frame frame, int route, uint id, long start, long end, out long origin)
        {
            origin = 0;
            if (id != 0)
            {
                int index = FindWindow(frame, route, id);
                if (index < 0) return false;
                origin = frame.Windows[index].Start;
            }
            long offset = tick - origin;
            return start <= offset && (end == 0 || offset < end);
        }

        Status Prepare(Frame frame, out int sharedOrder)
        {
            sharedOrder = -1;
            if (frame.WindowCount < 0 || (frame.WindowCount > 0 && frame.Windows == null) ||
                frame.InputCount < 0 || frame.RuleCount < 0 || frame.StepCount < 0 || frame.BlockCount < 0 ||
                (frame.InputCount > 0 && frame.Inputs == null) || (frame.RuleCount > 0 && frame.Rules == null) ||
                (frame.StepCount > 0 && frame.Steps == null) || (frame.BlockCount > 0 && frame.Blocks == null))
                return Status.InvalidFrame;
            for (int i = 0; i < frame.WindowCount; i++)
            {
                Window w = frame.Windows[i];
                if ((uint)w.Route >= (uint)config.Routes || w.Id == 0 || w.Start < 0 || w.Start > tick)
                    return Status.InvalidFrame;
                if (i == 0) continue;
                Window prior = frame.Windows[i - 1];
                if (prior.Route > w.Route || (prior.Route == w.Route && prior.Id >= w.Id))
                    return Status.AmbiguousBinding;
            }
            for (int i = 0; i < frame.InputCount; i++)
            {
                InputEvent e = frame.Inputs[i];
                if (!Connected(e.Seat, e.Generation)) return Status.StaleSource;
                if (e.Value.Action >= config.Actions || e.Value.Phase > Phase.Cancel) return Status.InvalidFrame;
            }
            for (int s = 0; s < config.Seats; s++) firstRoute[s] = -1;
            for (int r = config.Routes - 1; r >= 0; r--)
            {
                ruleCounts[r] = 0;
                if (live.Routes[r].Generation == 0) continue;
                sharedOrder = r;
                int seat = live.Routes[r].Seat;
                nextRoute[r] = firstRoute[seat];
                firstRoute[seat] = r;
            }
            if (config.Routes == 1) sharedOrder = -1;
            for (int i = 0; i < frame.RuleCount; i++)
            {
                Rule rule = frame.Rules[i];
                if (rule.Route < -1 || rule.Route >= config.Routes || (uint)rule.Slot >= (uint)config.Rules ||
                    rule.Start < 0 || (rule.End != 0 && rule.End <= rule.Start) ||
                    rule.FirstStep < 0 || rule.StepCount < 1 || rule.FirstStep > frame.StepCount - rule.StepCount ||
                    (uint)rule.Lookback >= (uint)config.HistoryTicks || rule.RepeatTicks < 0 ||
                    rule.Fire > Fire.OnRise || rule.Outcome > Outcome.Aim || rule.Consume > 1 ||
                    rule.Group < 0 || rule.DeferTicks < 0 || rule.DeferTicks > rule.Lookback ||
                    !Matcher.Valid(frame.Steps + rule.FirstStep, rule.StepCount, config.Actions)) return Status.InvalidRule;
                int from = rule.Route < 0 ? 0 : rule.Route;
                int end = rule.Route < 0 ? config.Routes : from + 1;
                if (sharedOrder >= 0)
                {
                    if (rule.Route == -1 && rule.Window == 0)
                    {
                        from = sharedOrder;
                        end = from + 1;
                    }
                    else
                    {
                        ExpandRuleOrder(sharedOrder);
                        sharedOrder = -1;
                    }
                }
                for (int r = from; r < end; r++)
                {
                    if (live.Routes[r].Generation == 0) continue;
                    if (!Open(frame, r, rule.Window, rule.Start, rule.End, out _)) continue;
                    int* order = ruleOrder + r * config.Rules;
                    int count = ruleCounts[r];
                    if (count == config.Rules) return Status.AmbiguousBinding;
                    int at = count;
                    for (int j = count - 1; j >= 0; j--)
                    {
                        Rule other = frame.Rules[order[j]];
                        if (other.Slot == rule.Slot) return Status.AmbiguousBinding;
                        if (other.Priority > rule.Priority || (other.Priority == rule.Priority && other.Slot > rule.Slot))
                        {
                            order[j + 1] = order[j];
                            at = j;
                        }
                    }
                    order[at] = i;
                    ruleCounts[r]++;
                }
            }
            for (int i = 0; i < frame.BlockCount; i++)
            {
                Block b = frame.Blocks[i];
                if (b.Route < -1 || b.Route >= config.Routes || b.Action < -1 || b.Action >= config.Actions ||
                    b.Kind > BlockKind.Takeover || b.Start < 0 || (b.End != 0 && b.End <= b.Start) ||
                    (b.Kind == BlockKind.Provide && (b.Value.Action >= config.Actions || b.Value.Phase > Phase.Cancel)) ||
                    (b.Kind == BlockKind.Reset && (uint)b.Slot >= (uint)config.Rules))
                    return Status.InvalidBlock;
            }
            return Status.Ok;
        }

        void ExpandRuleOrder(int shared)
        {
            int count = ruleCounts[shared];
            if (count == 0) return;
            int* prefix = ruleOrder + shared * config.Rules;
            for (int r = shared + 1; r < config.Routes; r++)
            {
                if (live.Routes[r].Generation == 0) continue;
                int* order = ruleOrder + r * config.Rules;
                for (int i = 0; i < count; i++) order[i] = prefix[i];
                ruleCounts[r] = count;
            }
        }

        void Age(int r)
        {
            ref RouteState binding = ref next.Routes[r];
            HistoryEvent* history = next.Events + r * config.History;
            int remove = 0;
            while (remove < binding.Count && history[remove].Tick <= tick - config.HistoryTicks) remove++;
            if (remove == 0) return;
            int keep = binding.Count - remove;
            for (int i = 0; i < keep; i++) history[i] = history[i + remove];
            for (int i = keep; i < binding.Count; i++) history[i] = default;
            binding.Count = keep;
        }

        Status Configure(int route, Frame frame)
        {
            Gate* gates = next.Gates + route * config.Actions;
            ActionState* states = next.States + route * config.Actions;
            ActionState* sources = next.Sources + next.Routes[route].Seat * config.Actions;
            for (int i = 0; i < config.Actions; i++)
            {
                gates[i].Mask = config.RecordOnlyInWindows == 0 ? Recording : (byte)0;
                gates[i].Provider = -1;
                if (states[i].Value.Phase == Phase.Delta || states[i].Value.Phase == Phase.Pulse)
                    states[i].Value = default;
            }
            for (int i = 0; i < frame.BlockCount; i++)
            {
                Block b = frame.Blocks[i];
                if ((b.Route != -1 && b.Route != route) ||
                    !Open(frame, route, b.Window, b.Start, b.End, out long origin)) continue;
                b.Start += origin;
                if (b.Kind == BlockKind.Provide)
                {
                    ref Gate g = ref gates[b.Value.Action];
                    if (g.Provider >= 0)
                    {
                        Block other = frame.Blocks[g.Provider];
                        if (other.Priority == b.Priority && other.Slot == b.Slot)
                        {
                            g.Mask |= Tied;
                            continue;
                        }
                        if (other.Priority < b.Priority || (other.Priority == b.Priority && other.Slot < b.Slot)) continue;
                    }
                    g.Mask &= unchecked((byte)~Tied);
                    g.Provider = i;
                    continue;
                }
                if (b.Kind == BlockKind.Reset)
                {
                    if (tick == b.Start)
                    {
                        ref Memory memory = ref next.Rules[route * config.Rules + b.Slot];
                        memory = default;
                        memory.Floor = tick;
                    }
                    continue;
                }
                if (b.Kind == BlockKind.Clear)
                {
                    if (tick == b.Start) ClearHistory(route, b.Action);
                    continue;
                }
                byte mask = b.Kind == BlockKind.Capture ? Recording : b.Kind == BlockKind.Block ? Blocked : SyntheticOnly;
                int from = b.Action == -1 ? 0 : b.Action;
                int end = b.Action == -1 ? config.Actions : from + 1;
                for (int a = from; a < end; a++) gates[a].Mask |= mask;
            }
            for (int a = 0; a < config.Actions; a++)
            {
                ref Gate g = ref gates[a];
                if ((g.Mask & Tied) != 0) return Status.AmbiguousBinding;
                bool blocked = (g.Mask & Blocked) != 0;
                bool providing = g.Provider >= 0 && !blocked;
                bool mute = providing || (g.Mask & (Blocked | SyntheticOnly)) != 0;
                Block provider = providing ? frame.Blocks[g.Provider] : default;
                if (providing && provider.Window != 0)
                    provider.Start += frame.Windows[FindWindow(frame, route, provider.Window)].Start;
                bool switching = g.Provided != 0 && (!providing || g.ProviderSlot != provider.Slot ||
                    g.ProviderPriority != provider.Priority || g.ProviderStart != provider.Start);
                if (switching || (mute && g.Muted == 0))
                {
                    if (states[a].Held != 0)
                    {
                        Phase end = switching && !blocked ? Phase.Up : Phase.Cancel;
                        if (!Record(route, new Sample { Action = (ushort)a, Phase = end, Contact = states[a].Value.Contact }))
                            return Status.HistoryFull;
                    }
                    states[a] = default;
                    g.Rearm = sources[a].Held;
                }
                if (!mute && g.Muted != 0)
                {
                    g.Rearm = sources[a].Held;
                    if (sources[a].Value.Phase == Phase.Value) states[a] = sources[a];
                }
                g.Muted = (byte)(mute ? 1 : 0);
                g.Provided = (byte)(providing ? 1 : 0);
                g.Provider = -1;
                if (!providing) continue;
                g.ProviderSlot = provider.Slot;
                g.ProviderPriority = provider.Priority;
                g.ProviderStart = provider.Start;
                if (!Record(route, provider.Value)) return Status.HistoryFull;
            }
            return Status.Ok;
        }

        void ClearHistory(int route, int action)
        {
            HistoryEvent* history = next.Events + route * config.History;
            for (int i = 0; i < next.Routes[route].Count; i++)
                if (action == -1 || history[i].Value.Action == action) history[i].Consumed = 1;
        }

        bool Transition(ref ActionState state, Sample value)
        {
            value.Reserved = 0;
            switch (value.Phase)
            {
                case Phase.Down:
                    if (state.Held != 0) return false;
                    state.HeldSince = tick;
                    state.Held = 1;
                    break;
                case Phase.Up:
                    if (state.Held == 0) return false;
                    state.Held = 0;
                    break;
                case Phase.Cancel:
                    if (state.Held == 0 && state.Value.Phase != Phase.Value) return false;
                    state.Held = 0;
                    value.X = value.Y = value.Z = value.W = 0;
                    break;
                case Phase.Value:
                    Sample old = state.Value;
                    if (old.Phase == Phase.Value && old.X == value.X && old.Y == value.Y &&
                        old.Z == value.Z && old.W == value.W && old.Contact == value.Contact) return false;
                    break;
            }
            state.Value = value;
            return true;
        }

        bool Record(int route, Sample value)
        {
            int at = route * config.Actions + value.Action;
            ref ActionState state = ref next.States[at];
            ActionState before = state;
            if (!Transition(ref state, value)) return true;
            ref RouteState binding = ref next.Routes[route];
            if (binding.Count >= config.History) return false;
            HistoryEvent* history = next.Events + route * config.History;
            int i = binding.Count++;
            history[i] = new HistoryEvent
            {
                Value = state.Value,
                Previous = before.Value,
                Tick = tick,
                Order = i > 0 && history[i - 1].Tick == tick ? history[i - 1].Order + 1 : 0,
                HeldSince = value.Phase == Phase.Down ? tick : before.Held != 0 ? before.HeldSince : -1,
                Consumed = (byte)((next.Gates[at].Mask & Recording) != 0 ? 0 : 1)
            };
            return true;
        }
    }
}
