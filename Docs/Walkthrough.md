# Who gets the shard?

Two players reach one reward. Your machine thinks Coral got there first.
Then a late input arrives. Which player gets the point? What happens to
the sound that already played?

Start at the repository root with .NET 11. For the visual steps, use
Godot 4.8 .NET. In shell commands, `godot` means its console executable.

## 1. Watch the wrong player win

- [ ] Run this test. It plays two copies of the same four-tick game.

```sh
dotnet run --project Tests/Toy -c Release -- --trace
```

```text
Predicted pickup at tick 2 for P2
Verified through 1, predicted through 4. P1's tick 2 dash arrives.
Retracted pickup at tick 2 for P2
Predicted pickup at tick 2 for P1
Predicted pickup at tick 4 for P1
Confirmed pickup at tick 2 for P1
Confirmed pickup at tick 4 for P1
Replayed 3 ticks. Both frames match the on-time game at tick 4.
```

Draw the race as five squares. P1 starts at 0, P2 at 4. The shards
are at 2 and 4. On tick one P1 stands still and P2 moves left.
On tick two we know P2 reaches 2. P1's input is missing.

[The race](../Tests/Toy/ShardRace.cs) supplies exactly one guess.

```csharp
public static Match<Race, Input> Start() => new(2, Initialize, Update);
```

Repeat the last movement. Dash is `[OneShot]`, so prediction leaves it false. P1 appears to stand still.
Now look at [the two lines in the test](../Tests/Toy/Program.cs) that
deliver the missing dash.

```csharp
live.Submit(2, 0, moves[1]);
live.Reconcile();
```

P1 actually jumped from 0 to 2. Both runners were there. The rule gives
ties to the lower player ID, even though P2 spawned first. The session
restores tick one and runs ticks two through four again. P1 reaches the
second shard on tick four. The test compares the final state **and** the
sequence of confirmed events with the game that knew every input on time.

**Where should the sound play?** A ring can disappear on retraction.
A sound cannot be unheard. Use `Confirmed` for the reward sound. The
gameplay score changes in the simulation so the next tick can use it.

## 2. Change a rule in a Godot game

- [ ] Run `dotnet build Examples/Minimal`. Open the project in Godot and
  race with WASD and the arrows. Press R to restart.

[Minimal](../Examples/Minimal/Simulation/Game.cs) turns the line into an
arena. Positions are integer centimetres. The closest pilot within 60 cm
wins, with the same tie-break. Start by reading the state.

```csharp
internal record struct Player(PlayerRef Owner, Position Position, int Score = 0);

internal struct Race {
    public Table<Player> Players;
    public Position Shard;
    public int RouteIndex;
    public PlayerRef Winner;
}
```

The game allocates a row for each pilot at startup. A row handle
identifies the pilot. Its `PlayerRef` tells us whose input to read.
Keep the distinction when a vacant seat can go to a new player.
Here is the whole award branch after the search.

```csharp
if (closest != default) {
    ref var winner = ref players.Edit(closest);
    frame.Emit(new Pickup(winner.Owner, race.Shard));
    winner.Score++;
    if (winner.Score == Target) {
        race.Winner = winner.Owner;
    } else {
        race.Shard = Route[++race.RouteIndex];
    }
}
```

Both occurrences of `ref` matter. Without them a local variable can
hold a copy and the point can vanish when the method returns.

- [ ] In a [copy of the game](Authoring.md#start-a-new-game), change
  `public const int Target = 5;` to `public const int Target = 3;`.
  Rebuild and run the headless check from the copy's root.

```sh
dotnet build -warnaserror
godot --headless --audio-driver Dummy --path . -- --check
```

The HUD should now ask for three shards. The [check](../Examples/Minimal/Checks/CheckRace.cs)
drives each pilot to victory, checks the final score, tries to move after
the finish and starts a fresh game. The route has nine entries. Extending
the goal above five also needs a longer route for close races.

## 3. Decide what a player gets to see

- [ ] In Minimal hold Left, then release abruptly. In the Inspector
  change Coral's **Timeline** from Verified to Predicted. Try it again.
  Set **Smooth Ticks** to zero, then back to one.

The [scene host](../Examples/Minimal/View/Main.cs) samples controls at
64 Hz. It deliberately withholds Coral's input for six ticks, about 94 ms.

```csharp
_game = Game.Start().Local(Game.TickRate, Sample, Delay, delayedSlot: 1, finished: race => race.Winner != default);
_game.Events<Pickup>().Confirmed += notice => Celebrate(notice.Value);
```

The [pilot node](../Examples/Minimal/View/PilotView.cs) reads one frame
during rendering. Its position comes straight from the game's C# type.

```csharp
var frame = frames[Timeline];
var players = frame.Read(frame.State<Race>().Players);
ref readonly var player = ref players.Read(id);
var target = Arena.World(player.Position);
float weight = _motion.BlendWeight(frames, (id, player.Owner, Timeline), SmoothTicks);
Position = weight == 1 ? target : Position.Lerp(target, weight);
```

Prediction can overshoot a stop. Verification waits for the real stop.
Exponential smoothing eases either change and adds some lag. The HUD
and crystal always use verified state. The scripted test stops Coral at
80 cm, just outside the pickup radius. On tick 42 it checks that the
crystal is still there and no celebration has started.

## 4. Make it a network game

- [ ] Build `dotnet build Examples/Beacon`. Launch twice. Press **F2**
  and choose **Host** in one game and **Join** in the other. Keep
  127.0.0.1 on one machine. Use **Watch** in a third instance.
  Walk with WASD, dash with Space and pulse with E. Try **F1** in Debug.

Follow a single Space press. The [scene](../Examples/Beacon/View/Main.cs)
holds it until the host accepts an input. [The binding](../Examples/Beacon/View/Launch.cs)
then clears it. [The controls](../Examples/Beacon/Simulation/Controls.cs)
mark the press as one-shot, so local and remote play predict it released.

```csharp
[GameInput]
public readonly partial record struct Controls(
    [InputRange(-1, 1)] sbyte X,
    [InputRange(-1, 1)] sbyte Z,
    [OneShot] Buttons Pressed = Buttons.None
);
```

Movement can continue through missing input. The press starts an
eight-tick dash in game state. Repeating the press would create extra
actions. An unreliable connection can resend the original encoded input
for its original tick.

- [ ] Try a disconnect without coordinating three windows. In PowerShell
  7.2+, set `$godot` to the Godot .NET console path. From the repository
  root run the following after building Beacon.

```powershell
dotnet build Examples/Beacon/Server -c Release
./Tests/Room.ps1 -Godot $godot -Udp
```

A dedicated referee runs a four-second battle. The second player
disconnects after predicting tick 128. Look in the printed directory.
In `server.txt` the count falls from two players to one and returns to
two. The five digests at tick 256 must agree, including the spectator and
a fresh replay reader. Omit `-Udp` to use TCP. To see the recording in
Godot, set `$run` to that printed directory.

```powershell
& $godot --path Examples/Beacon -- --rules "$run/rules.json" --replay "$run/match.uni"
```

Let it finish. Press Left to rewind one second and pause. Press
period to step, P to resume or R to restart. The jump rebuilds state
without firing old effects. Stepping forward plays new effects again.

The room waits for the missing player. This protects commands and can
pause both games. [Networking](Networking.md) explains how to let a
changing roster continue, how recovery works and why direct rooms are
for trusted peers.

## 5. Try games with different costs

- [ ] **Deckbuilder**. Choose cards with A/S/D and J/K/L. Both players
  spend from one pool. Delay P2 and resolve with Enter. Compare the
  preview with the final hand. Save with F5, play another round, load
  with F9 and repeat. The [save](../Examples/Deckbuilder/View/Bookmark.cs)
  restores a verified encounter, including the draw order.
- [ ] **Horde**. Switch from Swarm to Chase with Tab. Watch the same
  population navigate a maze. This is a case for shared navigation
  data and a table of drones. A body per drone would put the physics
  solver on every replayed tick.
- [ ] **Playground**. Follow the [build instructions](Physics.md) first.
  Press 3. Move right, jump with Space to the shuttle, jump again to the
  ledge and push through the door. Press L to delay jump input, P to pause
  and period to step. Compare the grounded indicator and finish count.

In [the course](../Examples/Playground/Simulation/Course.cs) each runner
has its own motor state. Apply controls to **every** runner before
stepping the shared world once.

```csharp
foreach (var player in frame.Query().With<Runner>()) {
    ref var runner = ref frame.Edit<Runner>(player);
    var input = game.Input(runner.Player);
    Motor.Move(physics, ref runner.Motion, new Fix2(input.X, input.Z), input.Launch, StepTime);
}

physics.Step(StepTime);
```

A finish trigger sets a flag on the runner before emitting the hit.
Returning through the trigger cannot score another finish. Rewinding
a jump restores the character, moving platform, door joint and contacts
together. Physics uses a native floating-point solver. Verify the same
input trace across actual builds and machines before adding a target.

## What to check when a game disagrees

1. Compare the **same verified tick** with matching game and rules
   versions. Different predicted positions can be correct.
2. If the confirmed scores agree but the effect plays twice, trace
   emitted, retracted and confirmed events. Check for duplicate listeners
   after a restart.
3. If verified state differs, inspect `LastMismatch` and replay the
   recording. Compare frames with `Difference` to find the first affected
   field. Check [arithmetic](Arithmetic.md), random streams and any mutable
   data stored outside the frame.
   Debug hosts verify every tick. In a test, set `match.Session.VerifyRollback = true;` before playing.
   Every tick runs twice, including corrections. The second pass restores
   the previous checkpoint and repeats the same inputs. A difference in
   state or ordered events fails the tick before any view receives it.
   This catches an enemy spawn counter left outside the frame. It cannot
   detect a rule that consistently rounds differently on another machine.
4. If the game agrees but hitches, measure the whole correction, including
   checkpoint writes. Measure the state digest separately. Use the actual
   release build for the final timing.
