# Fixed-tick input across a network

A packet replaces the complete ordered sample list for **one seat, one source generation and one simulation tick**. A phone, an AI controller and a local device can all produce this same list. The host owns transport, authentication, seat assignments, clock samples and which ticks are final. The library owns the bounded tape, revisions, ordering and replay cursor. Gameplay routes live in the input world.

## Start a session

Allocate a separate 8-byte-aligned block of `NetTape.Bytes(seats, ticks, samplesPerSeat)` bytes. Zero means invalid dimensions. Call `NetTape.TryCreate(memory, bytes, seats, ticks, samplesPerSeat, session, schema, startTick, out tape, config.Actions)`. Match the world's seat count and initial tick. A match supports 1,024 seats indexed 0 through 1,023. The host maps up to 16 local people on one PC to their assigned match seats. Generations start at one. The schema should identify the action IDs, quantization, tick rate and rule data shared by the peers.

Count space for the oldest replayable tick through the furthest accepted future tick, including the extra ticks a host can require for an earlier checkpoint. Each seat has its own sample limit per tick. Values occupy fixed storage even on quiet ticks. Keep input, output, tape and checkpoint buffers disjoint. The caller owns their lifetime. Copies of the tape share the same cursor and storage. Serialize mutations on the simulation thread after draining transport queues.

## Capture and send

1. Convert each device timestamp with `NetClock.TryTick`. The result is `anchorTick + floor((timestamp - anchorTime) * ticksPerSecond / unitsPerSecond) + delayTicks`. Times use one nonnegative monotonic clock. A transition exactly at a boundary belongs to the new tick. A transition just before it belongs to the previous tick. The function rejects invalid clocks and out-of-range results.
2. `TryEstimateTick` pairs a server tick with the midpoint between local request and response timestamps. Path asymmetry and server time spent between request and response affect this estimate. Keep the chosen tick on queued samples and apply later clock corrections to future scheduling. Apply the input delay once across the host and its command layer.
3. Collect ordered transitions for each seat. Preserve a down, up, second down and a chord press even if all four occur within the tick. Use distinct actions for independent held levels. Contact IDs carry source information. A zero-sample packet confirms an idle tick.
4. Use `NetCodec.Write` with the negotiated header and list, or `Submit` on the local tape followed by `tape.Write`. Allocate `NetCodec.Bytes(count)` bytes for the packet. For unreliable transports, resend unacknowledged ticks within the rollback window. Repeat the same revision and bytes on a retry. Increase the revision to replace a tick, including replacing a press with an empty list. End the generation or session before its counters wrap.
5. Inspect the packet with `NetCodec.Inspect`, look up the sender's authorized seat and generation **at the packet tick**, and call `tape.Receive(packet, length, authorizedSeat, generation)`. Resolve authority from the host's historical ownership table. Use `Submit` for trusted local producers. Validate game-specific limits on axes and payloads at ingress.

`Receipts(seat, generation, newest)` returns a 64-bit presence mask. Bit zero represents `newest`, bit one the previous tick. `Describe` supplies the exact revision and count. Acknowledge the revision when corrections are possible. A received frame can still change until the host finalizes it.

| Result | Host behavior |
|---|---|
| `Ok` | The full list was accepted. Check `DirtyFrom` before simulating. |
| `Duplicate` or `StaleRevision` | Keep the existing list. |
| `Conflict` | Two lists claim the same revision. Resolve the conflict with the authority. |
| `WrongGeneration` or `UnauthorizedSeat` | Check the historical assignment. After an authoritative source change, invalidate the old generation from its effective tick. |
| `TooOld` | Request a state correction or apply the session's explicit late-input policy. |
| `TooFarAhead` or `HistoryFull` | Finalize and retire safe history, increase the negotiated window on restart, or wait. |
| `TooManySamples` or `BufferTooSmall` | Preserve the complete list. Retry with enough scratch space or resolve the negotiated capacity mismatch. |
| Invalid format, sample, session, version or schema | Reject the packet before simulation. |

## Simulate and correct

Save a start-of-tick checkpoint, including source lifetimes, routes, timeline state, simulation state and any world-dependent aim selection. Apply scheduled joins and binding changes in a stable order. Pass the active blocks and rules to `world.AdvanceNetwork(ref tape, frame, scratch, capacity, out status, out missing)`. Publish signals only when both the return value and `status` are `Ok`. A failed world step returns the tape cursor to the same tick.

`Read` visits seats in ascending order and preserves each seat's supplied order. It advances `Head` once on success. A missing seat emits zero changes. Held buttons and persistent axes continue in the world. Pulses and relative deltas expire. `missing` counts all absent configured seats, including unused seats. For lockstep, check receipts for the active seats before advancing. For prediction, bound the maximum gap and schedule a disconnect or neutralization on timeout to avoid indefinitely held controls.

A changed list below `Head` marks the earliest affected tick in `DirtyFrom`. A higher revision with identical values and a late empty list filling a predicted empty tick need no replay. While dirty, ordinary reads return `RewindRequired`.

1. Keep the old `Head` as the exclusive replay endpoint. Select a common checkpoint at or before the earliest correction. A routing correction can independently require an earlier checkpoint, even when the raw lists agree.
2. Verify every subsystem can restore that checkpoint before moving any of them. For inp, check `checkpoints.CanRestore(world, start)` and `tape.CanRewind(start)`. If any subsystem cannot restore, obtain a coherent authoritative snapshot.
3. Call `checkpoints.Rewind(ref world, ref tape, start, out previousHead)` and restore the remaining worlds at the same boundary. Regenerate every tick through `previousHead - 1`, including scheduled source changes. Use the retained tape for input. Rebuild derived matches exactly once and deduplicate presentation effects by stable event identity.
4. Once the oldest safe checkpoint advances, call `DiscardBefore(oldestSafeTick)`. Stale packets are refused and the ring reuses the freed slots. Keep any still-needed epoch prefix.

The [Studio sample](studio.md) exercises an actual late correction and its reversal.

## Packet and recording formats

Version 1 uses explicit little-endian fields. A packet has a 44-byte header followed by exactly `count` 24-byte rows. Reserved fields must be zero.

| Offset | Header field |
|---:|---|
| 0 | ASCII `INPF`, four bytes |
| 4 | Version u16, reserved u16 |
| 8 | Session u64 |
| 16 | Schema u64 |
| 24 | Tick i64, from zero through `long.MaxValue - 1` |
| 32 | Generation u32, revision u32 |
| 40 | Seat u16, count u16 |

Each row stores action u16, phase u8, reserved u8, contact u32, then signed i32 components X, Y, Z and W. The phase values are Down 0, Up 1, Value 2, Delta 3, Pulse 4 and Cancel 5.

For a replay file, save the initial world and external schedule alongside the ordered input records. Call `SaveTick` on finalized ticks before discarding them. Passing a null output with capacity zero returns `BufferTooSmall` and the required byte count. Each record starts with ASCII `INPR`, version u16, configured seat count u16, session u64, schema u64, tick i64 and total record length u32. For every seat in ascending order it contains a u32 length followed by that seat's wire packet. A zero length preserves a missing seat. An explicit idle seat has a 44-byte packet.

Initialize replay at the same start tick, session and schema. Call `LoadTick` with each complete record at the current head, then advance once using the same rules and routing schedule. The loader validates the entire record before installing any seat. A saved prediction captures the values known when it was written. Use finalized ticks for an authoritative recording.
