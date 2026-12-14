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

Use [Unified.Godot](Authoring.md#developing-a-game-alongside-unified) in
the Godot project. Keep the match constructor in gameplay code so the
same game still runs without a scene tree.

```csharp
private GameHost<Race, Controls> _game = null!;

public override void _Ready() {
    _game = Game.Start().Local(Game.TickRate, Sample, delayTicks: 6, delayedSlot: 1, finished: race => race.Winner != default);
    _game.Events<Pickup>().Confirmed += notice => Celebrate(notice.Value);
}

public override void _PhysicsProcess(double delta) => _game.Tick();

public override void _Process(double delta) {
    var frames = _game.Frames(delta);
    var players = frames.Verified.Read(_game.Verified.Players);
    foreach (var id in players) {
        ref readonly var player = ref players.Read(id);
        int slot = frames.Verified.SlotOf(player.Owner);
        _pilots[slot].Present(frames, id);
        _hud.Score(slot, player.Score);
    }
}

public override void _ExitTree() => _game?.Dispose();
```

Set **Physics Ticks per Second** to the game's tick rate. The
[host](../Packages/Unified.Godot/Source/GameHost.cs) takes ownership of
the match and checks the clock at startup. Dispose the old host before
restarting. Only the host advances its session. Finish reading
[ViewFrames](../Packages/Unified/Source/Presentation/ViewFrames.cs) and
table rows before the next tick, correction, drain or disposal. Render
even between ticks so motion can settle.

## Collecting controls

`Sample(int tick, PlayerRef player)` returns one player's controls. Local
play polls each occupied slot. Online play polls the assigned player.
Watching and replay need no controls. Store one-shot actions until
`Accepted` fires. A full prediction window can leave an accepted input
waiting in the client's buffer. `PendingInputs` counts those controls.
When the buffer fills, the host stops polling. The client can retain and
resend an accepted tick after a lost connection. Clearing a button in
the sampling callback risks losing it.

```csharp
_game = Battle.Start(rules).Join(protocol, Sample, address, port, finished: state => state.FinishedAt > 0);
_game.Accepted += () => _pressed = Buttons.None;
_game.Resynchronized += _court.Reset;
_game.Events<Effect>().Emitted += _court.Emit;
_game.Events<Effect>().Retracted += _court.Retract;
_game.Events<Effect>().Confirmed += _ => _effects++;
```

[Beacon](../Examples/Beacon/View/Launch.cs) also selects `Local`, `Listen`,
`Watch` or `Replay`. Keep ticking to receive corrections. The finish
predicate must use only its state argument. A listening host runs it on
both the referee and player timelines. Finishing restores the last verified
pose and cancels speculative effects from later ticks. Respond to
`Disconnected` by showing `DisconnectReason` and offering a retry that
calls `Reconnect()`. A fresh
snapshot can replace the whole world. On `Resynchronized`, clear
speculative effects and reset actor bindings. On an ordinary correction
only the changed events are revoked. Beacon keys a pulse ring by tick
and event index. Retraction removes it immediately. Otherwise the effect
ages with the simulation so it pauses and rewinds with playback.
Minimal waits until confirmation before making a ring.

Local play can delay one slot by up to the prediction window. To test
a fixed duration, stop predicting at the time limit and call `Drain()`
to reconcile one queued input per step. [Horde](../Examples/Horde/View/Main.cs)
does this at the end of its run. [Playground](../Examples/Playground/View/Main.cs)
delays only launch presses and uses `Flush()` to deliver the whole queue
in one correction when the developer toggles delay off.

## Following actors

[Beacon](../Examples/Beacon/View/Court.cs) selects a hero from a typed
table on the local or remote timeline. Its
[character view](../Examples/Beacon/View/Adventurer.cs) reads movement
from the hero and blends the displayed position.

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

For a whole table use [TableViews](../Packages/Unified.Godot/Source/TableViews.cs).
The scene owns the nodes. A factory returns a new, unparented `Node3D` or
`CanvasItem`. A draw callback receives the node, handle, read-only row and
a flag indicating a new binding.

```csharp
_wisps = new TableViews<Wisp, MeshInstance3D>(root, () => wisp.Instantiate<MeshInstance3D>(), ShowWisp);

// In the render pass
_wisps.Present(views.Predicted.Read(state.Wisps));
```

A wrong prediction can spawn a boss that a correction then removes, or
remove one that a correction restores. For rows that must never flash in
and out, pass the verified rows as well. A new row then waits for
confirmation, and a removed row keeps its node at its last drawn state
until the removal is confirmed. Play a death effect from a confirmed
event rather than from the node's release. For a row whose removal plays a
predicted effect, such as an exploding barrel, pass `holdRemovals: false`
so the barrel and its blast go together while new rows still wait.

```csharp
_bosses.Present(views.Predicted.Read(state.Bosses), views.Verified.Read(state.Bosses));
```

Entities work the same way with
[EntityViews](../Packages/Unified.Godot/Source/EntityViews.cs), one node per
entity with a component:

```csharp
_foes = new EntityViews<Foe, Node3D>(root, () => foe.Instantiate<Node3D>(), ShowFoe);

// In the render pass, cautious like the bosses above
_foes.Present(views.Predicted, views.Verified);
```

Nodes keep their binding while the same handle exists. When a row
disappears, `Released` runs before the node is hidden and processing
is disabled. Stop any independent tweens there. The next spawn can
reuse that node. Initialize its pose and visual state when `spawned`
is true. Call `Reset()` after changing matches or receiving a replacement
world. For a large crowd sharing one mesh, use a
[MultiMesh](../Examples/Horde/View/Display.cs) instead.

A MultiMesh has no nodes to hold, so refill it each render from
[CrowdRows](../Packages/Unified.Godot/Source/CrowdRows.cs). By default it
follows the cautious policy above. Rules choose which rows wait for a
confirmed spawn and which keep a confirmed row until the removal is
confirmed. A held row is read from the verified frame. Survivor's gems
appear once the kill that dropped them is confirmed and go as soon as
they are collected:

```csharp
var gems = new CrowdRows<Gem>(
    views.Predicted.Read(state.Gems),
    views.Verified.Read(confirmed.Gems),
    confirmRemoval: CrowdRows<Gem>.Never
);
foreach (var id in gems) {
    ref readonly var gem = ref gems.Read(id);
}
```

A splitter that spawns at once but stays until its death is confirmed,
and whose mites wait for the split, takes two rules:
`confirmSpawn: (in Enemy e) => e.Kind == EnemyKind.Mite` and
`confirmRemoval: (in Enemy e) => e.Kind == EnemyKind.Splitter`.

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
rollback undid the teleport. A physics body counts its own:
`BodyState.Warp` is the tick the body was last placed by `Add` or
`SetPose`, so pass the mirrored pose's `Warp` as the teleport. A body
removed and added again snaps too. Move a body that should travel with
velocity rather than `SetPose`, which snaps the view every time. Keep the counter unchanged during a dash that
should travel over several ticks. Call `Reset()` when pooling a node or
restarting a session that can reuse keys.

The [presentation checks](../Examples/Minimal/Checks/CheckPresentation.cs)
exercise two renders between ticks, timeline changes, teleport reversal
and saving Inspector overrides. The [race check](../Examples/Minimal/Checks/CheckRace.cs)
covers a late stop that changes the winner and restarting after a win.
[Beacon's checks](../Examples/Beacon/Checks/Check.cs) exercise node reuse,
a stalled button press and resuming a saved match. See also
[event retraction](Frames.md#events).

## Inspecting a correction

Press F1 in a Debug build of Beacon, Playground or Horde to open the
[diagnostics panel](../Packages/Unified.Godot/Source/Diagnostics.cs).
Compare the predicted and verified ticks, recent events and correction
sizes. Compare digests only at matching verified ticks. In your own game,
attach the panel once after the scene has entered the tree.

```csharp
#if DEBUG
_game.AttachDiagnostics(this, state => $"Integrity {state.Integrity}");
#endif
```

To save a game at its last verified tick, including entities and physics,
call `_game.Save(stream, protocol)`. Load with
`Snapshot.Load(stream, match.Session, protocol)` into a fresh matching
game before calling `match.Local(...)`. The caller owns the stream.
Pending inputs and unconfirmed effects stay behind. A damaged file fails
to load and leaves the fresh game untouched.
