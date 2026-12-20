using Xunit;

namespace Inp.Tests;

public unsafe class MatcherTests
{
    const ushort A = 0, B = 1, C = 2, D = 3, F = 4;

    static HistoryEvent Event(long tick, ushort action, Phase phase = Phase.Down, long since = 0, uint order = 0)
    {
        return new HistoryEvent
        {
            Tick = tick,
            Order = order,
            HeldSince = phase == Phase.Down ? tick : since,
            Value = new Sample { Action = action, Phase = phase }
        };
    }

    static int[] Match(Step[] steps, HistoryEvent[] history, long tick, long earliest = 0,
        ActionState[] states = null, long afterTick = -1, uint afterOrder = 0)
    {
        int* indices = stackalloc int[Matcher.MaxSteps];
        fixed (Step* pattern = steps)
        fixed (HistoryEvent* events = history)
        fixed (ActionState* levels = states)
        {
            bool found = Matcher.TryMatchAfter(pattern, steps.Length, events, history.Length,
                levels, states?.Length ?? 5, tick, earliest, afterTick, afterOrder, indices, out int matched);
            if (found) return new ReadOnlySpan<int>(indices, matched).ToArray();
            Assert.Equal(0, matched);
            return null;
        }
    }

    [Fact]
    public void BufferedComboIncludesBothEndsAndCanCrossTheWindowOpening()
    {
        var steps = new[] { Step.Press(A), Step.Press(B), Step.Press(C), Step.Press(D), Step.Press(F).WithinSpan(4) };
        var history = new[] { Event(2, A), Event(3, B), Event(4, C), Event(5, D), Event(6, F) };
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, Match(steps, history, 7, 2));
        Assert.Null(Match(steps, history, 7, 3));
        Assert.Null(Match(steps, history, 5));
        steps[4] = Step.Press(F).WithinSpan(3);
        Assert.Null(Match(steps, history, 7));
    }

    [Fact]
    public void ADeadEndNearTheTerminalDoesNotDiscardEarlierLegalPaths()
    {
        var steps = new[] { Step.Press(A), Step.Press(B).Within(3), Step.Press(C) };
        var history = new[] { Event(0, A), Event(1, B), Event(2, B, Phase.Up, 1), Event(8, B), Event(9, C) };
        Assert.Equal(new[] { 0, 1, 4 }, Match(steps, history, 9));
        steps[2] = Step.Press(C).Within(7);
        Assert.Null(Match(steps, history, 9));
        steps[1] = Step.Press(B).Within(8);
        Assert.Equal(new[] { 0, 3, 4 }, Match(steps, history, 9));
        steps[2] = Step.Press(C).Within(8, 2);
        Assert.Equal(new[] { 0, 1, 4 }, Match(steps, history, 9));
    }

    [Fact]
    public void StrictCanRequireAdjacentEventsOrOnlyAdjacentPresses()
    {
        var steps = new[] { Step.Press(A), Step.Press(B).Strict() };
        var history = new[] { Event(0, A), Event(1, A, Phase.Up), Event(2, B) };
        Assert.Null(Match(steps, history, 2));
        steps[1] = Step.Press(B).Strict(pressesOnly: true);
        Assert.Equal(new[] { 0, 2 }, Match(steps, history, 2));
        history[1] = Event(1, C);
        Assert.Null(Match(steps, history, 2));
        history[1].Consumed = 1;
        Assert.Equal(new[] { 0, 2 }, Match(steps, history, 2));
        history[0].Consumed = 1;
        Assert.Null(Match(steps, history, 2));
    }

    [Fact]
    public void CursorAllowsOverlappingMatchesInTheSameTickAndConsumptionIsExplicit()
    {
        var steps = new[] { Step.Pulse(A), Step.Pulse(A).Within(0) };
        var history = new[] { Event(7, A, Phase.Pulse), Event(7, A, Phase.Pulse, order: 1),
            Event(7, A, Phase.Pulse, order: 2), Event(7, A, Phase.Pulse, order: 3) };
        var copy = history.ToArray();
        Assert.Equal(new[] { 0, 1 }, Match(steps, history, 7));
        Assert.Equal(new[] { 1, 2 }, Match(steps, history, 7, afterTick: 7, afterOrder: 1));
        Assert.Null(Match(steps, history, 7, afterTick: 7, afterOrder: 3));
        Assert.Equal(copy, history);
        history[0].Consumed = history[1].Consumed = 1;
        Assert.Equal(new[] { 2, 3 }, Match(steps, history, 7));
    }

    [Fact]
    public void ChordUsesTheStateBeforeThePressEvenIfTheQualifierWasConsumedOrCancelled()
    {
        var levels = new ActionState[5];
        var steps = new[] { Step.Chord(D, A) };
        var history = new[] { Event(4, D), Event(4, A, order: 1), Event(4, D, Phase.Cancel, 4, 2) };
        history[0].Consumed = 1;
        Assert.Equal(new[] { 1 }, Match(steps, history, 4, states: levels));
        history[0] = Event(4, A);
        history[1] = Event(4, D, order: 1);
        Assert.Null(Match(steps, history, 4, states: levels));
        history[2] = Event(4, D, Phase.Up, 4, 2);
        Assert.Null(Match(steps, history, 4, states: levels));
    }

    [Fact]
    public void ChordRestoresHeldStateEvenWhenOriginalDownIsOlderThanTheBuffer()
    {
        var levels = new ActionState[5];
        var history = new[] { Event(12, B), Event(13, D, Phase.Up, 2) };
        Assert.Equal(new[] { 0 }, Match(new[] { Step.Chord(D, B, 11) }, history, 13, 12, levels));
        Assert.Null(Match(new[] { Step.Chord(D, B, 12) }, history, 13, 12, levels));
        levels[D] = new ActionState { Held = 1, HeldSince = 10 };
        Assert.Equal(new[] { 0 }, Match(new[] { Step.Chord(D, B, 3) }, history[..1], 12, 12, levels));
    }

    [Fact]
    public void ChargeUsesElapsedTicksWhileTheLevelIncludesTheCurrentSample()
    {
        var levels = new ActionState[5];
        levels[D] = new ActionState { Held = 1, HeldSince = 5 };
        var steps = new[] { Step.Hold(D, 3, 4), Step.Hold(A).Not() };
        Assert.Null(Match(steps, [], 6, states: levels));
        Assert.Empty(Match(steps, [], 7, states: levels));
        Assert.Empty(Match(steps, [], 8, states: levels));
        Assert.Null(Match(steps, [], 9, states: levels));
        var up = new[] { Event(9, D, Phase.Up, 5) };
        Assert.Equal(new[] { 0 }, Match(new[] { Step.Release(D, 4, 4) }, up, 9));
        Assert.Null(Match(new[] { Step.Tap(D, 3) }, up, 9));
        Assert.Equal(new[] { 0 }, Match(new[] { Step.Tap(D, 4) }, up, 9));
        up[0] = Event(9, D, Phase.Cancel, 5);
        Assert.Null(Match(new[] { Step.Release(D) }, up, 9));
        Assert.Equal(new[] { 0 }, Match(new[] { Step.Cancel(D) }, up, 9));
        up[0] = Event(9, D, Phase.Up, 9);
        Assert.Equal(new[] { 0 }, Match(new[] { Step.Tap(D, 0) }, up, 9));
    }

    [Fact]
    public void MashConstrainsTheEntireSpanAndNeverWritesAPartialPattern()
    {
        var steps = new Step[3];
        fixed (Step* destination = steps)
        {
            Assert.Equal(0, Step.Mash(destination, 2, A, 3, 7));
            Assert.Equal(default, steps[0]);
            Assert.Equal(3, Step.Mash(destination, 3, A, 3, 7));
        }
        var history = new[] { Event(0, A), Event(1, A, Phase.Up), Event(4, A), Event(5, A, Phase.Up, 4),
            Event(8, A), Event(9, A, Phase.Up, 8), Event(11, A) };
        Assert.Null(Match(steps, history, 8));
        Assert.Equal(new[] { 2, 4, 6 }, Match(steps, history, 11));
    }

    [Fact]
    public void SignedThresholdContactAndDirectionComposeWithQuietAndNegation()
    {
        var levels = new ActionState[5];
        levels[A].Value = Sample.Axis(A, 200, -400);
        var history = new[] { Event(1, F, Phase.Pulse), Event(2, A, Phase.Value), Event(3, B, Phase.Delta) };
        history[1].Previous = Sample.Axis(A, 199);
        history[1].Value = levels[A].Value;
        history[2].Value.W = int.MinValue;
        history[2].Value.Contact = 33;
        var steps = new[] { Step.Value(A, Axis.Y, -500, -400), Step.Cross(A, Axis.X, 200, 300),
            Step.Moved(B, Axis.W, int.MinValue, -1).ForContact(33), Step.Quiet(F, 2) };
        Assert.Equal(new[] { 1, 2 }, Match(steps, history, 3, states: levels));
        history[1].Previous.X = 200;
        Assert.Null(Match(steps, history, 3, states: levels));
        history[1].Previous.X = 199;
        history[2].Value.Contact = 30;
        Assert.Null(Match(steps, history, 3, states: levels));
        history[2].Value.Contact = 33;
        steps[3] = Step.Quiet(F, 3);
        Assert.Null(Match(steps, history, 3, states: levels));
        steps[3] = steps[3].Not();
        Assert.Equal(new[] { 1, 2 }, Match(steps, history, 3, states: levels));
    }

    [Fact]
    public void InvalidDefinitionsAndCountsFailBeforeReadingBuffers()
    {
        Step* steps = stackalloc Step[2];
        steps[0] = Step.Press(A);
        Assert.False(Matcher.Valid(steps, Matcher.MaxSteps + 1, 5));
        Assert.False(Matcher.Valid(null, 1, 5));
        Assert.False(Matcher.TryMatch(steps, 1, null, 1, null, 5, 5, 0, null, out _));
        Assert.False(Matcher.TryMatch(steps, 1, null, Matcher.MaxHistory + 1, null, 5, 5, 0, null, out _));
        foreach (Step bad in new[] { Step.Hold(5), Step.Chord(5, B), Step.Chord(A, A), Step.Tap(A, -1),
                     Step.Release(B, 4, 3), Step.Press(B).Not(), Step.Hold(A).Strict(), Step.Quiet(C, 0),
                     Step.Value(A, Axis.Z, 6, 2), Step.Moved(A, (Axis)5, 0, 1), Step.Pulse(C).Within(2, 3),
                     Step.Press(D).WithinSpan(-1), new Step { Kind = (StepKind)255 } })
        {
            steps[1] = bad;
            Assert.False(Matcher.Valid(steps, 2, 5));
        }
    }

    [Fact]
    public void FullCapacityHasBoundedScratchAndNoWarmAllocation()
    {
        var history = new HistoryEvent[Matcher.MaxHistory];
        for (int i = 0; i < history.Length; i++) history[i] = Event(11, A, Phase.Pulse, order: (uint)i);
        Step* steps = stackalloc Step[Matcher.MaxSteps];
        int* indices = stackalloc int[Matcher.MaxSteps];
        for (int i = 0; i < Matcher.MaxSteps; i++) steps[i] = Step.Pulse(A);
        fixed (HistoryEvent* events = history)
        {
            Assert.True(Matcher.TryMatch(steps, Matcher.MaxSteps, events, history.Length,
                null, 5, 11, 0, indices, out int count));
            Assert.Equal(Matcher.MaxSteps, count);
            for (int i = 0; i < count; i++) Assert.Equal(i, indices[i]);
            long before = GC.GetAllocatedBytesForCurrentThread();
            int successes = 0;
            for (int i = 0; i < 20; i++)
                if (Matcher.TryMatch(steps, Matcher.MaxSteps, events, history.Length, null, 5, 11, 0, indices, out _))
                    successes++;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(20, successes);
            Assert.Equal(0, bytes);
            steps[Matcher.MaxSteps - 1] = Step.Pulse(C);
            Assert.False(Matcher.TryMatch(steps, Matcher.MaxSteps, events, history.Length, null, 5, 11, 0,
                indices, out _));
        }
    }

    [Fact]
    public void PrefixSearchAgreesWithEnumeratingAllSubsequences()
    {
        var random = new Random(8192);
        int matches = 0;
        for (int run = 0; run < 6000; run++)
        {
            var history = new HistoryEvent[random.Next(3, 13)];
            long tick = 0;
            for (int i = 0; i < history.Length; i++)
            {
                tick += random.Next(3);
                history[i] = Event(tick, (ushort)random.Next(2), random.Next(3) == 0 ? Phase.Pulse : Phase.Down,
                    order: (uint)i);
                if (random.Next(7) == 0) history[i].Consumed = 1;
            }
            var steps = new Step[random.Next(1, 6)];
            for (int i = 0; i < steps.Length; i++)
            {
                ushort action = (ushort)random.Next(2);
                Step step = random.Next(3) == 0 ? Step.Pulse(action) : Step.Press(action);
                if (i > 0 && random.Next(2) == 0) step = step.Within(random.Next(2, 8), random.Next(3));
                if (i > 0 && random.Next(3) == 0) step = step.Strict(random.Next(2) == 0);
                if (random.Next(2) == 0) step = step.WithinSpan(random.Next(9));
                steps[i] = step;
            }
            long earliest = random.Next(3);
            int cursor = random.Next(-1, history.Length);
            long afterTick = cursor < 0 ? -1 : history[cursor].Tick;
            uint afterOrder = cursor < 0 ? 0 : history[cursor].Order;
            int[] actual = Match(steps, history, tick, earliest, afterTick: afterTick, afterOrder: afterOrder);
            int[] expected = Enumerate(steps, history, earliest, cursor);
            Assert.Equal(expected, actual);
            if (actual != null) matches++;
        }
        Assert.InRange(matches, 500, 4500);
    }

    static int[] Enumerate(Step[] steps, HistoryEvent[] history, long earliest, int cursor)
    {
        var indices = new int[steps.Length];
        int[] best = null;
        Visit(0, 0);
        return best;

        void Visit(int depth, int start)
        {
            if (depth == steps.Length)
            {
                if (indices[^1] <= cursor) return;
                if (best == null || indices[^1] < best[^1]) best = indices.ToArray();
                else if (indices[^1] == best[^1])
                {
                    for (int k = indices.Length - 2; k >= 0; k--)
                    {
                        if (indices[k] == best[k]) continue;
                        if (indices[k] > best[k]) best = indices.ToArray();
                        break;
                    }
                }
                return;
            }
            Step step = steps[depth];
            for (int i = start; i < history.Length; i++)
            {
                HistoryEvent input = history[i];
                if (input.Tick < earliest || input.Consumed != 0 || input.Value.Action != step.Action) continue;
                if (input.Value.Phase != (step.Kind == StepKind.Press ? Phase.Down : Phase.Pulse)) continue;
                if (depth > 0)
                {
                    int last = indices[depth - 1];
                    long distance = input.Tick - history[last].Tick;
                    if (step.Flags.HasFlag(StepFlags.Gap) && (distance < step.MinGap || distance > step.MaxGap))
                        continue;
                    if (step.Flags.HasFlag(StepFlags.Span) && input.Tick - history[indices[0]].Tick > step.MaxSpan)
                        continue;
                    if (step.Flags.HasFlag(StepFlags.Strict))
                    {
                        bool onlyDown = step.Flags.HasFlag(StepFlags.PressOnly);
                        if (onlyDown && history[last].Value.Phase != Phase.Down) continue;
                        bool blocked = false;
                        for (int j = last + 1; j < i; j++)
                            if (history[j].Consumed == 0 && (!onlyDown || history[j].Value.Phase == Phase.Down))
                                blocked = true;
                        if (blocked) continue;
                    }
                }
                indices[depth] = i;
                Visit(depth + 1, i + 1);
            }
        }
    }
}
