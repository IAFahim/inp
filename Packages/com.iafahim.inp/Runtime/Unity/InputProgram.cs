using System;
using System.Collections.Generic;
using Unity.Entities;
using UnityEngine;

namespace Inp.UnityHost
{
    [Serializable]
    public struct RouteBinding
    {
        public int Route;
        public ushort Seat;
        public uint Generation;
        public uint Target;
        public uint TargetGeneration;
    }

    [Serializable]
    public struct InputCheck
    {
        [Tooltip("Name shown in the check list. Simulation uses the numeric rule ID.")]
        public string Name;
        public Rule Rule;
        [Tooltip("Ordered steps. Use a gap or span flag to constrain time in simulation ticks.")]
        public Step[] Sequence;
    }

    [CreateAssetMenu(menuName = "inp/Input program")]
    public sealed class InputProgram : ScriptableObject
    {
        [Tooltip("Actions and seats are counts. The first action, route and seat are zero.")]
        public Config Limits = new Config
        {
            Seats = 1, Routes = 1, Actions = 16, History = 64, Rules = 16, Signals = 64, HistoryTicks = 60
        };
        [Min(1)] public int QueueCapacity = 128;
        [Tooltip("Use External when a server, replay or prediction driver seals each tick explicitly.")]
        public ClockMode Mode;
        public RouteBinding[] Routes = Array.Empty<RouteBinding>();
        public InputCheck[] Checks = Array.Empty<InputCheck>();
        public Block[] Blocks = Array.Empty<Block>();

        public unsafe string Validate()
        {
            if (World.Bytes(Limits) <= 0 || QueueCapacity < 1) return "Invalid capacities.";
            if (Routes == null || Checks == null || Blocks == null) return "Assign the routes, checks and blocks arrays.";
            for (int i = 0; i < Routes.Length; i++)
            {
                RouteBinding binding = Routes[i];
                if ((uint)binding.Route >= (uint)Limits.Routes || binding.Seat >= Limits.Seats ||
                    binding.Generation == 0 || binding.TargetGeneration == 0)
                    return $"Route {i} needs a valid route, seat and positive generations.";
                for (int j = 0; j < i; j++)
                {
                    if (Routes[j].Route == binding.Route) return $"Route {binding.Route} has two initial owners.";
                    if (Routes[j].Seat == binding.Seat && Routes[j].Generation != binding.Generation)
                        return $"Seat {binding.Seat} has two generations.";
                }
            }
            for (int i = 0; i < Checks.Length; i++)
            {
                Rule rule = Checks[i].Rule;
                if (rule.Route < -1 || rule.Route >= Limits.Routes || (uint)rule.Slot >= (uint)Limits.Rules ||
                    rule.Start < 0 || (rule.End != 0 && rule.End <= rule.Start) ||
                    (uint)rule.Lookback >= (uint)Limits.HistoryTicks || rule.Consume > 1 ||
                    rule.RepeatTicks < 0 || rule.Group < 0 || rule.DeferTicks < 0 || rule.DeferTicks > rule.Lookback ||
                    rule.Fire > Fire.OnRise || rule.Outcome > Outcome.Aim)
                    return $"Check {i} has an invalid route, slot, window, group or timing.";
                var sequence = Checks[i].Sequence;
                fixed (Step* steps = sequence)
                    if (sequence == null || !Matcher.Valid(steps, sequence.Length, Limits.Actions))
                        return $"Check {i} needs a valid input sequence.";
                for (int j = 0; j < i; j++)
                {
                    Rule other = Checks[j].Rule;
                    if (rule.Window == other.Window && rule.Slot == other.Slot &&
                        (rule.Route < 0 || other.Route < 0 || rule.Route == other.Route) &&
                        (rule.End == 0 || rule.End > other.Start) && (other.End == 0 || other.End > rule.Start))
                        return $"Checks {i} and {j} overlap on slot {rule.Slot}.";
                }
            }
            for (int i = 0; i < Blocks.Length; i++)
            {
                Block block = Blocks[i];
                if (block.Route < -1 || block.Route >= Limits.Routes || block.Action < -1 ||
                    block.Action >= Limits.Actions || block.Start < 0 || (block.End != 0 && block.End <= block.Start) ||
                    block.Kind > BlockKind.Takeover ||
                    (block.Kind == BlockKind.Provide && (block.Value.Action >= Limits.Actions || block.Value.Phase > Phase.Cancel)) ||
                    (block.Kind == BlockKind.Reset && (uint)block.Slot >= (uint)Limits.Rules))
                    return $"Block {i} has an invalid route, action, slot or window.";
            }
            var actions = new HashSet<ushort>();
            foreach (var binding in Routes)
            {
                actions.Clear();
                foreach (var block in Blocks)
                {
                    if (block.Kind != BlockKind.Provide || (block.Route >= 0 && block.Route != binding.Route)) continue;
                    if (!actions.Add(block.Value.Action)) continue;
                    string error = ValidateProviders(binding.Route, block.Value.Action);
                    if (error != null) return error;
                }
            }
            return null;
        }

        string ValidateProviders(int route, ushort action)
        {
            var boundaries = new SortedSet<long> { 0 };
            foreach (var block in Blocks)
            {
                if (block.Window != 0 || !Provides(block, route, action)) continue;
                if (block.Start < long.MaxValue) boundaries.Add(block.Start);
                if (block.End != 0 && block.End < long.MaxValue) boundaries.Add(block.End);
            }
            var absolute = new List<(long Start, int Winner)>();
            foreach (long tick in boundaries)
            {
                int winner = WinningProvider(route, action, 0, tick, out int tied, out _);
                if (tied >= 0) return Conflict(route, action, 0, tick, winner, tied);
                absolute.Add((tick, winner));
            }
            foreach (var block in Blocks)
            {
                if (block.Window == 0 || !Provides(block, route, action)) continue;
                string error = WindowConflict(route, action, block.Window, block.Start, absolute);
                if (error != null) return error;
                if (block.End == 0) continue;
                error = WindowConflict(route, action, block.Window, block.End, absolute);
                if (error != null) return error;
            }
            return null;
        }

        static bool Provides(Block block, int route, ushort action)
        {
            return block.Kind == BlockKind.Provide && block.Value.Action == action &&
                (block.Route < 0 || block.Route == route);
        }

        static bool Outranks(Block candidate, Block best)
        {
            return candidate.Priority < best.Priority ||
                (candidate.Priority == best.Priority && candidate.Slot < best.Slot);
        }

        int WinningProvider(int route, ushort action, uint window, long offset, out int tied, out long next)
        {
            int winner = -1;
            tied = -1;
            next = long.MaxValue;
            for (int i = 0; i < Blocks.Length; i++)
            {
                Block block = Blocks[i];
                if (block.Window != window || !Provides(block, route, action)) continue;
                if (block.Start > offset)
                {
                    next = Math.Min(next, block.Start);
                    continue;
                }
                if (block.End != 0 && offset >= block.End) continue;
                if (block.End != 0) next = Math.Min(next, block.End);
                if (winner >= 0)
                {
                    Block best = Blocks[winner];
                    if (block.Priority == best.Priority && block.Slot == best.Slot)
                    {
                        tied = i;
                        continue;
                    }
                    if (Outranks(best, block)) continue;
                }
                winner = i;
                tied = -1;
            }
            return winner;
        }

        string WindowConflict(int route, ushort action, uint window, long offset, List<(long Start, int Winner)> absolute)
        {
            if (offset == long.MaxValue) return null;
            int winner = WinningProvider(route, action, window, offset, out int tied, out long next);
            if (winner < 0) return null;
            Block best = Blocks[winner];
            long first = long.MaxValue;
            int partner = -1;
            for (int i = absolute.Count - 1; i >= 0; i--)
            {
                var segment = absolute[i];
                int other = segment.Winner;
                if (other >= 0 && Outranks(Blocks[other], best)) break;
                int match = other >= 0 && !Outranks(best, Blocks[other]) ? other : tied;
                if (match < 0) break;
                partner = match;
                first = Math.Max(offset, segment.Start);
                if (first == offset) break;
            }
            return first < next ? Conflict(route, action, window, first, winner, partner) : null;
        }

        static string Conflict(int route, ushort action, uint window, long offset, int winner, int tied)
        {
            return $"Providers {winner} and {tied} tie on route {route}, action {action}, window {window} at offset {offset}.";
        }

        public Entity Create(EntityManager manager, long startTick = 0)
        {
            string error = Validate();
            if (error != null) throw new InvalidOperationException(error);
            Entity entity = InputSimulation.Create(manager, Limits, QueueCapacity, Mode, startTick);
            try
            {
                var runtime = manager.GetComponentData<InputRuntime>(entity);
                foreach (var route in Routes)
                {
                    if (!runtime.State.Join(route.Seat, route.Generation) ||
                        !runtime.State.Bind(route.Route, route.Seat, route.Generation, route.Target, route.TargetGeneration))
                        throw new InvalidOperationException($"Cannot initialize route {route.Route}.");
                }
                var rules = manager.GetBuffer<InputRule>(entity);
                var steps = manager.GetBuffer<InputStep>(entity);
                var blocks = manager.GetBuffer<InputBlock>(entity);
                foreach (var check in Checks)
                {
                    Rule rule = check.Rule;
                    rule.FirstStep = steps.Length;
                    rule.StepCount = check.Sequence.Length;
                    foreach (var step in check.Sequence) steps.Add(new InputStep { Value = step });
                    rules.Add(new InputRule { Value = rule });
                }
                foreach (var block in Blocks) blocks.Add(new InputBlock { Value = block });
                return entity;
            }
            catch
            {
                InputSimulation.Destroy(manager, entity);
                throw;
            }
        }
    }
}
