# Drawing a corrected game

Open [Minimal's scene](../Examples/Minimal/View/Main.tscn) in Godot 4.8 .NET.
Both pilots use the same [C# script](../Examples/Minimal/View/PilotView.cs).
Select either pilot to edit **Timeline** and **Smooth Ticks** in the Inspector.
The [host](../Examples/Minimal/View/Main.cs) holds typed references to both nodes.

| What the player sees | Source | Reason |
|---|---|---|
| Mint, controlled with WASD | Predicted | Respond on the next local tick |
| Coral, controlled with the arrows | Verified | Avoid showing a predicted run past the shard when Coral stops |
| Shard and scoreboard | Verified | Keep the reward visible until the winning pickup is final |
| Ring at the pickup point | Confirmed event | Celebrate the winning player once |

Coral's inputs arrive six ticks late. At 64 Hz that is about 94 ms.
Switch Coral to Predicted to see how a correction feels. Smooth Ticks
controls the approach to either target. It cannot remove network delay.
Check the timing of interactions when actors use different timelines.

## One host, one render pass

Minimal drives the session in `_PhysicsProcess` and draws in `_Process`.
The host constructs [ViewFrames](../Packages/Unified/Source/Presentation/ViewFrames.cs)
once per render, even when no new simulation tick arrived.

```csharp
var frames = new ViewFrames(session.Predicted, session.Verified, delta, Game.TickRate);
```

Pass these frames to the views. Finish reading before the host submits inputs,
reconciles, advances or disposes the session. A view can use either frame's
components or game-owned state. [Beacon](../Examples/Beacon/View/Court.cs)
selects a hero from a typed table on the local or remote timeline. Its
[character view](../Examples/Beacon/View/Adventurer.cs) reads movement from
the hero and blends the displayed position.

For actors with shorter lives, check for existence on the selected timeline
before reading. For example, a guard can spawn or vanish during prediction.

```csharp
var frame = frames[Timeline];
ref readonly var state = ref frame.State<GameState>();
var guards = frame.Read(state.Guards);
if (!guards.Contains(handle)) {
    Hide();
    _motion.Reset();
    return;
}
ref readonly var guard = ref guards.Read(handle);
Show();
var target = ToWorld(guard.Position);
float weight = _motion.BlendWeight(frames, handle, SmoothTicks, guard.Teleport);
Position = weight == 1 ? target : Position.Lerp(target, weight);
```

Here `_motion` is a `readonly ViewTrack<Handle<Guard>>` field initialized
with `new()`. Resolve each actor on its own timeline. A predicted spawn
can be absent from the verified frame. Minimal's two pilots exist from
tick zero until the end of the session, so both lookups always succeed.

## Smoothing and resets

Keep the displayed pose on the node. Call `BlendWeight` once per render
per actor. Use the same weight for position and rotation, with `Lerp` and
`Slerp` respectively. A time constant of one tick covers about 63% of a
stationary gap in one tick and 95% in three. Zero applies the target directly.
Avoid a second interpolation pass on the same transform. Drive locomotion
from gameplay movement so a settling pose cannot keep a stopped actor running.

The first pose snaps. A different key also snaps. Include the owner or
spawn identity if replay can reuse the same handle for a different actor.
Increment a teleport counter in simulation state for an instant move.
A changed counter snaps even when a render skipped the teleport tick or
rollback undid the teleport. Keep the counter unchanged during a dash that
should travel over several ticks. Call `Reset()` when pooling a node or
restarting a session that can reuse keys.

The [presentation checks](../Examples/Minimal/Checks/CheckPresentation.cs)
exercise two renders between ticks, timeline changes, teleport reversal
and saving Inspector overrides. The [race check](../Examples/Minimal/Checks/CheckRace.cs)
covers a late stop that changes the winner and restarting after a win.
For effects shown before confirmation, see [event retraction](Frames.md#events).
