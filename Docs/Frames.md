# Frames and rollback

[Shard Race](../Tests/Toy/ShardRace.cs) runs the same rules in a clean game
and a game that awards a shard to the wrong player. The [test](../Tests/Toy/Program.cs)
only supplies the late input. The [session](../Packages/Unified/Source/Session.cs) restores
the preceding state, replays the affected ticks and corrects the winner.

## Ownership

Unified is a deterministic simulation library. Gameplay uses the ECS through
the current frame. A standalone ECS is outside the public API.

The session owns the live frame and rollback checkpoints. Test gameplay by
starting a session, submitting inputs and inspecting the results. Only the
library constructs, copies and disposes frames or registers extensions.

Borrow the mutable frame during initialization and each update. Pass it to
helpers directly. Between callbacks the frame rejects writes, even in
Release builds. Never cache it. The same object becomes writable again in
the next callback, and C# cannot revoke a component reference already in
use. Keep entity handles and resolve them again instead.

The host drives the session. In [Minimal](../Examples/Minimal/View/Main.cs),
`Step` submits input and advances the session. `Present` reads the result.
An entity view or HUD needs only the current read-only frame or values
copied from it. Keep values such as a displayed pose between render updates
and reacquire the frame when reading simulation state again.

## Driving a session

1. Construct `Session<TInput, TEvent>` with a fixed player count and two game
   methods. Initialization runs once at tick zero. Each update sees a
   `Frame<TInput, TEvent>` for one tick, starting at one. Use zero-based
   player slots. The host chooses how often to advance.
2. Submit final values with `Submit(tick, player, input)`. Batch deliveries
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
   A view or query throws when its backing state is overwritten, including
   a correction that lands on the same tick.
   A corrected prediction can reuse an entity ID for a different object.
5. Dispose the session when the game ends. Drive it from one thread. Do
   not reenter it from callbacks. A failed update or event handler stops
   the session because some effects may already have run.

The current session assumes the same players for the whole match. A slot
indexes an input stream. Giving that slot to a different person would let
them control the previous player's character and inherit its score. The
session has no join, leave or reconnect protocol yet.

The session takes input values, independent of how they arrived. It does
not provide a network connection, clock synchronization or peer authority.

## Input and commands

Use small unmanaged record structs with value equality. Two inputs that
compare equal must have identical gameplay effects. Use integer ticks for
timers. Validate ranges and contested actions in the update, including on
replay. A player can request a dash even when it is on cooldown.

The session checks that default inputs and events compare equal to themselves
before initialization. This catches records containing inline arrays without
custom equality. For two plays in a tick, try
`readonly record struct Play(int First, int Second)` and resolve them in order.
Inline arrays are fine for ordinary components. Prefer quantized integer axes
for inputs. Float equality treats positive and negative zero as equal even
when a gameplay calculation could distinguish them.

The default predictor repeats the last value, starting from `default`.
For a mix of continuous and edge-triggered actions, explicitly clear the
one-shot fields. For example, `predict: last => new Input(last.Move)`
keeps moving without repeating Dash. A turn-based game can predict
`default` for every missing command. In the [card encounter](../Examples/Deckbuilder/Simulation/Encounter.cs)
a play names a round and a hand slot. A stale selection cannot spend a
newly drawn card. Players share a pool of focus, so gameplay defines which
player gets first pick. Preview runs the same rule on a copy of the encounter.
Consider a separate command queue if actions need independent delivery.

## Events

`frame.Emit(value)` records presentation effects in execution order.
Use `Confirmed` alone for effects that must happen once. For immediate
feedback, handle `Emitted` and `Retracted` together. The key is the
tick and zero-based ordinal. Replay keeps equal payloads in the same slot,
retracts removed or changed effects and emits new ones. Inserting an earlier
effect can therefore restart a later one. Treat events as values. Include
the location of a destroyed pickup in its event if the view needs it.

After a batch, corrections are delivered in tick order before confirmations.
The predicted view then represents the end of replay. During each confirmation
the verified view is at the event's tick. Only the contiguous prefix with
all inputs known becomes verified. A confirmed event cannot be retracted.

## What survives correction

One live frame runs gameplay. A circular buffer holds the last verified
checkpoint and up to eight predicted ticks by default. Saving every tick
costs time and memory but lets a correction start immediately before the
first mismatch. A matching input needs no replay.

The session saves the tick, [component values](Storage.md), membership,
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

## Questions to validate in games

- Keep the checkpoint ring while predictions usually match. A headless
  comparison with an independently stepped verified world favored the ring
  when movement changed every ten ticks. With an eight-tick delay and a
  change every tick, repeatedly saving all the replays cost more than
  stepping the second world. Recheck with actual game inputs and memory.
- Test cross-platform arithmetic and physics separately from local replay.
- Add access to arbitrary history or speculative forks only for a concrete
  need. A card preview can often share a damage calculation with gameplay.
