# Gameplay

Start with the change a player can see. In [Shard Race](../Tests/Toy/ShardRace.cs),
two runners can reach a shard together. The lower player ID wins, even if
the other runner spawned first. A late dash can change the winner.

## Write the rule

Declare one [state](State.md) struct, an input and the events
presentation reacts to. Use fields for individual values, inline arrays
for small fixed sets and tables for objects with their own lifetimes.
A shard can disappear, so an event names it with a typed handle.
Mark the input `[GameInput]` so Unified generates its network format.

```csharp
internal struct Race {
    public Table<Runner> Runners;
    public Table<Shard> Shards;
}

internal record struct Runner(PlayerRef Player, int X, int Points = 0);
internal readonly record struct Shard(int X);
[GameInput]
internal readonly partial record struct Input([InputRange(-1, 1)] int Move, [OneShot] bool Dash = false);
internal readonly record struct Collected(Handle<Shard> Shard, PlayerRef Winner);
```

Create a `Match<Race, Input>`. Its two methods receive a
`GameFrame<Race, Input>`. Use a file-level C# alias to shorten
that name. Initialization reserves the tables and spawns the runners
and shards. Each update moves **all** runners before awarding a pickup.

```csharp
var runners = frame.Edit(frame.State.Runners);
foreach (var id in runners) {
    ref var runner = ref runners.Edit(id);
    var input = frame.Input(runner.Player);
    int distance = input.Dash ? DashDistance : WalkDistance;
    runner.X += Math.Sign(input.Move) * distance;
}
```

In the pickup loop, find the winning runner first. Then increment their
score, remove the shard and emit the effect together. A second pickup
attempt in this tick sees the removal immediately. Keep calls in the
order the rules require. Pass the frame to a helper when the rule grows.

## Let players come and go

A player can join or leave on any tick. `game.Joined` lists members who
took a slot this tick, `game.Left` those who left, and `game.Players`
those present. On tick 1 everyone in the starting roster joins, so one
loop places both the first players and anyone who drops in later.

Keep what a player earned in `Members<T>`. It holds one value per member
and keeps it while they are away, so a returning player gets their level
back while a new one starts fresh.

```csharp
var survivors = game.Edit(arena.Survivors);
foreach (var player in game.Left) {
    Despawn(game, survivors.Edit(player).Body);
}
foreach (var player in game.Joined) {
    ref var survivor = ref survivors.GetOrAdd(player, Survivor.Fresh, out bool added);
    survivor.Body = Spawn(game, player);
}
```

Handle `Left` before `Joined`: a newcomer can take the seat of someone
leaving on the same tick. Create the table in the initializer with
`game.CreateMembers<Survivor>(capacity)`. When it is full, the member who
left longest ago is forgotten. `added` tells a newcomer from a returning
player. Local couch play adds and removes players through the
[host](Views.md). See the [presence checks](../Tests/Toy/PresenceChecks.cs).

## Choose before joining

A player picks a role or a color in a menu before they join. Put the
choice in the input and give it as the player's entry: `LocalClient.Entry`
online, or `game.AddPlayer(entry)` for couch play. On the tick a member
joins, their input is the entry, even while they are still loading or
dropped before that tick, so read it in the `Joined` loop and store it.
Entries need a match with a changing roster. A fixed roster has no join
tick, and a client refuses to connect with an entry set.

```csharp
foreach (var player in game.Joined) {
    ref var survivor = ref survivors.GetOrAdd(player, Survivor.Fresh, out bool added);
    if (added) {
        survivor.Role = game.Input(player).Role;
    }
}
```

A choice for the whole session, such as difficulty or the map, is an
argument to the initializer stored in state. Joiners receive it with the
rest of the state, even when they started from other choices. Read it only
from state: a guest's update function is their own, so tuning captured
there from the menu would run the guest's rules on the host's state.

## Choose a prediction

A missing input repeats the last one, except members marked `[OneShot]`,
which are cleared. Movement continues and a dash is not pressed twice.
Pass `predict:` to the match for anything else; a turn-based game can
predict `default` for every missing command. Read by `PlayerRef` when a
character belongs to a member. For fixed roles such as two hands at a
table, `frame.Input(0)` reads the first input slot directly.

## Measure time

Keep a `Clock` in state when the game can pause, and advance it once at
the top of the update. A `Countdown` measures a cooldown, respawn delay
or buff on that clock, so it waits out a pause.

```csharp
ref var arena = ref game.State;
arena.Clock.Paused = arena.PausedBy != default;
arena.Clock.Advance();
if (input.Dash && !hero.Dash.Running(arena.Clock.Now)) {
    hero.Dash.Start(arena.Clock.Now, DashTicks);
}
```

A game that never pauses can pass `game.Tick` as now. `clock.Every(period)`
is true on one tick of every period, for spawn waves and periodic checks.

[Deckbuilder](../Examples/Deckbuilder/Simulation/Encounter.cs) needs no
object tables. A command names a round and a hand slot. Each player
chooses one card or passes. A missing command predicts a pass. The
encounter rejects stale plays, checks shared focus in turn order and
draws only after spending it. To preview, resolve a copy of the verified
encounter, including both inline decks.

## Send several commands in order

Use a button flag when repeated presses in one tick have the same effect
as a single press. If two purchases must both count, a
[`CommandBatch<T>`](../Packages/Unified/Source/State/CommandBatch.cs)
carries up to four requests in order, including duplicates. A command
is a `[GameInput]` struct of 1–63 encoded bytes. The batch is itself a
valid input, and a game with held controls includes it as a field.
Prediction never repeats a batch. A batch the room played too late is
not lost: its commands go ahead of the player's next ones. For several kinds of command, give the
command a kind enum and read the fields that kind uses.

Append with `Add` when the game guarantees space. Otherwise use `TryAdd`.
A false result leaves the batch unchanged. Keep excess requests for the
next tick in a host queue or explicitly refuse the action. Remove only
the accepted requests when the host raises `Accepted`. A full prediction
window can stall even a connected client.

The [two-client shop](../Tests/Toy/CommandChecks.cs) packs held movement
and card choices into one input. Each player spends in recorded order.
Slot zero spends first. The second player predicts a purchase, then loses
it when the first player's four plays arrive. A fifth request survives
a stalled tick and succeeds on the next one.

## Test against the network

[`Scenario`](../Packages/Unified/Source/Testing/Scenario.cs) drives a match
with a scripted bot and checks what a game needs before it goes online.

```csharp
var arena = new Scenario<Arena, Controls>(Arena.Start, Arena.Protocol, Bot.Play) { Ticks = 600 };
arena.Rollback();         // inputs up to a window late, rollback verified every tick
arena.Online(players: 3); // a referee and three clients on a lossy simulated network
arena.Churn(players: 3);  // one drops out and returns, a newcomer takes a free seat
arena.LateJoin(players: 3, at: 300);
arena.Replay("Checks/arena.replay"); // record with UNIFIED_BLESS=1 and commit the file
```

Each throws a `ScenarioException` naming the first tick where peers
disagree, and returns a report with replays, replaced inputs and the
longest stall. A missing recording fails rather than recording itself.
Online runs take real time at the tick rate.

Set `Entry` to give each player a role by the order they join, and
`NetworkFor` to put one of them on bad Wi-Fi. `Finally` receives the
referee's match after each run, to check what the game is about. Local
runs of a match that starts empty seat `Players` bots.

```csharp
var arena = new Scenario<Arena, Controls>(Arena.Start, Arena.Protocol, Bot.Play) {
    Entry = index => new Controls { Role = (Role)(index % 3) },
    NetworkFor = index => index == 2 ? NetworkConditions.Poor : NetworkConditions.Perfect,
    Finally = (name, referee) => Check(referee.Verified.Wave > 1),
};
```

See the [scenario checks](../Tests/Toy/ScenarioChecks.cs).

## Test a late input

Run `dotnet run --project Tests/Toy -c Release`. The [pickup test](../Tests/Toy/Program.cs)
runs the same inputs twice. One run withholds a dash until the wrong
player has collected the shard. After correction it checks the actual
winner, the retraction, the ordered rewards and the state digest against
uninterrupted play. Test the expected outcome separately because both
runs can agree on the same mistake.

Debug builds, including the editor and headless checks, run every tick
twice from its saved state and compare the results, so a rule that reads
something outside the frame fails on the tick it diverges.

Use [confirmed events](Frames.md#events) for rewards that play once.
For immediate feedback, handle removal of a predicted effect as well.
Keep audio, animations and UI outside the update so a replay can run
headlessly.

## Give a crowd a destination

Press Tab in [Horde](../Examples/Horde/Simulation/Swarm.cs) to switch from
open lanes to a chase. Edit `MazeRows` in [Swarm.tres](../Examples/Horde/View/Swarm.tres).
Each string is one row of 50-pixel cells. The [level](../Examples/Horde/Simulation/Maze.cs)
requires one P at least a pulse radius from the edge and one C.
It checks that every floor cell can reach C and
uses the same walls for drawing and movement. A volley can cross a wall.

For a grid game, build a `WalkGrid` from equal-length rows. The origin
is top left. Only `#` blocks movement. Other characters can name spawn
points or objectives. Include `grid.ContentHash` in the game's rules
fingerprint when exchanging recordings or playing over the network.

```csharp
var grid = new WalkGrid("P#C", "...");
var routes = new GridRoutes(grid);
routes.SetGoal(grid.Marker('C'));
GridCell next = routes.Next(grid.Marker('P')); // Down to (0, 1).
```

Give each match its own `GridRoutes` and set the goal from the current
state every update, including replays. A changed destination rebuilds
a four-way breadth-first search in preallocated storage. Every drone
can then look up its next step. Equal paths use first discovery from
the goal, visiting up, left, right and down in order. `Distance` returns
-1 when the destination is unreachable and 0 on arrival. In either
case `Next` returns the starting cell.

This handles static tiles. The game controls speed, body clearance and
collisions between walkers. Test corners, disconnected cells and changed
destinations with [RouteChecks](../Tests/Toy/RouteChecks.cs). Horde's
headless check compares every verified tick under delayed steering and
checks that the crowd stays on the floor.

## Walk on ramps and stacked floors

Use [`WalkMesh`](../Packages/Unified/Source/State/WalkMesh.cs) for a
static 3D floor. Pass fixed-point vertices and a flat list of triangle
indices. Neighboring faces must share both vertex IDs on a common edge.
Either winding works. Keep coordinates within ±32,767 units. A vertical
triangle has no floor area and fails at construction. Distribute the same
baked data to every peer and include the level hash in the rules ID.

Use `TryLocate(point, maxHeight, out location)` at spawn to find the
nearest floor above or below the point. Ties go to the lower triangle
index. To accept a player just outside a boundary, `TryNearest` finds
each candidate floor's closest point in XZ and compares those projections
in 3D within the given radius. Check the return value before spawning.
Successful projections pass a zero-height-tolerance floor lookup. Avoid
sub-resolution slivers. If a rounded edge has no nearby representable
floor point, projection falls back to a vertex and a route can stall.

Store a `MeshLocation` per walker in gameplay state. Create one
[`MeshRoutes`](../Packages/Unified/Source/State/MeshRoutes.cs) per
simultaneous target outside the state. Update it from the current target
position each tick, including during replay.

```csharp
routes.SetGoal(frame.State.Destination);
var walkers = frame.Edit(frame.State.Walkers);
foreach (var id in walkers) {
    ref var walker = ref walkers.Edit(id);
    walker.Location = routes.Advance(walker.Location, stride);
}
```

A new goal triangle triggers one reverse Dijkstra search. Costs estimate
travel from center to center via shared edges. A walker heads through
the next edge toward the target when possible, otherwise through its
midpoint. One step can cross several edges. Disconnected walkers stay
put. This is a point walker. Bake clearance for its radius and handle
dynamic obstacles or separation in gameplay. Use strides large enough
to move after fixed-point rounding. See the [stacked floor and rollback
checks](../Tests/Toy/MeshChecks.cs) and [crowd benchmark](../Tests/Benchmarks/Navigation.cs).

## Knockback and nearby walkers

For direct movement use `mesh.Move(location, new Fix2(dx, dz))`. The
offset is in the ground plane. The walker follows connected faces,
gains or loses height on ramps and slides along boundaries. A shove
cannot cross a gap to a disconnected floor. Limit each axis to 65,534
units per step. A step continues past up to two wall turns before
stopping at a corner.

Use a [spatial grid](../Packages/Unified/Source/State/SpatialGrid.cs) to
find neighbors for separation or an area effect. Allocate it once per
match, outside rollback state. Here `walkers` edits a table of
`MeshLocation` and `grid` holds `Handle<MeshLocation>` values.

```csharp
grid.Clear();
foreach (var id in walkers) {
    var p = walkers.Read(id).Position;
    grid.Add(id, new(p.X, p.Z));
}
foreach (var hit in grid.Within(impact, radius)) {
    if (walkers.Contains(hit.Value)) {
        ref var at = ref walkers.Edit(hit.Value);
        at = mesh.Move(at, (hit.Position - impact).Normalized() * push);
    }
}
```

Rebuild from the current frame at the start of each movement pass,
including on replay. Queries see the positions inserted, so moving one
walker leaves its neighbor's starting pose intact. Rebuild again for a
strike that needs final positions. Queries include the circumference
and return every insertion, row by row, in insertion order within each
cell. They ignore height. Filter by floor in a multilevel game.

Start with a cell size near the common query radius. Points outside the
grid share border cells and keep their real coordinates. Adding past
capacity or changing the grid during enumeration throws. See the
[crowd replay example](../Tests/Toy/CrowdChecks.cs).

## Inspect a running game

In a debug build of Horde, press F1 to see both timelines. Lead is the
number of predicted ticks still waiting for inputs. Online, Pending counts
accepted local controls waiting to enter prediction. Last and Peak are
the most recent nonzero replay count and the largest one seen during a
host update or input drain. Compare the verified digest on the same tick
with matching rules. The example's hit count follows prediction.

To add the [panel](../Packages/Unified.Godot/Source/Diagnostics.cs) to a
Godot host, import `Unified.Godot` and attach it once in `_Ready` after
starting the game.

```csharp
#if DEBUG
_game.AttachDiagnostics(this, state => $"Hits {state.Total}");
#endif
```

The panel starts hidden. While open it refreshes up to eight times per
second and keeps the last six events by tick and ordinal. A retracted
effect followed by an emitted effect at the same ordinal shows a revised
prediction. Hiding the panel stops capture and digest work. Disposing
the host removes the panel, so attach a new one on restart.
