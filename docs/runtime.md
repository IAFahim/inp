# Runtime contract

## Ownership and clocks

Use one `World` per independent simulation. `World.Bytes(config)` returns zero for invalid capacities. Pass at least that many bytes of contiguous, eight-byte-aligned storage to `World.TryCreate`. Keep the storage alive and at a stable address through the last reader. Free it once on teardown. A copied world aliases the same memory but has its own clock and bank pointers. Advance the authoritative value by reference. A checkpoint is the way to make an independent copy.

Keep the storage for the world, network tape, program, checkpoint ring, source events, scratch and expansion outputs disjoint. The caller guarantees pointer lifetimes, lengths and exclusive mutation. A frame borrows its buffers only during the call. The core runs synchronously. Separate worlds can run independently. Use one writer per world.

`world.Tick` is the next simulation tick, starting at the supplied nonnegative time. A successful `Advance` processes exactly that tick. Output remains readable in `world.Signals[0..SignalCount)` until the next advance, restore or disposal. Every signal carries the processed tick, route, slot, ID, activation, seat, target, both generations and an ordinal. The final matched event supplies the value. A level-only check supplies the current value of its last step's action.

Use `JoinLocal(seat, generation)` for a local participant and `Join` for a remote, AI or replay source. A repeated live join with the same generation is idempotent. A higher generation retires the old one and disconnects its routes. A retired generation cannot return. `ReleaseLocal` relinquishes the host reservation. `Leave` retires the seat. Local reservations belong to the host, outside the simulation digest and snapshot. Reconcile actual devices with the restored roster when replaying changes in possession.

## Routing and switching

`Bind(route, seat, generation, target, targetGeneration)` takes a route index, a live seat and a game-owned identity. Repeating the same binding preserves the history. Changing any part clears that route's history, check state and filtering. A held physical button must return to neutral before the new target can press it. Persistent axes inherit the current value. No artificial button down is generated. Apply switches before collecting that tick's effects and record their effective tick for replay. Check target generations against the game world before delivery.

Use separate routes for different listeners, even when they share a seat. A game can bind a driver and gunner to the same vehicle with separate action filters. If two sources can change the same game field, define the arbitration in the host. A seat is independent of the entity index and of any controller device ID.

For identical listeners, bind one route to a group identity. Store one `Audience` per route pointing into a sorted slice of distinct `Recipient` IDs and nonzero generations. `Fanout.Expand` verifies the audience identity, slice, ordering and output space before writing. It visits each source signal and then the recipients in target order. It assigns a new global ordinal and keeps the source route. A failed expansion leaves the output untouched. Retry expansion against the same signals before advancing again.

Shared and independent processing give the same per-target action sequence when their initial input states, incoming events, programs, windows, overrides and consumption all agree. They have different route IDs and can interleave effects on different targets differently. For cross-target effects, impose a common game-level delivery order or keep independent routes. Split groups before a member needs distinct recognition. To preserve an existing combo across a split, replay the retained history from a common checkpoint with independent routing. A fresh bind intentionally starts empty.

## Events, windows and arbitration

| Input phase | State and history |
|---|---|
| `Down`, `Up` | Keep transitions in the order supplied. Ignore duplicate downs and unmatched ups. |
| `Value` | Retain the most recent four integer components until a change or cancellation. Identical values and contacts coalesce. |
| `Delta`, `Pulse` | Keep each occurrence. The visible route value is the latest occurrence for this tick and expires on the next one. Sum relative movement in the host if needed. |
| `Cancel` | Neutralize a held button or persistent value. A cancel can fire its own check and cannot complete a release. |

Define each logical action consistently as a button, axis or impulse. Contact IDs identify individual observations. Give simultaneously held contacts distinct action slots. Quantize before simulation. For text, voice commands, poses or custom peripherals, let the platform perform composition, recognition and tracking. Encode the result using ordered pulses, axes, contact IDs or versioned context bytes. Record any external facts used by a check.

Intervals are half-open `[Start, End)`. End zero is unbounded. Window zero uses absolute ticks. A positive window ID requires a matching `Window` entry and makes offsets relative to its start. Sort entries uniquely by route then ID. Preserve the start and activation while the window stays open. Remove it to close. Change activation on a restart. `Lookback` counts previous ticks in addition to the current tick, including eligible events before a window opened.

Each tick runs in this order.

1. Validate input ownership, windows, definitions and active slots. Retire events older than the configured tick horizon.
2. Apply controls to each bound route. `Capture` enables edge matching for selected actions when `RecordOnlyInWindows` is one. Levels continue to update. `Clear` marks prior events consumed on its start tick. `Reset` starts one rule slot fresh at that tick. Action −1 selects all for filters. Route −1 selects all routes for rules and blocks.
3. `Block` suppresses physical and provided input, cancelling an active hold. `Takeover` masks physical changes while allowing providers. `Provide` supplies its own action every active tick and overrides physical changes for that action. The lowest priority number wins, then the lowest slot. An unresolved winning tie fails the frame. Actions process in increasing ID order, before physical events. Ending an unblocked provided hold emits an up. Returning control requires a fresh physical press. For scripts requiring a specific ordering of several changes in one tick, use ordered source events.
4. Changes on a seat update its source state and all listening routes. Route history retains consumed transitions so the matcher can reconstruct chord timing. Clearing, consuming and capture filtering affect eligibility and do not reclaim capacity before expiry.
5. Evaluate routes in index order. Within a route evaluate active checks by ascending priority then slot. `Consume = 1` claims the selected events for that route. It leaves held state and all sibling routes intact. `Outcome` and `Argument` carry the requested game effect. A signal alone never mutates an external game world.

| Rule control | Behavior |
|---|---|
| `Once` | Fire once for a continuous activation. |
| `EachMatch` | Advance an event cursor after each terminal, including multiple matches in a tick. A pure level can fire once per tick. |
| `WhileTrue` | Fire while the condition remains true, including a buffered unconsumed event still in view. |
| `OnRise` | Fire on a false-to-true change. Consecutive matching ticks remain true. |
| `RepeatTicks` | Enforce a minimum interval after emission. |
| `Group` | A positive group gives the first winner exclusive use on this route and tick. Lower-ranked alternatives discard pending prefixes through that tick for their continuous activation; an unrelated rule reusing a slot is not part of that group loss. An explicit Reset remains a slot-level cutoff. |
| `DeferTicks` | Wait for a matched terminal to age, or a level to persist. Keep the full prefix in lookback until its deadline. |

For A B C D versus A B C D F, put both checks in one group. Give the longer check higher precedence and consume its events. Limit F to two ticks after D. Defer the shorter check by two ticks and allow enough lookback to retain A through the deadline. A completion on the deadline wins. The [world tests](../tests/Inp.Tests/WorldTests.cs) exercise both outcomes.

## Limits and failure

`Config` sets seat count, actions per seat, routes, events per route, ticks retained, rule slots per route and signals per tick. Valid seat indices are 0–1023. Local registration allows 16 seats. Action IDs are 16-bit. A check accepts 1–64 steps. History holds 1–1,024 transitions per route. Configured arrays must fit their index types and the host's address space. Reserve the worst-case burst over the whole history horizon, including repeated impulses, cancels and supplied inputs. The horizon and capacity are separate limits.

`Advance` validates and evaluates into a second bank. Only a successful tick swaps it into use. A failed tick publishes zero signals, preserves the clock and live simulation state and can be retried with a corrected frame. Joins and binds made before the call are separate operations. Check their return values. A persistent capacity mismatch requires resizing the configuration and rebuilding from an appropriate earlier state. Never silently discard a critical edge or apply part of the effects.

The world copies one bank per tick. Each route visits all configured actions and submitted blocks. Sorting active checks by insertion costs up to the square of the active check count per route. One sequence search costs at most steps times visible events. `EachMatch` can search repeatedly, so include repeated matches when planning the worst case. Shared expansion scales with delivered signals.

Use `Capture` and `Restore` or `Checkpoints` for trusted local snapshots on the same native layout, with a schema ID identifying immutable game data. Treat `Digest` as a regression fingerprint. It gives no security or cross-ABI guarantee. Use [the packet and recording formats](network.md) for interchange. Save the game world, Timeline, external program states, routing schedule and any assist decisions at the same tick boundary.

Local snapshot image version 3 distinguishes group-loss prefix cutoffs from explicit slot resets and retains the active provider's priority. Earlier local snapshots and checkpoint-ring images are incompatible and are rejected by `CanRestore` and `Restore`. Create new checkpoints from a coherent initial state under the current runtime. The network packet and recording formats are unchanged.
