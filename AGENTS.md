# inp

inp turns ordered logical input changes into deterministic, tick-stamped requests. Designers author checks, gates and overrides in assets. A game host owns the devices, the simulation clock and the effects. Seats identify sources. Routes store the independent history and recognizer state for each listener. One source can control many actors, including a shared group.

## Start here

Read [the guide](README.md), [the plan](PLAN.md) and [the runtime contract](docs/runtime.md). For Unity work, update IAFahim/unity-cli-skill with a fast-forward pull and read `skills/unity-cli-field-notes/SKILL.md` before editing. Use Unity 7, one batch Editor at a time with the shared `_work/unity.lock` directory. Let Unity generate serialized assets and metadata. Resolve compiler, Burst and analyzer warnings. Keep runtime data per world and authoring editable in the Inspector.

| Layer | Input and output | Check |
|---|---|---|
| Capture | Input actions to ordered samples | Virtual device tests preserve same-tick edges |
| Transport | Packets to seat lists | Compare reverse arrival and replay with the on-time stream |
| Simulation | Frames to history and signals | Compare matcher with exhaustive enumeration and replay snapshots |
| Custom policy | Symbols to ordered input words | Compare finite tables with the reference interpreter |
| Delivery | Signals to target effects | Run the standalone and Studio examples |

Keep `Inp/` (inside `Packages/com.iafahim.inp`) shared between Unity and .NET and free of engine or sibling library dependencies. Keep one flat folder per assembly at each package root, named identically to its `.asmdef` `"name"`, with `UNITY_INCLUDE_TESTS` on test assemblies and `versionDefines`+`defineConstraints` on optional integrations. Use unmanaged state and caller-owned buffers there. The optional tl package and Studio sample own integration. Inspect `TryHistory`, `TryRead` and ordered signals when diagnosing a move.

Run the Release build, tests and standalone example from the README. Run both benchmarks when changing hot paths, and the Studio example when changing rollback. In Studio install both packages as testables, check the package audit and run EditMode and PlayMode. Check the XML counts and the log. Do not hand-edit Unity YAML, suppress warnings or add source comments.
