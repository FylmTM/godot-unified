# Game-owned state

Start with [Beacon](../Examples/Beacon/Simulation/Battle.cs). A match tracks
heroes, wisps and bolts. The game declares its state in one struct and
reserves three tables during initialization. A bolt keeps a `Handle<Wisp>`.
If its target dies and another wisp takes the slot, the bolt expires.

The [gameplay guide](Gameplay.md) shows when to use a field, an inline
array or a table. Keep each value that changes a future tick in this
state, including timers, random streams and the active level ID. Share
immutable rules and levels between checkpoints.

## Authoring

```csharp
public struct BattleState {
    public Table<Wisp> Wisps;
    public int Defeated;
}

public record struct Wisp(int Health, int Burning);
```

`Match<BattleState, Controls, Effect>` takes an initializer and an update
callback. Both receive a `GameFrame<BattleState, Controls, Effect>`. Reserve
tables once in the initializer, in the same order with the same capacities
on all peers.

```csharp
const int maxWisps = 128;
frame.State.Wisps = frame.CreateTable<Wisp>(maxWisps);
```

In the update, bind the state and resolve the table once for a loop.

```csharp
ref var state = ref frame.State;
var wisps = frame.Edit(state.Wisps);
foreach (var id in wisps) {
    ref var wisp = ref wisps.Edit(id);
    if (wisp.Burning > 0) {
        wisp.Burning--;
        wisp.Health--;
    }
    if (wisp.Health <= 0) {
        wisps.Remove(id);
        state.Defeated++;
    }
}
```

The editor is a borrowed value. Each row is a struct. Dropping `ref` from
both sides of a row assignment edits a copy. Release a row reference before
removing that row, and never keep references across callbacks.

The host drives `match.Session`. Read a single timeline in a view or
in a verified tick callback. Reacquire after driving the session.

```csharp
var view = match.Session.Predicted;
ref readonly var state = ref view.State<BattleState>();
var wisps = view.Read(state.Wisps);
if (wisps.Contains(target)) {
    ref readonly var wisp = ref wisps.Read(target);
    ShowHealth(wisp.Health);
}
```

For scalar fields, `match.Verified.Defeated` reads the last confirmed value.
Copying the state struct copies its table IDs. A preview that changes rows
needs separate storage.

## Lifetime and rollback

- `Add` returns a typed handle and throws when full. Use `TryAdd` and
  handle failure if capacity is part of the rules. `Remove` returns false
  for a missing handle. `Edit` and `Read` throw.
- A loop visits surviving rows in ascending index order. New rows wait
  until the next loop, even if they reuse a slot ahead of the cursor.
  A nested loop sees the changes immediately.
- IDs are local to the same match and layout. Removal invalidates the old
  handle through a table-wide generation counter. Rollback rewinds that
  counter. A different prediction can reuse an identical handle. For a
  command targeting a predicted spawn, also check its gameplay identity.
- The live table reserves the requested capacity. History grows through
  the highest slot reached. Checkpoints include values, generations and
  free slots in reuse order. A previous peak can still cost time to copy.
  The automatic digest includes these details.
- State, table rows, inputs and events must be unmanaged. At startup the
  match checks nested fields and rejects floating point, decimal, native-sized
  integers, pointers and auto layout in gameplay data. Use integer-backed
  values. The [solver](Physics.md) owns its own numeric types. The layout
  check cannot inspect arithmetic inside methods or captured configuration.

[Toy checks](../Tests/Toy/StateChecks.cs) cover reuse during nested loops,
replacement players and replay after a discarded population spike.

## Finding disagreements

```csharp
ulong digest = StateHash.Match(session.Verified);
```

[Beacon](../Examples/Beacon/Simulation/Network.cs) passes this method to
the network protocol. It includes the tick, player assignments, match
fields, tables and their allocation state. Private fields and inline
arrays count. Padding, property getters, pending inputs and emitted
events are outside the digest. Check ordered events separately in tests.

Field readers compile on first use. Call the digest once during setup to
prepare the current types. This path targets untrimmed .NET 11 desktop builds with
matching game schemas. Change the protocol version when the schema changes.
The hash detects accidental disagreements and has no authentication role.

For a custom digest, include all state affecting future ticks. For a table, combine
`AppendLayout`, each live handle and its fields in iteration order.
Use `StateHash.AddValue` to include an integer-backed struct in a custom
digest or rules identifier. Use inline arrays for fixed collections.

## Saving a verified turn

In [Deckbuilder](../Examples/Deckbuilder/View/Bookmark.cs), press F5 to
save the last completed round to `user://emberwatch.sav`. Press F9 to
resume it. Saving while the second card is in transit keeps the previous
round. Loading clears both selections and cancels any pending delivery.
A failed load leaves the current match running.

Use `Unified.Net.Snapshot` with the game's `Protocol<TInput>`. Deckbuilder
counts one tick per round. Its [input codec](../Examples/Deckbuilder/Simulation/Encounter.cs)
writes the round and hand slot. Change the rules ID when the costs,
resolution order, starting decks or input format change.

```csharp
using (var output = File.Create(path)) {
    Snapshot.Save(output, match.Session, protocol);
}

using var resumed = Encounter.Start();
using (var input = File.OpenRead(path)) {
    Snapshot.Load(input, resumed.Session, protocol);
}
```

The streams belong to the caller. Write to a temporary file before
replacing the last good save. Load into a fresh match with the same
initializer and protocol, then replace the live match only on success.
The save includes player assignments, the previous verified inputs for
prediction, private fields, inline arrays and table allocation order.
Past events stay silent. A recording is still useful to watch the turns
that led to the save or restore a game with native physics.

The [headless check](../Examples/Deckbuilder/Checks/Check.cs) saves during
a prediction, resolves another round, reloads during a later prediction
and repeats the same choices. It compares both draw piles and the state
digest after continuing, then tries a truncated file.

## Saving entities

A typed match can save its tables and entities together. Reserve the peak
entity count and the components you may need during initialization.

```csharp
game.Frame.Reserve<Position>(256);
game.Frame.Reserve<Shield>(256);
```

You can now add a shield halfway through the match. The image includes
live component values, generations and the order in which destroyed slots
will be reused. Loading resolves types from the initializer only. Use
the same initializer and protocol on every peer.

If a verified frame grows past the initial storage or uses another component
type, direct saves fail and rooms can fall back to replay. Predictions
beyond those limits do not invalidate the last verified save. Native
physics and raw sessions use recordings. See the [mixed match test](../Tests/Toy/EntitySave.cs).
