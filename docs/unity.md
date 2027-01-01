# inp in Unity

In Package Manager, choose **+ > Install package from git URL** and paste `https://github.com/IAFahim/inp.git?path=/Packages/com.iafahim.inp`. For a local clone, choose **Install package from disk** and select `Packages/com.iafahim.inp/package.json`. Use Unity 7 with the Input System enabled in Player Settings. The package declares Entities, Collections, Burst and Input System dependencies. The simulation assembly `Inp` also builds in plain .NET. The adapter assembly is `Inp.Unity`, with types in `Inp.UnityHost`.

## Start with working controls

Choose **GameObject → inp → Input session** in an open scene. The command adds one GameObject with Input Session and Input Seat already connected. It creates or reuses **Assets/Input Starter**. Choose **Tools → inp → Create starter controls** for just the assets. Both commands keep existing assets, including your edits.

| Asset | What to edit |
|---|---|
| Controls.inputactions | Keyboard and gamepad bindings. Change the binding path on the desired action. |
| Bindings | Drag Input Action references to the logical action IDs. IDs 0, 1 and 2 mean Light, Heavy and Guard in the starter program. |
| Moves | Open Checks. Each name expands to its rule and ordered steps. Choose a check type to see only its relevant options. The summary shows priority order, IDs or names, timing constraints and outcomes. |

The starter generates input signals for your game. The separate [Studio](https://github.com/IAFahim/studio) project provides the visual example. Choose **Studio → Build Input Lab**, then Play. **Studio → Demos → inp** gives shortcuts to the same scene and its editable assets in **Assets/Input Lab**.

| Try | Default input | Result in Input Lab |
|---|---|---|
| Rising strike | J then K within 30 ticks | The two presses are consumed. |
| Flurry | J three times within 45 ticks | The three presses are consumed. |
| Counter | Hold Left Shift and press K | The guard must already be held when K arrives. |
| Switch | C | Cycle between two fighters and a squad. A new binding starts with fresh history. |
| Clear | X | Prior events become ineligible on the next step. |
| Block | B | Suppress attacks for the duration in Lab Settings. |
| Show combo | P | A scripted takeover supplies Light and Heavy through the same checks. |

On a gamepad use west, north and left shoulder for Light, Heavy and Guard. Right shoulder switches targets. D-pad down, left and up clear, block and demonstrate. The scene also provides clickable controls. Its Guard button toggles the held state. The demo interprets the starter rule IDs. Keep those IDs when tuning the supplied moves. A custom host can interpret them differently.

To test a designer edit, stop Play, open **Moves → Checks → Rising strike → Sequence** and change the second step's maximum gap from 30 to 4. The supplied move spaces its attacks 14 ticks apart, so **P** now ends with a Heavy. Restore the gap to 30 and it ends with Rising strike. If increasing the gap beyond the check's Lookback, also extend Lookback and retain enough history.

## Build a two-button combo

1. Create an Input Actions asset. Give its gameplay map two **Button** actions, Light and Heavy. Use the default press behavior. Put keyboard and gamepad bindings for the same move on the same action.
2. Use **Assets → Create → inp → Action bindings**. Add two entries. Drag the Light action into Source for action 0 and Heavy into Source for action 1. Choose Button for both. These numbers identify logical actions across clients.
3. Create an **inp → Input program**. Under Routes add route 0, seat 0, generation 1, target 50, target generation 1. Seat numbers and route indices start at zero. Match the target and generation to the game’s stable identity for that actor.
4. Under Checks add one entry. Set Rule to route 0, slot 0, ID 20, Each Match, lookback 8, consume 1, outcome Play and argument 13. Add two Press steps for actions 0 then 1. On step two, enable Gap with minimum 0 and maximum 5. This accepts two ordered presses up to five simulation ticks apart, including the same tick. To require Light to stay held while Heavy is pressed, replace both steps with one Chord using action 1, qualifier 0 and minimum 1.
5. Add **Input Session** to a GameObject in the main scene and assign the program. Add **Input Seat**, assign Session and Profile, and set seat 0 and generation 1. Press Play. A successful match emits `InputSignal.Value` with target 50, ID 20 and argument 13. The gameplay host consumes this signal to play timeline 13.
6. To drive a group, increase the Routes capacity, add a route per additional target with the same seat and generation, and set the check’s route to −1. Each route keeps its own history and consumption. Increase Signals for the maximum simultaneous output.

Rules and blocks use simulation ticks. Start is inclusive, End exclusive, and End 0 keeps the interval open. Window 0 uses absolute ticks. A positive Window ID uses offsets from that route’s active window start. Assign every simultaneously active check a distinct slot. Smaller priority numbers run first. The program inspector validates configuration and previews the ordered checks.

A **Provide** block can synthesize a button or axis. Set Value to the desired sample and assign the active interval. **Takeover** suppresses physical input in that interval. **Clear** consumes buffered events for the selected action, **Block** gates input, **Reset** resets the chosen rule slot, and **Capture** records selected actions when Record Only In Windows is enabled. Action −1 selects all actions for filters.

For each initially bound route and provided action, the lowest priority number wins, then the lowest slot. Validation checks absolute ties and each window separately. It rejects a window offset when every possible window start produces a tie for first place there. For example, absolute providers covering [5, 20) and [20, infinity) at the same rank as a window provider cover every possible tick at offset 5. A one-tick gap at 20 or a unique stronger winner there allows a window starting at tick 15 to advance that offset. The host supplies actual window starts and durations. Check for `AmbiguousBinding` when advancing those schedules.

## Devices, ownership and timing

Use one PlayerInput per local player. Assign each paired PlayerInput to its Input Seat and activate its gameplay action map. The feed looks up each referenced action by GUID in that player’s private asset. It leaves map and device management to PlayerInput. With no PlayerInput, the feed creates a private copy and enables the selected actions. Use this mode for a single unfiltered controller, or pass a device to `InputSession.OpenLocal` for explicit pairing. Each session supports up to 16 active local seats with match indices from 0 to 1023. A second local feed for an occupied seat is rejected.

The Input System callbacks, asset import and session bootstrap run in managed Unity code. An ordered queue captures every delivered transition before the next fixed step. A press and release in one rendering frame remain distinct. On focus loss the seat emits cancellation, and on disable it releases the local reservation. Retiring a network seat is a separate `World.Leave` operation. For a device-driven feed you create yourself, call `Focus(false)` when focus is lost and dispose it on leave. Feed construction and disposal belong outside the simulation loop.

Use Value actions for scalar, stick, 3D and rotation inputs. Units 0 quantizes normalized axes to ±32767. Set positive Units for pointer positions, distances and accumulated pointer delta. Pointer Delta subtracts the previous cumulative delta within each Input System update. Assign distinct action indices to simultaneous touch contacts. For arbitrary contacts or custom devices, provide ordered samples with stable action and contact IDs through the same input queue.

The simple Fixed Step bridge submits transitions to the next open tick. For a network session choose External. Call `session.OpenLocal(profile, seat, generation, receiver, player)` and let the receiver timestamp the events using the match clock. Assemble one complete ordered frame through the network tape, then call `InputSimulation.Enqueue` for the exact `InputClock.NextTick` and `InputSimulation.Seal` once, including on empty ticks. External mode processes one sealed frame per system update. Reject late or duplicate submissions at the queue boundary and use correction and replay for late authoritative frames.

## ECS and rollback

The fixed-step `InputSimulationSystem` advances one unmanaged `Inp.World` per simulation entity using Burst. Create it directly through `InputProgram.Create(manager)` or `InputSimulation.Create(manager, limits, queueCapacity, mode)` for headless worlds. In a manually constructed Entities world, schedule the system in the fixed group or update its system handle explicitly. Use `InputSession.Initialize(world)` before enabling an inactive session object to select a custom world.

* Read `InputSignal` after the input system and before the next step. The output buffer resets each update. Use game-owned identifiers for targets and translate results in the host.
* For timeline gates, populate the entity’s `InputWindow` buffer in ascending route then ID order. Each positive ID occurs once per route. Preserve the activation and start while a window remains open and remove closed windows. A timeline consumer can prepare these buffers for the following simulation tick.
* Keep the program stable during a match. Rules, steps, windows and blocks live in ECS buffers. Supply the same buffers during replay. Capture the state in `InputRuntime.State` into aligned memory before each tick, using the same schema version throughout a match. Restore with `InputSimulation.Restore` to synchronize the clock and discard pending ingress and previous outputs. Rebuild active windows from the restored timeline, replay seat changes and submit corrected events. A state copy borrows the simulation’s storage. Reacquire it after each tick.
* If queue capacity is exceeded, Overflow stops advancement. A failed simulation leaves the pending inputs and reports Last Status. Correct the buffers and retry, or call `InputSimulation.DiscardFrame` and re-submit the entire frame. Size history for peak transitions during the retention interval, including synthetic samples.
* Use `InputSimulation.Destroy` for immediate disposal. Direct entity destruction also releases storage through its cleanup component on the next update. Disposing the world handles remaining simulations.

## Validation

Add `com.iafahim.inp` to the host manifest’s `testables` and run the Inp Unity tests in EditMode with Burst compilation enabled. The tests use virtual gamepads, check native execution of the actual fixed-step system, and exercise same-tick edges, failure recovery, routing, seat limits, replay and independent worlds.
