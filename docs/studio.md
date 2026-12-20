# Run inp with Studio's Bond, sv and tl

The [standalone sample](../samples/Studio/Program.cs) exercises a late two-button combo, two controlled units and a correction that removes a previously applied effect. Run it from the inp repository with .NET 10 and a neighboring Studio checkout.

```sh
git -C ../studio submodule update --init libs/bond libs/sv libs/tl libs/grid-influence libs/sa-motion libs/needle-cs libs/py
dotnet run --project samples/Studio -c Release
```

The project detects both a neighboring Studio checkout and its own location under `studio/libs/inp`. From the Studio root after `./s i`, run `dotnet run --project libs/inp/samples/Studio -c Release`. For another location, supply an absolute path with `-p:StudioRoot=/path/to/studio`. The sample is an optional host outside the standalone inp solution. Its project references Studio's own source projects, including the dependencies of `Sv.Bond`. It links Bond's test helper to assemble a small playable Timeline library, loads the real Lego pack and uses its generated sv kernels.

## Follow a correction

| Tick | Action |
|---:|---|
| 0 | Spawn two units. Bind both to seat 0, generation 7. Arm the Bond reactor once. |
| 2 | The player presses A. Each route retains its own copy in input history. |
| 4 | The combo window opens. Its four-tick lookback includes A. |
| 5 | B is initially missing. The host predicts zero changes. |
| 10 | The head reaches 10. Both units still have their original Power and no active playback. A late B packet for tick 5 arrives twice. The duplicate leaves the tape intact. |
| 4 through 9 | The driver restores the sv epoch beginning at 4, including inp, Bond and playback. Each route recognizes the combo at 5. Bond applies the two effects on each target at 6. |

The sample replaces tick 5 with an empty revision and replays it. Both Power values, both playback counts and the inp, Bond and sv digests must match the original prediction. A further revision restores B and must reproduce the corrected state including the advancing Timeline ticks. Any failed check exits with an exception.

The verified output at Studio `d22afcf` was

```text
PASS two units, A@2 B@5, power 10 -> 17, timeline 1 at tick 4, corrected replay matched inp, sv, Bond and tl
```

## Host contract

The adapter snapshots inp before Bond applies a frame. Its bridge step reads that frame's ordered tape samples, runs `World.AdvanceNetwork` and emits one `EdgeKind.Input` per matching target. The driver sorts the edges before observing them. A reactor then schedules both `boost_power` and `play_tl` for the next tick. The sample's timeline ID is 1 and each target's sv slot matches its playback index.

Regenerate the input edges from the tape on each replay. Bond's `InjectInput` keeps an additional persistent history and appends repeated injections. Feeding regenerated matches to that API would retain stale effects when B is removed.

The demo uses a small, fixed 16-tick window, two stable spawn slots and a scripted rule active on ticks 4 through 6. A continuous host must retire finalized tape history, track target generations and record ownership and lifetime changes. The existing .NET driver calls a managed `IHostBridge` with a `List<Edge>`. Those types live in the sample host. The inp runtime uses caller-owned unmanaged buffers. A Unity host needs explicit fixed-step scheduling and native edge buffers for Burst execution.

See [network and recording](network.md) for packet ordering, retries and rewind boundaries.
