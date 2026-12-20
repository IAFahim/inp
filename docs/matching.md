# Building input checks

A check combines an ordered sequence of events with conditions on the current tick. Author each alternative as its own rule. A rule can set or add a value, send an action, start a timeline, or raise another outcome for the game host.

## Recipes

Each row gives the steps for one check. The names in backticks stand for the game's action IDs. All times use fixed simulation ticks.

| Intent | Steps in order |
| --- | --- |
| Finish A B C D F in 12 ticks | `Press(A), Press(B), Press(C), Press(D), Press(F).WithinSpan(12)` |
| Double click with a maximum gap of six ticks | `Press(A), Press(A).Within(6)` |
| Three presses within eight ticks | `Press(A), Press(A), Press(A).WithinSpan(8)` |
| Hold guard while pressing attack | `Chord(Guard, Attack)` |
| Charge for at least 30 ticks, then release | `Release(Charge, 30)` |
| Press attack with no current stun button held | `Press(Attack), Hold(Stun).Not()` |
| Tilt right while the vertical axis is near neutral | `Cross(Move, Axis.X, 16000, 32767), Value(Move, Axis.Y, -3000, 3000)` |
| Move contact 3 left | `Moved(Drag, Axis.X, int.MinValue, -1).ForContact(3)` |
| No recent attack activity | `Quiet(Attack, 6)` |

Set the rule lookback to cover the intended event interval. Lookback 0 limits the rule to this tick. Lookback 6 includes this tick and six earlier ticks. A timeline window can open after a press and still use that buffered event. With recording restricted to capture windows, start capture early enough to include it. For `Quiet(Attack, 6)`, use at least five ticks of lookback.

For a mash, `Step.Mash(destination, capacity, action, presses, spanTicks)` writes a sequence of presses ending in a span check. It returns its length or zero if the request cannot fit. Use the resulting sequence on its own. A span in a longer sequence always starts at the first event of the whole pattern.

## Event and level semantics

* `Press`, `Release`, `Cancel` and `Pulse` recognize distinct transitions. The game can cancel without triggering a charged release. A `Tap` recognizes the release edge and checks the elapsed time since its down. A press and release in the same tick have elapsed time zero. Consuming a tap consumes its release. Include an explicit press step to claim both edges.
* `Hold(A, n)` counts the down tick as sample one. A down on tick 5 satisfies a three-tick hold on tick 7 and a three-tick charge released on tick 8. A maximum of zero leaves hold and release unbounded. A tap maximum of zero accepts only same-tick taps.
* `Chord(D, A)` checks D immediately before A goes down. On the same tick, D then A succeeds, and A then D fails. The matcher walks D's transitions backwards from the current held state. A later release carries its original down tick, including when the down predates the buffer. Consuming D's press preserves its held state. Applying `ForContact` to a chord filters the pressed action.
* `Value` tests one component of the current sample, including the neutral zero state. `Cross` detects a value sample entering an inclusive interval from outside it. An axis jumping across the entire interval misses it. `Moved` checks a delta sample. Use separate action IDs for concurrently active contacts that need independent held state.
* `Hold`, `Value` and `Quiet` are level conditions evaluated at the current tick, regardless of their place in the list. All must be satisfied. `Not()` inverts a level. `Quiet` checks for absence of any unconsumed event for its action and optional contact in the requested trailing ticks, clipped to visible history. Levels contribute zero event indices.

By default unrelated events can occur between steps. `Strict()` on a later step requires the preceding matched event to be the previous unconsumed event. `Strict(pressesOnly: true)` requires the previous matched event to be the previous unconsumed down, allowing intervening releases and analog changes. `Within(maxGap, minGap)` checks the gap to the preceding event. Both gap and span endpoints are inclusive. Distinct events can be matched in the same tick.

## Calling the matcher

Pass contiguous chronological history with strictly increasing `(Tick, Order)` pairs, the state at the requested tick and a separate index buffer with room for every step. `Matcher.Valid` checks the pattern before a run. The caller owns all memory. `TryMatch` and `TryMatchAfter` leave history and state intact. They return the earliest legal terminal event and choose the most recent legal predecessors in reverse order. The resulting indices are in chronological order. The caller decides which to consume after arbitration.

`TryMatchAfter` accepts only terminals strictly newer than the supplied tick and order. Use -1 for the initial cursor. Prior events remain available for overlap, so three pulses can yield two successive pairs. Marking both matched events consumed instead gives disjoint pairs. A pure level check can succeed with zero indices and should be scheduled once per tick.

The search supports up to 64 steps and 1,024 history events. One bit per matching prefix records reachability at each event. The previous step's admissible time range moves monotonically as the matcher scans backward. For each viable terminal, the latest viable predecessor also has the latest possible start, so a maximum span can be checked once. This keeps one search within `O(steps × events)` time and at most 10,496 bytes of explicit stack scratch. The single-event path skips the prefix tables. The tests compare the search with exhaustive enumeration on 6,000 deterministic cases.
