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
            HashSet<(uint Window, ushort Action, long Offset)> checkedOffsets = null;
            foreach (var binding in Routes)
            {
                checkedOffsets?.Clear();
                foreach (var block in Blocks)
                {
                    if (block.Kind != BlockKind.Provide || (block.Route >= 0 && block.Route != binding.Route)) continue;
                    string error = ProviderConflict(binding.Route, block.Window, block.Value.Action, block.Start);
                    if (error != null) return error;
                    if (block.End != 0)
                    {
                        error = ProviderConflict(binding.Route, block.Window, block.Value.Action, block.End);
                        if (error != null) return error;
                    }
                    if (block.Window == 0) continue;
                    foreach (var absolute in Blocks)
                    {
                        if (absolute.Window != 0 || !Provides(absolute, binding.Route, block.Value.Action)) continue;
                        long offset = absolute.End == 0 ? absolute.Start : absolute.End;
                        if (offset <= block.Start || (block.End != 0 && offset >= block.End)) continue;
                        checkedOffsets ??= new HashSet<(uint, ushort, long)>();
                        if (!checkedOffsets.Add((block.Window, block.Value.Action, offset))) continue;
                        error = ProviderConflict(binding.Route, block.Window, block.Value.Action, offset);
                        if (error != null) return error;
                    }
                }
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

        string ProviderConflict(int route, uint window, ushort action, long offset)
        {
            if (offset == long.MaxValue) return null;
            int winner = -1;
            int tied = -1;
            for (int i = 0; i < Blocks.Length; i++)
            {
                Block block = Blocks[i];
                if (!Provides(block, route, action) || block.Start > offset ||
                    (block.End != 0 && offset >= block.End)) continue;
                if (block.Window != window && (block.Window != 0 || block.End != 0)) continue;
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
            if (tied < 0) return null;
            if (window != 0)
            {
                Block best = Blocks[winner];
                foreach (var other in Blocks)
                {
                    if (other.Window != 0 || !Provides(other, route, action) ||
                        other.Start == long.MaxValue || (other.End != 0 && other.End <= offset)) continue;
                    if (Outranks(other, best)) return null;
                }
            }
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
