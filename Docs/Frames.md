# Frames and rollback

[Shard Race](../Tests/Toy/ShardRace.cs) runs the same rules in a clean game
and a game that awards a shard to the wrong player. The [test](../Tests/Toy/Program.cs)
only supplies the late input. The [session](../Packages/Unified/Source/Session.cs) restores
the preceding state, replays the affected ticks and corrects the winner.

## Ownership

Gameplay accesses [game-owned tables](State.md) and [components](Storage.md)
through the current frame. Both use the same session and checkpoints.

The session owns the live frame and rollback checkpoints. Test gameplay by
starting a session, submitting inputs and inspecting the results. Only the
library constructs, copies and disposes frames or registers extensions.

Borrow the mutable frame during initialization and each update. Pass it to
helpers directly. Between callbacks the frame rejects writes, even in
Release builds. Never cache it. The same object becomes writable again in
the next callback, and C# cannot revoke a component reference already in
use. Keep entity handles and resolve them again instead.

The host drives the session. In [Minimal](../Examples/Minimal/View/Main.cs),
`Step` supplies controls and calls the host’s `Tick`. `Present` reads the result.
An entity view or HUD needs only the current read-only frame or values
copied from it. Keep values such as a displayed pose between render updates
and reacquire the frame when reading simulation state again.

## Driving a session

1. Construct `Match<TState, TInput>` with a slot count, an initializer
   and an update. Initialization runs once at tick zero. Each update sees a
   `GameFrame<TState, TInput>` for one tick, starting at one.
   In a headless test, drive `match.Session` directly. In Godot, let
   [the host](Views.md) manage it.
2. Submit final values with `Submit(tick, slot, input)`. Batch deliveries
   in any order within the prediction window. Duplicates and already verified
   ticks return false. Conflicting final values for an unverified tick throw.
   A transport must buffer inputs beyond `Verified.Tick + PredictionWindow`.
3. Call `Advance()` to apply the batch and simulate one more tick. A false
   result means the session still needs input before it can advance.
   `Reconcile()` applies the batch without advancing. This is useful at a
   full window or after the final tick of a match.
4. Read `Predicted` for responsive movement and `Verified` for a reward.
   Both are borrowed views. Finish queries and release component references
   before advancing, reconciling or disposing. Reacquire views afterwards.
   A verified view expires when verification moves past its tick. A predicted
   view expires on the next step or replay, even if the tick stays the same.
   A corrected prediction can reuse an entity ID for a different object.
5. Dispose the session when the game ends. Drive it from one thread. Do
   not reenter it from callbacks. A failed update or event handler stops
   the session because some effects may already have run.

The session takes input values independently of how they arrived.
`Finalized` gives observers the frame and input span for each verified tick
before its confirmed events. The [local server and recorder](Networking.md)
use this hook. The host chooses how to pace ticks.

## Player identity

A slot routes input. A `PlayerRef` names a member of this session. Keep the
reference on characters and in events. In [Shard Race](../Tests/Toy/ShardRace.cs),
the runner reads `frame.Input(runner.Player)` and the pickup names the winner.
For a fixed group, the session assigns IDs starting at one. Use
`frame.PlayerAt(slot)` to get a reference. Use `frame.SlotOf(player)` to
locate a controller or HUD panel. It returns -1 for an absent member.

For changing membership, supply the initial occupants in slot order.
The host assigns positive IDs, recognizes returning members and never
reassigns an ID to a different person. A default reference means an empty
slot. Submit the occupant and controls together for every slot and tick.

```csharp
PlayerRef[] players = [alice, default];
using var match = new Match<GameState, Input>(players, Initialize, Update);
var session = match.Session;
session.Submit(1, 0, bob, input);
session.Submit(1, 1, default, default);
session.Advance();
```

In this example Bob takes Alice's slot. Even identical controls require
replay if the predicted owner was Alice. A missing submission predicts
the previous occupant and their controls. Moving to a new slot vacates
the old one during prediction. Empty slots always have default input.
The update sees the change in `Joined` and `Left`, including on replay,
and `Players` lists who is present. Check presence before requesting
input by member if the character can outlive its controller. Decide in gameplay what happens to that character
and its score. See the [handoff and reconnect tests](../Tests/Toy/PlayerChecks.cs).

Use the authoritative assignment for the input's tick. Never label a late
packet with today's occupant or trust an ID supplied by gameplay input.
Identifying a connection and authorizing its assignments belong to the host.

## Input and commands

Use small unmanaged record structs with value equality. Two inputs that
compare equal must have identical gameplay effects. Mark a partial input
struct `[GameInput]` to generate its fixed-width format, validation and
prediction. Decoding rejects an undeclared enum value or flag, a bool that
is not 0 or 1 and an integer outside its `[InputRange]`. Use integer ticks
for countdowns. Validate contested actions in the update, including on
replay. A player can request a dash even when it is on cooldown.

The session checks that the default input compares equal to itself
before initialization, and each event type on its first emit. This catches
records containing inline arrays without custom equality. Use `CommandBatch<T>` to put up to four ordered requests
in an input. [The shop test](../Tests/Toy/CommandChecks.cs) delivers
duplicates, handles a full batch and corrects who paid for a purchase.
The host can defer a fifth request or reject it explicitly.

The default predictor repeats the last value, starting from `default`,
and clears `[OneShot]` members and command batches. Movement continues
without repeating Dash. Pass `predict:` for any other rule. A turn-based
game can predict `default` for every missing command. In the [card encounter](../Examples/Deckbuilder/Simulation/Encounter.cs)
a play names a round and a hand slot. A stale selection cannot spend a
newly drawn card. Players share a pool of focus, so gameplay defines which
player gets first pick. Preview runs the same rule on a copy of the encounter.
Keep one-shot requests pending in the host until it accepts the input.

## Events

`frame.Emit(value)` records presentation effects in execution order.
An event is any unmanaged record struct. Emit named types such as
`new Shattered(wisp, position)` rather than a bare number: a listener
subscribes by type, and a `byte` is not an `int`. Subscribe with
`session.Events<Shattered>()`. Use `Confirmed` alone for effects that must
happen once. For immediate feedback, handle `Emitted` and `Retracted`
together. The key is the tick and the zero-based index among events of
that type on that tick, so a correction that adds a hit never restarts a
level-up shown on the same tick. `Observed` receives every event, boxed, for diagnostics. Replay keeps equal payloads in the same slot,
retracts removed or changed effects and emits new ones. Inserting an earlier
effect can therefore restart a later one. Treat events as values. Include
the location of a destroyed pickup in its event if the view needs it.

After a batch, corrections are delivered in tick order before confirmations.
The predicted view then represents the end of replay. During each confirmation
the verified view is at the event's tick. Only the contiguous prefix with
all inputs known becomes verified. A confirmed event cannot be retracted. On a verified finish the Godot host
retracts speculative events beyond the final tick and discards later poses.

## What survives correction

One live frame runs gameplay. A circular buffer holds the last verified
checkpoint and up to eight predicted ticks by default. Saving every tick
costs time and memory but lets a correction start immediately before the
first mismatch. A matching input needs no replay.

The session saves the tick, typed state and tables, [component values](Storage.md), membership,
generations, free slot order and frame extensions. Each destination reuses
its own capacity. The copies are for use within a process.

Keep mutable state in the frame. Static state, wall-clock time, a random
number generator captured by the update delegate and mutable configuration
are all outside rollback. Every participant needs identical initial data
and deterministic rules. The session cannot enforce that by itself.

Internal extensions such as physics own state that must survive rollback.
Their destruction callbacks run in attachment order before components are
removed. Restoring a checkpoint also restores this order, even when reusing
objects from another prediction. See the [ownership tests](../Tests/Toy/OwnershipChecks.cs).

## Arithmetic across peers

Local replay can reproduce a different answer on each peer. For example,
move a pickup from 0.9 m to 1.3 m in 64 ticks. On tick 16, a player gets
the pickup if its X coordinate has reached 1 m.

```csharp
var point = Vector3.Lerp(start, end, frame.Tick / 64f);
bool reached = point.X >= 1f;
```

In a Windows x64 .NET 11 test with `System.Numerics.Vector3`, one process
computed 1 and another computed 0.99999994. Changing the available CPU
instructions changed how the multiply and add rounded. Both processes
replayed a late input correctly against their own uninterrupted run.

When the rule is an exact crossing, compare integer units before division.
Here `startCm`, `endCm` and `lineCm` are 90, 130 and 100. The duration is
64 ticks and `tick` ranges from zero through the duration.

```csharp
long scaledPosition = (long)startCm * (duration - tick) + (long)endCm * tick;
bool reached = scaledPosition >= (long)lineCm * duration;
```

For fractional movement use [fixed-point arithmetic](Arithmetic.md).
Keep interpolation for display separate. Bound the integer ranges and
compare gameplay state and ordered events across target builds. The
[physics replay](Physics.md#what-survives-rollback) checks a specific
solver workload. It cannot certify arbitrary C# arithmetic.

## Questions to validate in games

- Keep the checkpoint ring while predictions usually match. A headless
  comparison with an independently stepped verified world favored the ring
  when movement changed every ten ticks. With an eight-tick delay and a
  change every tick, repeatedly saving all the replays cost more than
  stepping the second world. Recheck with actual game inputs and memory.
- Test cross-platform arithmetic and physics separately from local replay.
- Add access to arbitrary history or speculative forks only for a concrete
  need. A card preview can often share a damage calculation with gameplay.
