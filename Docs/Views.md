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
private GameHost<Race, Controls, Pickup> _game = null!;

public override void _Ready() {
    _game = Game.Start().Local(Game.TickRate, Sample, delayTicks: 6, delayedSlot: 1, finished: race => race.Winner != default);
    _game.Confirmed += notice => Celebrate(notice.Value);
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
_game.Emitted += _court.Emit;
_game.Retracted += _court.Retract;
_game.Confirmed += _ => _effects++;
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

Nodes keep their binding while the same handle exists. When a row
disappears, `Released` runs before the node is hidden and processing
is disabled. Stop any independent tweens there. The next spawn can
reuse that node. Initialize its pose and visual state when `spawned`
is true. Call `Reset()` after changing matches or receiving a replacement
world. For a large crowd sharing one mesh, use a
[MultiMesh](../Examples/Horde/View/Display.cs) instead.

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
[Beacon's checks](../Examples/Beacon/Checks/Check.cs) exercise node reuse,
a stalled button press and resuming a saved match. See also
[event retraction](Frames.md#events).

## Inspecting a correction

Press F1 in a Debug build of Beacon, Playground or Horde to open the
[diagnostics panel](../Packages/Unified.Godot/Source/Diagnostics.cs).
Expand **Heroes** in Beacon, then the first row and **Position**. The
[tree](../Packages/Unified.Godot/Source/StateInspector.cs) compares stored
fields on the predicted and verified frames. Gold values differ. A dash
means absent. During a correction, a wisp may exist on just one timeline.
The slot, generation and table ID distinguish a replacement from the
original wisp. Compare digests only at matching verified ticks.

Expand **Inputs** to see the last verified controls by slot. After a seek
or a replacement world the next verified tick supplies fresh controls.
The panel keeps six recent event deliveries and the most recent input
row even while hidden. Inspection and hashing run only while visible,
at most eight times a second during play. The tree shows up to 64 rows
per expanded table, the length of inline arrays and the stored fields
of ordinary structs. It reads fields without running gameplay getters.
For components and solver state, use a game-specific summary.

In your own game, attach the panel once after the scene has entered the tree.

```csharp
#if DEBUG
_game.AttachDiagnostics(this, state => $"Integrity {state.Integrity}");
#endif
```

## Capture and review a bug

Run [Beacon](../Examples/Beacon) in Debug and start solo. Press **F3**
when something looks wrong, even after losing. The game keeps running.
A new folder under `user://Reports` contains the exact `rules.json` and
the verified inputs and digests in `match.uni`. The console prints the
folder path. Nothing is uploaded. You can save again later.

Press **F4** to leave solo and replay the latest capture from up to
three seconds before the saved tick. Playback pauses there for inspection.
**P** toggles pause and **.** advances a paused game one tick in solo or
replay. During replay, **,** steps back one tick, **Left** goes back one
second and **R** restarts playback. Backward jumps replay from tick zero
and skip old event callbacks. Press **F2** and choose **Start solo** to
return to a new match.

Give a reviewer both files. From the repository root in PowerShell,
set `$report` to the absolute folder path and use either command.

```powershell
godot --path Examples/Beacon -- --replay "$report/match.uni" --rules "$report/rules.json"
dotnet run --project Examples/Beacon/Server -c Release -- replay "$report/match.uni" --rules "$report/rules.json"
```

The [capture](../Examples/Beacon/View/Reports.cs) records the verified
simulation. It excludes speculative frames, packet timing and camera
motion. Use F1 during live play to investigate those corrections.
Beacon limits each match to 36,000 ticks, so the complete solo recording
fits in 1 MiB. For longer sessions use a file. Beacon accepts
`--record <new-file>` for solo and [listen games](Networking.md).

In a local game with a protocol, start recording before the first tick.
The caller owns both streams. Dispose the recording before closing its
stream to write the end marker and detach from the match.

```csharp
using var history = new MemoryStream();
using var recording = game.RecordLocal(history, protocol);
// Drive the game with game.Tick(). Between ticks, save a playable copy.
using var report = File.Open(path, FileMode.CreateNew, FileAccess.Write);
recording.CopyTo(report);
```

`CopyTo` requires readable, seekable history and leaves the original
recording live. Use `RecordRoom` on a listening host to get the referee's
timeline. A recording starts at tick zero and checks each digest during
[playback](Networking.md).

## Resume a saved game

To save a table game at its last verified tick, call
`_game.Save(stream, protocol)`. Load with
`Snapshot.Load(stream, match.Session, protocol)` into a fresh matching
game before calling `match.Local(...)`. The caller owns the stream.
Pending inputs and unconfirmed effects stay behind. For a world with
solver state, use an [input recording](Networking.md) instead.
