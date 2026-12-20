# inp

A fixed-tick input library for .NET games and Unity Entities. One input source can possess an enemy, drive a hundred units or hand control to a replay. Each independently controlled unit can have its own buffer, active Timeline windows and consumption rules.

**Start with the [production plan](PLAN.md) or run the [five-attack example](samples/Standalone/Program.cs).** The example moves an actor two units per attack. A window opens after the fifth press, recognizes the buffered sequence and requests a finisher. Rewinding and removing that press changes the destination and cancels the finisher.

## Try it in Unity

In [Studio](https://github.com/IAFahim/studio), choose **Studio → Build Input Lab**, then press **Play**. Press **J** followed by **K**. Watch the history turn gray as the combo claims both presses. Press **C** twice and **P** once to send the move to 100 units.

For a different Unity project, install [the base package](Packages/com.iafahim.inp/package.json) from disk. Choose **GameObject → inp → Input session** to create an editable action map, bindings, checks, a session and a local seat. Read the generated signals in your own host. See the [Unity walkthrough](docs/unity.md) for the details.

## Run without Unity

Use a .NET 10 SDK. The library targets both .NET Standard 2.1 and .NET 10. These commands run from the repository root and require no other game library.

```sh
dotnet build inp.slnx -c Release
dotnet test inp.slnx -c Release --no-build
dotnet run --project samples/Standalone -c Release --no-build
dotnet run --project benchmarks/Inp.Bench -c Release --no-build
dotnet run --project benchmarks/Inp.Bench -c Release --no-build -- --network
```

Reference [Inp.csproj](src/Inp/Inp.csproj) and enable unsafe blocks in the host. It builds the same [core sources](Packages/com.iafahim.inp/Runtime/Core) as the Unity package. The core contains no device driver, managed service, Unity type or Studio dependency. Its state lives in caller-owned native memory. Unity's Input System handles hardware, action maps, pairing and rebinding.

## What runs each tick

1. The host maps a device, AI, remote peer or recording to a **seat**. A nonzero generation distinguishes a new occupant. The match supports **1,024 seats**. Up to **16** may be registered locally per session, anywhere in that range.
2. A **route** connects one seat to a target and owns its history. Bind more routes to control more actors. Use one route and `Fanout.Expand` for a group sharing all input decisions.
3. The host supplies a **frame** of ordered changes and any active windows. Input blocks can record, clear, reset, mute, provide or take over controls. Empty ticks still advance holds and timers.
4. A **check** matches a sequence and level conditions. Each active check has a slot, priority, firing policy and optional consumption. The world emits ordered, target-specific **signals**. A game host applies the requested stat change, move, task or playback.
5. Save a checkpoint at the start of a tick. A late packet replaces the affected seat's list. Restore the earliest affected state and replay the ordered history, regenerating the effects.

The [runtime contract](docs/runtime.md) covers memory ownership, ordering, rebinds, overload and replay. The [benchmark report](docs/benchmarks.md) gives the tested workloads, timings, allocation counts and limits.

## Build a move

| Design question | Guide |
|---|---|
| How do I match A B C D F, a charge, a mash or a held modifier? | [Checks and timing](docs/matching.md) |
| How do I turn WASD, sticks, a swipe, pinch or aim assist into actions? | [Controls](docs/controls.md) |
| How do I express mechanics with their own memory? | [Finite-state programs and proof](docs/completeness.md) |
| How do I timestamp, predict, record and correct a player's input? | [Network and recordings](docs/network.md) |
| How do I build checks and pair players in Unity? | [Unity authoring and ECS](docs/unity.md) |
| How do I open a check from a Timeline clip? | [Timeline windows](docs/timeline.md) |
| How does input change sv and start a real tl playback through Bond? | [Studio integration sample](docs/studio.md) |

The two optional Unity packages are [com.iafahim.inp](Packages/com.iafahim.inp/package.json) and [com.iafahim.inp.tl](Packages/com.iafahim.inp.tl/package.json). The separate [Studio host](samples/Studio) requires the corresponding Studio submodules. Neither integration is required to build or test the standalone solution.
