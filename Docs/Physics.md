# Physics

Physics is optional. A game can run headlessly without creating a physics
world. The backend and query API are open. Use the cases below to evaluate
them against the [gameplay rules](Storage.md#agreed-gameplay-semantics).

## When can gameplay change the world?

Start by trying an explicit step followed by ordinary gameplay code that
reads ordered contacts and triggers. A pressure plate can count players
after the step. A one-way platform may need to reject a contact before the
solver responds. Test whether a narrow contact filter covers that need
before exposing arbitrary gameplay callbacks inside the solver.

**Drop and grab again.** A collision makes a player drop a held object.
Gameplay must see the release immediately. A solver iterating its joints
may still need the old joint's storage. One approach is to disable the
joint if safe, then reclaim it once the solver finishes. Test a second
player grabbing the object in the same tick. Cleanup must leave the new
joint intact. Specify which step first applies the new constraint.

## Which world does a query see?

**Remove a collider after the step.** Destroy a pickup, compact the ECS
at tick end and reuse its old row for another object. A spatial index
that still points into those rows can now report the wrong object.
Decide whether a query observes the last step or the current frame and
how it handles a destroyed entity. If views need raycasts, test after
cleanup and after restore, including a verified read while prediction
has moved ahead. A read-only frame alone does not provide a matching
spatial index.

If the backend retains references to collider rows after a step, compare
rebuilding its index at tick end with keeping the referenced data alive
until the next step. Measure peak memory under heavy turnover and check
that view queries cannot accidentally read a different tick.

**Two players reach one pickup.** Define the winning rule explicitly,
including ties. Vary hit order in the test. If queries are batched before
the step and consumed afterwards, specify when they sample positions and
when results expire. Discard results from abandoned predictions.

## What survives rollback?

**Correct a grab while an object overlaps a trigger.** Compare an
uninterrupted run with a wrong prediction corrected mid-contact. Check
poses, velocities, held objects, joint state and ordered enter/exit events
through subsequent ticks. Include a sleeping body and a wake-up.

Identify everything that influences the next step. For example, previous
overlaps may determine whether a trigger fires again, and cached contact
impulses may affect the solver's next answer. Save that state or prove it
can be reconstructed deterministically. Measure the cost of rebuilding
spatial indexes as part of correction.

### Pending exits across a save

Test a body overlapping a trigger. Repeat with two bodies in physical
contact. First observe one enter, then test both save boundaries.

| Sequence | Expected on the first step after restore |
|---|---|
| Save, predict destruction, step, restore and keep both bodies | No exit from the discarded prediction |
| Destroy a body, save before the next step, advance two steps and restore | Exactly one exit for the original pair |

A solver may queue exits between steps. Preserve pending events in order
and clear stale output buffers on restore. Check which entity owned each
shape even if a slot has since been reused. Compare ordered payloads with
an uninterrupted run. A matching pose and velocity checksum can miss both
errors. Test restoring in place separately from loading a fresh world.

**Destroy the visitor as well as testing trigger destruction.** An exit
may first be discovered on the next step from the previous overlap, even
when no exit was queued at save time. Reuse the visitor's slot immediately.
The exit must identify the old visitor and the enter must identify the new
one. Keep the old shape's owner and generation available through event
delivery and restore that mapping along with the solver state.

### Geometry and query ordering

Test a shared catalog of immutable meshes. Resolve the geometry once and
save its identity and scale per shape. Avoid hashing an unchanged terrain
mesh at every save. Keep geometry alive while a live world or checkpoint
can still reference it. Replace a mesh on an existing shape, restore an
older tick, then compare ground heights and contact events. Body motion
alone can remain unchanged across the swap.

For two colliders at exactly the same distance, reverse creation order
and verify the same gameplay target wins. A ray can keep the best hit by
distance, entity and collider key while visiting all ties. Returning the
first hit or clipping off equal hits can change the winner. Compare stable
asset IDs and logical results across worlds. Local catalog indices and
addresses may differ.
