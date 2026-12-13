# Frames and rollback

## What gameplay needs

Gameplay works against one typed frame at a time. Given the same starting
state, configuration and ordered inputs, every participant must compute the
same gameplay result. The session owns prediction, correction and replay.

When an input differs from its prediction, restore the state before the first
affected tick and replay with corrected inputs. Preserve everything that can
affect later ticks, including entity identity, collection order, timers and
any [persistent physics state](Physics.md#what-survives-rollback).
Rebuild or invalidate derived scratch data.

Views need read access to predicted and verified state. A view can use the
responsive predicted position of a character and the verified result of a
reward. The lifetime of those reads is an API decision.

## Constraints on storage

- Most entities keep their initial composition. Runtime additions and removals
  still matter for effects, grouping and goals.
- [Component pools](Storage.md#pool-and-collection-capacity) grow
  automatically with optional reservations. Collections inside components
  initially have fixed capacity.
- Arbitrary historical reads and speculative forks have no current gameplay
  requirement. For a card preview, first try sharing a damage calculation
  between the preview and the action. Revisit forking if a real feature needs it.
- A game without physics should be able to run and test its rules without
  creating a physics world.

## Current checkpoint API

Toy creates a reusable `Frame` for the checkpoint. Between updates,
`live.CopyTo(checkpoint)` saves the component values, membership, generations
and free slots. `checkpoint.CopyTo(live)` restores them. Finish all queries
on both frames first. Reacquire references into the destination afterwards.
This is an in-process ECS copy. History length, verified views and future
solver state remain separate decisions.

## Open decision — what does a frame own?

| Candidate | Benefit | Cost to examine |
|---|---|---|
| An independent world per frame | Simple inspection of multiple ticks | Copying and retaining heavyweight subsystems |
| One live world plus saved snapshots | Straightforward execution and restoration | Providing efficient verified reads alongside prediction |
| Typed views over saved state with shared execution resources | Historical gameplay reads can coexist with one physics engine | More lifetime rules and limits on historical queries |

Compare these using one concrete requirement. While prediction advances, a
HUD reads a verified inventory and a character view reads predicted movement.
Then an earlier input changes, invalidating a pickup. What is copied, what
can each view still read, and when do existing references expire?

The numeric representation, ECS layout, snapshot format and physics backend
remain open. Deterministic arithmetic also needs useful range and overflow
behavior for timers, distances and intermediate calculations.

## Open decision — how much prediction history to keep

With one verified state, correction copies that state and replays the
prediction window. Saving each predicted tick costs more on the forward path
but lets a late correction start just before the first wrong input. Compare
both the cost of a single correction and the total cost of advancing the
session with realistic input timing. A fast full-window replay alone cannot
choose between them.

For sparse sets, retaining just the occupied rows and their owners lets
restore reconstruct the lookup maps. This saves repeated copies but leaves
an archived tick without efficient entity lookup until its maps are rebuilt.
Account for verified reads separately when deciding what remains live.

## How to prove it

Make it easy to create a headless frame, add components, invoke a feature
directly and assert the resulting state. Test complete games through the same
update path. For rollback, compare a clean run with a run that predicted the
wrong action and then corrected it. Compare each replayed tick and the
ordered event payloads. Matching state alone can miss broken presentation.

Exercise save and restore, replays and cross-platform determinism independently.
Measure whole correction times as well as their parts.
