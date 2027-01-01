# Timeline input windows

For Timeline windows, install [inp](../Packages/com.iafahim.inp/package.json) and `com.tl.unity` version `0.4.0-preview.1` from disk before installing [the adapter](../Packages/com.iafahim.inp.tl/package.json). In Studio, use these entries in the `dependencies` object of `Packages/manifest.json`. The standalone input core works independently of Timeline.

```json
{
  "com.iafahim.inp": "file:../libs/inp/Packages/com.iafahim.inp",
  "com.tl.unity": "file:../libs/tl/unity/com.tl.unity",
  "com.iafahim.inp.tl": "file:../libs/inp/Packages/com.iafahim.inp.tl"
}
```

In any other project, add all three from Git. Unity doesn't fetch a Git package's own dependencies from Git, so leaving one out stops the install.

```json
{
  "com.iafahim.inp": "https://github.com/IAFahim/inp.git?path=/Packages/com.iafahim.inp",
  "com.tl.unity": "https://github.com/IAFahim/tl.git?path=/unity/com.tl.unity",
  "com.iafahim.inp.tl": "https://github.com/IAFahim/inp.git?path=/Packages/com.iafahim.inp.tl"
}
```

## Play on a GameObject

1. Create an **inp/Input program** asset with one bound route. Set both generations to 1. Add one check with ID 5, slot 0, route 0, Window 17, Lookback 0, Each Match and a Press step for action 0.
2. Add **inp/Input Window Actor** to the listener. Assign the program and set **Check Id** to 5. Wire **On Match** to an inactive finisher object's **GameObject.SetActive** with the checkbox on.
3. Add **Tl Director** to the player, assign a Timeline to its Playable Director and add an **Input/Window** track. Drag the listener GameObject into the track header. Add a clip, set **Window** to 17 and leave time on either side to test the gaps. Use separate tracks for simultaneous windows. Give each independent listener its own actor.
4. Connect a UI button's **On Click** to **InputWindowActor.Press**. In Play Mode, click before the clip, then inside it. The second click activates the finisher. Press queues a down and up for action zero. For held buttons or other actions, call `Enqueue(Sample)` and check its return value. Subscribe to `Emitted` for the full `Signal`, including target, tick and check ID.

The actor uses the same Input Program and `Inp.World.Advance` as the other hosts. Each actor owns its own history. This mode uses the Director's tick rate and needs no Input Session, entity creation, baking or ECS simulation. The current input package still installs Entities. The receiver lives in `Inp.Timeline.Director`.

A clip covering ticks 2 through 5 opens the check for ticks 3 through 6. Distinct IDs on concurrent tracks open together. The director evaluates all crossed ticks, including gaps. A forward jump consumes queued changes on its first new tick. Repeating a tick keeps the queue pending. A backward seek clears live input and recognition history, reconstructs gates through the destination and suppresses effects during that replay. On a loop, submit fresh input for the next pass. Disabling the actor clears its pending input and windows. After replacing a listener, assign the new GameObject to the track and rebuild the Playable Director graph.

Set **Queue Capacity** to cover both the peak number of input changes per tick and the number of simultaneous unique windows. A button click takes two changes. An invalid clip ID, window overflow or failed core step stops delivery. Check `LastStatus`, correct the cause and restart playback. The [Director tests](../Packages/com.iafahim.inp.tl/Inp.Timeline.Director.Tests/InputWindowActorTests.cs) exercise these bindings with a manual Playable Director.

## Author a buffered attack with Entities

1. In the input program bind a route to the actor. Add a check with that route, a distinct slot, window 17, lookback 4, one Press step, Once, consume 1 and a Play outcome for the chosen finisher.
2. Place an **Input/Window** clip on the actor's tl Timeline over the eligible frames and set its Window to 17. Use the game's normal tl baking and playback setup.
3. At setup call `Inp.Timeline.TimelineBinding.Bind(manager, playbackEntity, sessionEntity, routeIndex)`. Check the return value. The playback entity owns the visit stream. A binding associates that stream with one input session and route. Use separate playback entities for independent listeners.
4. Consume the resulting `InputSignal` in the game host. A press up to four ticks before the check can be accepted. To forbid early presses, use lookback zero or restrict capture to an appropriate window. To discard earlier attacks, give a Clear block the same window, start zero and the attack's action ID.

One clip can gate several checks and control blocks. For a cutscene, give Takeover and Provide the same window ID. Set Takeover's action to −1 and supply the desired controls with one Provide per logical action. A relative interval `[2,5)` runs on simulation offsets 2, 3 and 4 from the opening. A game can also populate the [core window table](runtime.md) directly for a custom clock.

## Scheduling

The fixed-step input system runs first. The tl group then evaluates playback. `TimelineWindowSystem` runs after that group, consumes `TimelineEvent<WindowVisit>` and builds the gate table for the **following input tick**. A clip crossed while processing tick 20 first enables an input check at tick 21. The previous tick's press is available with lookback one. This avoids a cycle where a newly requested timeline could reinterpret the input that started it.

Only forward active visits count. Reverse, synthetic and interrupted frames are ignored. Repeated visits to a route and window within one step produce one gate. Continued visits preserve the start and activation. A fresh clip entry restarts the activation. Distinct windows sort by route and ID. An input step with no forward visit closes that gate. This is a crossing-based policy. A paused or very slow timeline can have fixed steps with no crossings. For a sustained gate during pauses, supply the active windows from the game clock instead. Give unrelated overlapping clips distinct IDs.

Keep tl advancement synchronized with accepted input ticks, especially with the external clock. The host must pause the corresponding playback when an input step stalls. Size the session's window buffers for peak simultaneous gates. A capacity failure sets `InputClock.Overflow`. Restore a consistent earlier state and rebuild the complete gate table before continuing.

For rollback, include tl playback, bindings, pending visits, current and previous window tables and `WindowClock` at the same boundary as the input snapshot, or reconstruct them from a common earlier state. `InputSimulation.Restore` only restores the input side. Avoid writing the same session's windows from two different systems.

## Verification scope

The [EditMode tests](../Packages/com.iafahim.inp.tl/Inp.Timeline.Tests/TimelineIntegrationTests.cs) execute the track on real tl frame values, send its event records through ECS, consume an earlier input on one of two routes and exercise closure, restarts, capacity and ordering. They also check reverse, interruption and synthetic suppression. A baked game's PlayMode scene and asset-specific Timeline timing still need to be exercised by the host.
