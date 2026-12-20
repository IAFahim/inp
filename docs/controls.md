# Axes, aiming and touch

These helpers run on integer samples in plain C# and use caller-owned state. Apply device calibration before quantizing. Keep the action bindings and tuning values in the game's configuration. Use the same configuration for prediction and replay.

## Movement and direction

Use `Controls.One` (32,767) as full deflection on each axis. Positive X points right, positive Y points up. Convert a `Stick` into a value sample with `ToSample(action)`.

| Task | Operation |
| --- | --- |
| Combine four buttons | `Controls.Wasd(up, left, down, right)` cancels opposite directions and limits diagonal speed. |
| Tune an analog stick | `Controls.Shape(raw, deadZone, saturation, quadratic)` clamps components, applies a radial dead zone, then scales the remaining magnitude. A quadratic response favors small movements. |
| Move relative to a camera or character | `Controls.Rotate(local, right)` maps local +X to the supplied right vector and +Y to its counterclockwise perpendicular. `Unrotate` performs the inverse basis change. |
| Recognize a direction | `Controls.Sector(stick, threshold)` yields one of eight directions above the radial threshold, including equality. Below it the direction is `Center`. |
| Turn a trigger into a button | `Controls.TryGate(action, value, enter, leave, ref held, out edge)` emits one down when the value reaches `enter` and one up when it falls to `leave`. Keep the held bit per source and action. |

Use `0 <= deadZone < saturation <= One`, a positive sector threshold and `leave < enter`. Invalid shape parameters and a zero basis produce a neutral stick. An invalid gate keeps its prior held state. Integer rounding can lose a few units on a rotation round trip. The sector boundary uses the rational tangent 13,573 / 32,768 with equality favoring the cardinal direction.

For a quarter-circle command, emit a pulse whenever the sector changes to a new direction. Map the pulses to distinct actions for down, down-forward and forward. Apply a sequence of three pulse checks with a span limit and finish it with a press check. Store the previous sector in rewindable source state, or record the resulting pulses as the canonical input.

## Aim assistance

The host supplies visible, eligible targets on a common 2D plane. Use screen coordinates for a cursor or the horizontal world plane for a top-down game. A target contains a stable ID, a nonzero generation, an offset relative to the origin, and a velocity relative to the shooter in matching units per tick. IDs can start at zero. Use the same projection for the desired direction and every candidate.

Call `Controls.TryAim(desired, targets, count, settings, previous, out result)`. On success the result contains the selected ID, generation and assisted direction. A failed selection returns the normalized input direction, with generation zero. No direction means no lock.

1. The current offset must have nonzero length within `Range`. The predicted offset equals the current offset plus velocity times `LeadTicks` (0 through 65,535). Zero predicted offsets are skipped.
2. The predicted direction must have alignment at least `ConeCos`. Alignment is a signed integer cosine with scale `One`. A matching previous ID and generation receive `RetainBonus` (0 through `One`) after the cone check.
3. Higher score wins. Ties go to shorter current distance, then smaller ID, generation, predicted direction X and Y. This order gives the same answer when the host enumerates targets differently.
4. `TurnCos` limits the correction from the desired direction. A value of `One` preserves that direction, 16,384 permits about 60°, zero permits 90°, and `-One` permits a full reversal. The exact opposite direction breaks a turn tie counterclockwise. These angles use integer approximations.

Keep the previous lock in the simulation snapshot. To steer gradually across ticks, supply the prior assisted direction as the next facing direction. To assist a player's current aim independently at each tick, supply that tick's desired direction. Rebuild target data from the corresponding simulation tick during replay.

## Multi-contact gestures

Quantize positions to the range `[-One, One]` on both axes with a common spatial scale. Keep each contact ID stable until release. Use separate actions for contacts requiring separate held states. Each pair update takes two previous points and two current points.

`Gestures.TryPair` verifies both IDs, accepts either ordering, and rejects duplicates, replacements and out-of-range coordinates. A changed pair needs a new baseline. A successful `GestureDelta` contains the following channels.

| Sample channel | Meaning |
| --- | --- |
| X, Y | Twice the centroid movement. Keeping half units here prevents cumulative drift. |
| Z | Signed change in distance between the contacts, rounded down at each endpoint. Positive means spreading. |
| W | Sine of the signed twist scaled by `One`. Positive means counterclockwise. |

Use `GestureDelta.ToSample(action)` to emit the channels as a delta and `Step.Moved` to test a component. The full `Rotation` pair contains cosine and sine, distinguishing a half turn from zero turn. If either baseline has coincident contacts, `HasRotation` is false and pan and pinch are still usable.

`Gestures.TrySwipe` checks a single ID's net displacement against an inclusive distance threshold and elapsed tick limit, returning an eight-way direction. Keep the press position and tick until release, and discard them on cancellation. The check allows curved paths with sufficient net displacement.
