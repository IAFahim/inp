# Which input behaviors can inp express?

A finite input machine can express every **deterministic, causal input policy with finite memory, a finite observation alphabet and bounded output per observation**, subject to its table and buffer limits. This includes games that interpret the same press differently after a particular history, when controlling a different actor or while a timeline window is open. The observation must include the facts that change the answer.

## The contract

Let `Q` be the set of possible policy memories, `A` the observation alphabet and `E` the set of valid input events. Fix an initial state `q₀` and a finite maximum word length `B`. A transition is a total function

```text
F : Q × A → Q × E⁰…ᴮ
```

Here `E⁰…ᴮ` means all ordered words of zero through B events. A program can emit nothing, one event or several in a specified order. A state can represent a combo prefix, a clock modulo a beat period, a cooldown, an ownership mode or the product of several memories.

Each `MachineTransition` contains a destination node and a contiguous slice `[First, First + Count)` of the immutable `InputEvent` pool. Every event carries a seat, source generation and complete sample. Row `q * alphabetSize + a` is the transition for node q and symbol a. A self-loop with count zero is a deliberate no-op. The initial state is the caller's `MachineState.Node`, zero by default.

## Constructive proof

1. Number the finite states and observations. For each pair, evaluate the policy on that pair. Store the destination state in its row and append its output word to the pool. Reuse identical words if desired. There is one row for every pair, so exactly one row applies.
2. The policy and machine begin in the same numbered state and both have an empty output trace.
3. Assume equality of state and ordered output after k symbols. On symbol k + 1 the two systems use the same pair by the induction hypothesis. The selected row was built from that pair. Both append the identical word, including repetitions, and enter the same next state.
4. By induction this holds for every finite trace and every finite prefix of an ongoing session. Conversely, reading a validated table defines a function of exactly the form above. Copying the state value at a symbol boundary and replaying the same suffix against the same immutable program reproduces the same outputs.

The constructor checks all destinations, slices, seat indices, action indices, phases and nonzero generations. Semantic validity still depends on the game. For instance, a signal aimed at a disconnected generation is refused by the world. Keep the relevant routing and world state in the same rollback checkpoint.

## Larger observations through bytes

A host can assign a compact byte to each relevant class, such as rotate, mirror or strike. For a lossless alternative, `MachineSymbols.Encode` emits a frame using the 256 byte values as symbols. All multi-byte integers use little-endian order. Signed components use their 32-bit two's-complement representation.

| Field | Bytes |
|---|---|
| Tick marker and nonnegative tick | `01`, then i64 |
| Context marker, byte length and context | `02`, then u32, then exactly that many bytes |
| Each event, in supplied order | `03`, seat u16, generation u32, action u16, phase u8, contact u32, X/Y/Z/W each i32 |
| End of tick | `04` |

The tick range is 0 through `long.MaxValue - 1`. Phases Down, Up, Value, Delta, Pulse and Cancel have values 0 through 5. Total length is `15 + contextLength + 30 * eventCount`. An empty tick still advances time. A host can include the active window, target, possession epoch or a quantized assist decision in the context. Define the context layout and its version in the game schema.

The encoding is injective. The header fixes the tick and context length. Reading exactly the stated context bytes leaves a boundary at which only an event marker or the final marker is valid. Each event consumes exactly 30 bytes, so marker values inside its payload are unambiguous. These rules recover all fields and their order. `MachineSymbols.Decode` implements this inverse.

To compile a policy over bounded frames instead of individual bytes, construct a prefix tree of valid encoded frames for each source state. A byte moves to the corresponding child and emits nothing until the end marker. That last transition emits the original policy's word and enters the root for the next state. Fill unreachable or invalid branches with a designated error state. The encoding is uniquely delimited, so no valid complete frame is a strict prefix of another. The tree is finite when the allowed context and event counts are bounded. Apply the proof above at every frame boundary.

This construction can be extremely large. Prefer a small classification when two observations always produce the same next state and output for every reachable state. A deterministic policy with memory of the last N observations can always store that suffix as a state, at a worst-case cost of `1 + |A| + … + |A|ᴺ` states. An unbounded counter, external facts missing from the observations, or future information fall outside the guarantee. Surprise randomness can be supplied as a recorded observation or modeled with a finite seeded generator.

## Composition, failure and replay

For two independent policies, use state pairs and a fixed output order. For a pipeline, feed each first-stage output word to the second machine in order using a deterministic symbol mapping. If one step emits at most B symbols and each drives at most C outputs, the pipeline emits at most B × C. Preflight this product and buffer space. Keep proposed state values local until the whole chain and `World.Advance` succeed. Store the committed states, table version and any external context alongside the world's checkpoint. World snapshots cover the world itself. The host owns these additional machine states.

`Machine.TryCreate` accepts 1 through 256 symbols, at least one state, exactly `stateCount * alphabetSize` rows and a word pool addressed by nonnegative signed 32-bit indices. Both table lengths must fit an `int`. Caller-owned, aligned tables stay immutable and alive for every reader. Give each player or independent route its own state. Keep input, output and program buffers disjoint.

`Advance` first follows the entire input and computes the exact required output count in a 64-bit accumulator. An invalid symbol or state, an excessive total or insufficient capacity leaves the state and output buffer untouched. `OutputTooSmall` reports the required count. Success copies words in order and then commits the destination node. Time is linear in symbols plus emitted events. Additional working storage is constant. The encoder and decoder also preflight their buffers.

## Executable evidence

The [machine tests](../tests/Inp.Tests/MachineTests.cs) enumerate every two-state binary machine where a row emits nothing, a zero or a one. Each of four rows has six choices, yielding 1,296 programs. Two starting states and all 63 binary strings of length zero through five give 163,296 traces checked against a separate arithmetic interpreter. Other tests cover invalid programs, byte framing, oversized emissions, zero managed allocations after warm-up and a five-position rune dial. Turning once and mirroring moves the dial to position four. A strike there emits two pulses, which a real inp world recognizes and translates into a timeline request.
