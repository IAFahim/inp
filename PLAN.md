# inp production plan

**Decision for review.** Separate the person or program supplying input from the actor interpreting it. A seat supplies an ordered stream. Each route owns a listener's history. A Timeline clip can enable checks and controls on that route. Successful checks emit requests to the gameplay host. The same moveset works for a player, a possessed enemy, an AI source and a replay.

The standalone library, Unity adapter, optional tl adapter, executable samples, tests and benchmarks live in this repository. This plan identifies what they guarantee and what the game team still needs to validate before shipping.

## 1. A move, from button to effect

Imagine a swordsman who can start a finisher with A B C D F, or use a shorter move when F never arrives. A second fighter listens to the same controller but is recovering from a hit.

| Tick | Input and timeline | Expected result |
|---:|---|---|
| 10–12 | A, B, C arrive in order. | Each route records its own history. |
| 13 | D arrives. Both checks on the swordsman are active. | The short move waits two ticks. The second fighter's closed gate prevents the action. |
| 14 | The player continues holding D. | A check for D held plus another press can inspect the held state at the exact press. |
| 15 | F arrives at the deadline. | The higher-priority long check wins, consumes its five edges on the swordsman's route and requests the finisher. |
| 15, alternative | No F arrives. | The short check wins when its delay expires. |
| 16 | A later authoritative correction changes tick 15. | Restore the common start-of-tick state and regenerate the affected effects. |

Give both checks one nonzero group, distinct slots and enough lookback to keep A through the deadline. Use a two-tick gap on F and defer the short check by two ticks. Clear the recovering fighter's history at entry if that actor may never use presses from recovery. Otherwise the authored lookback decides what can carry over. The [executable prefix test](tests/Inp.Tests/WorldTests.cs) verifies both branches.

For a simpler first run, the [standalone sample](samples/Standalone/Program.cs) uses five attack presses. Its game code moves two units per press and interprets one Play request. The fifth press changes the destination from 8 to 10. The [Studio sample](docs/studio.md) instead connects two units to a real Bond reactor, changes sv Power from 10 to 17, starts tl playback and reverses both effects after a correction.

## 2. Boundaries and responsibilities

| Layer | Owns | Durable record |
|---|---|---|
| Platform adapter | Device pairing, rebinding, accessibility settings and conversion to logical actions | Binding profile and quantization version |
| Source and transport | Seat, occupant generation, time assignment, revisions, ordered changes, prediction and finality | Input tape plus roster and authority changes |
| Input simulation | Persistent values, held state, route filters, histories, check cursors, deadlines and signal order | Native world checkpoint and immutable program version |
| Timeline adapter | Per-actor window visits, activation identity and clock policy | Playback state and pending gates |
| Game host | Team rules, world queries, targeting eligibility, movements, tasks, stats, playback and confirmed presentation | Matching gameplay checkpoint and effect identity |

The core depends only on .NET primitives and caller-owned memory. The Unity host uses managed assets and Input System callbacks at the boundary. The fixed-step Entities system and matching path run in Burst using unmanaged data. The optional Studio example uses the existing managed Bond host API. No library core needs to reference another.

A phone controller would be another authorized input sender with the same seat, generation, clock and packet contract. Its app and transport are outside the library. Unity retains responsibility for hardware.

## 3. Designer building blocks

| Designer intent | Compose these pieces |
|---|---|
| Trigger a task, set an intrinsic to 3, increment a stat or start a Timeline | Choose a check and emit `Task`, `Set`, `Add` or `Play`. Use the ID as the host lookup key and the argument as the authored parameter. |
| Press, release, cancel, hold, tap or charge | Use the corresponding step. Separate release from cancellation to avoid triggering a charge on focus loss. |
| Chord, sequence, mash, double click or directional motion | Combine Chord, ordered steps, gap and span limits, Mash and sector-change pulses. |
| Exclude an action or accept alternatives | Negate a level, require Quiet, author alternatives in one group or use a finite-state program for context-sensitive exclusions. |
| Clear every attack, forget one double-click check or clear all | Clear one action, Reset its check slot, or Clear action −1. For an action family emit one block per member. |
| Freeze a character, drive a cutscene or hand back control | Block selected actions, Takeover and Provide scripted controls, then rearm held physical buttons on release. |
| Read WASD, sticks, mouse, multitouch, rotation or a custom sensor | Quantize into persistent vectors, relative deltas, button transitions and pulses with stable action and contact IDs. |
| Aim assistance or camera-relative movement | Shape and rotate input, score eligible targets with stable ties and limit correction. Save the relevant context for replay. |
| Recognize a rhythm, stance, rune dial or another stateful grammar | Supply a deterministic state table and observations to `Machine`. The program emits ordinary ordered input events. |

### Timeline recipes

| Design intent | Implementation |
|---|---|
| Buffer a move | Window ID and Capture, with record-only mode when desired |
| Clear history | Clear at entry before fresh events, or Reset for one check |
| Match a command | Step sequence, lookback, gap, span, strictness, group, priority, consumption and deferral |
| React to a button | A single-step rule with Once, EachMatch, OnRise or WhileTrue |
| Move and aim | Controls and a Move or Aim request interpreted by the game |
| Override control | Block, Takeover, Provide or a scheduled possession change |
| Follow a field | The grid system supplies a direction sample to a route |
| Follow a spline | The spline follower supplies a direction or target sample |
| Navigate | The navigation system supplies a steering sample |

The new authoring model uses a reusable check program and one generic tl window clip. A game supplies pathfinding, spline evaluation and navigation. Old serialized clip assets need explicit migration. A held bitmask can hide a complete down–up–down sequence within one tick. The ordered source stream preserves those transitions when the adapter receives them.

## 4. Multiplayer and scale

- Configure at most 1,024 match seats. Reserve up to 16 locally per session. Index 1023 is a valid local or remote seat. The local count is independent of how many actors each seat controls.
- Apply joins, leaves and possession changes at fixed boundaries with generations. Bind several routes to one seat for characters with independent timelines. Bind different seats to the same target for separate roles, with an explicit game rule for conflicting commands.
- Share a route only within a group that has identical input state and eligibility. Delivery can still target 100 different members. A member with a different stun, window or consumption decision needs separate recognition.
- Save the full simulation at a common boundary. Validate session, schema, seat assignment, sample count and revision before accepting ordered packets. Missing changes preserve held controls and axes. Limit prediction time and neutralize disconnected sources.
- Regenerate derived effects during replay. Commit irreversible presentation once after finality or deduplicate against a stable tick and event identity. Keep network ingress separate from regenerated Bond events.
- Budget on the observed workload. The [measurements](docs/benchmarks.md) show 0.264 ms mean for 1,024 independent players and 0.555 ms mean for 1,024 groups of 100 with shared controls. The 102,400 independent histories cost 30.222 ms on one thread. That configuration misses a 60 Hz total frame budget before gameplay.

## 5. What can be proved

For a finite set of observations and a finite set of memories, any deterministic causal policy with bounded output is a transition table. A row maps one memory and observation to the next memory and an ordered output word. The implemented interpreter can represent such a policy when its tables and buffers fit. The [constructive proof](docs/completeness.md) covers byte framing, composition and replay. This gives an extension mechanism for a mechanic missed by the named checks.

There is no finite proof that a particular set of convenience blocks is ideal for every game. Two games with identical observable histories but different required results need some distinguishing information. A mechanic requiring an unbounded exact count cannot live in bounded memory. A finite table can also be impractically large. Those are real limits on what any such library can promise.

| Property | Reason and executable evidence |
|---|---|
| Reproducible corrections | Equal initial state, immutable data, ordered observations and context give the same next state. Induction extends equality to a replayed suffix. The Studio sample verifies removal and reinstatement across four systems. |
| One fresh press on possession | A changed binding rearms already-held buttons and accepts fresh transitions. All 32,768 five-tick traces of two button levels and a choice of controller per tick agree with a separate reference rule. |
| No silent partial frame | Prepare and evaluate in a separate bank, committing only on success. Tests exhaust history and signal capacity and check the unchanged clock and state. |
| Stable selection | Canonical seat order, explicit per-seat order, sorted routes, priority and slot break ties. Tests include receipt in reverse seat order and different aim candidate orders. |
| Exact sequence search within bounds | Prefix reachability preserves viable alternatives. A slow reference enumerator checks 6,000 deterministic cases. |
| General finite-state behavior | All 1,296 binary two-state programs of the tested form agree with a reference on 163,296 traces. This is test evidence alongside the mathematical proof. |

## 6. Release gates

| Gate | Current evidence | Acceptance for the game |
|---|---|---|
| Standalone core | .NET Standard 2.1 and .NET 10 build cleanly. 58 .NET tests passed. | Pin the schema, action IDs, capacity limits and reference traces for each moveset. Run on every supported CPU architecture. |
| Unity adapter | All 14 EditMode tests passed in Studio on Unity 7000.0.0a22, covering virtual gamepads, Burst, tl windows, editable timing and preservation of designer changes. The original 11 also passed on 7000.0.0b2. | In a player build, test paired hardware, focus loss, hot unplug, remapping and 16 local users. |
| Studio host | All three Input Lab PlayMode tests passed, including a virtual gamepad and delivery to 100 units. The standalone Bond, sv and tl replay sample also passed. | Bake a game Timeline, verify frame offsets and compare live, replay and headless outcomes. |
| Multiplayer | The synthetic 1,024-seat packet benchmark processed 4,096 changes per tick and replayed corrections. | Run the actual transport with 1,024 simulated clients, jitter, reordering, loss, disconnect, reconnect and a correction older than the retained window. Verify resynchronization and bandwidth. |
| Performance | Warm measured loops allocated zero managed bytes. Independent and shared costs are published. | Measure the production action count, burst density, history, fanout, checkpoint depth and catch-up ticks on target hardware. Set a per-system budget inside the total frame budget. |
| Authoring | The program inspector validates programs and orders checks. | Give designers a move list with expected outcomes at first tick, last tick, one tick early and one tick late. Exercise possession, group splits and recovery. |

### Defaults to review first

1. **Possession** requires release and re-press of an already-held button. Movement axes transfer immediately.
2. **Timeline timing** uses forward crossings to prepare checks for the next input tick. A paused clip with no crossing closes its gate. A sustained-pause game can instead publish the active window table directly.
3. **Ambiguous combos** use explicit precedence and a bounded delay. A short action fires immediately unless the designer opts into deferral.
4. **Late input** can replace predictions within retained history. The host must choose a timeout and authoritative recovery path beyond it.

The next production milestone is one playable encounter with a human, a possessed enemy and a group. Capture the same encounter as a tape, introduce a late finisher correction and confirm that positions, stats, playback and delivered effects converge before increasing player count.
