# Component storage

The storage layout is open. Game authors should be able to add a status
effect without choosing a storage strategy.

## Agreed gameplay semantics

Gameplay changes take effect immediately. The library reclaims storage once,
after the game's update returns and before saving the tick. The same rules
apply during replay. No manual flush or system registration is required.

| Operation | What gameplay observes |
|---|---|
| Create | A usable entity, including any components supplied by its prototype |
| Add | The component is immediately accessible |
| Get or add | A mutable reference to the existing or newly added component |
| Remove or destroy | Membership or existence checks immediately report absence |
| Start a query | See the world as it is now, including changes earlier in the same method |
| Continue a query | Exclude new matches and skip entities that no longer match before their turn. Read current values |

Keep handles across ticks. Resolve them against the current frame to get
short-lived component references. Unrelated changes, including pool growth,
must preserve references to surviving components until update returns.
Removing the component or destroying its entity invalidates the reference
immediately. Reacquire references after cleanup or restoration.

For example, a loop over enemies can spawn another enemy without visiting
the new one. A second loop started immediately afterwards sees it. If a
helper destroys an enemy, the caller can still write through a reference to
the player's health that it acquired before the call.

## What happens when an enemy is poisoned?

Imagine entity 42 has position and health. A hit adds a poison timer.
Later the timer expires and the game removes it. In every model the frame
must validate the entity generation before using its index.

### Direct-indexed pools

Every component type has an array indexed by entity slot and a membership
bitset. Adding poison writes slot 42 and sets its bit. A query intersects
the health and poison bitsets and walks set bits in ascending slot order.
The same index accesses both values. No other entity moves.

This makes iteration order and reference stability easy to explain. A removed
component, a reused slot or a restored frame can still invalidate a reference.
Every possible entity reserves room for every component type. A large
inventory carried by four players can dominate a world full of small objects.

### Sparse sets

Each component type has packed arrays of values and owning entity indices,
plus a map from entity slot to packed row. Adding poison appends a row.
Removing it leaves a gap until cleanup, when the last live row can fill the
gap and its owner's map entry can change. A query can walk the smaller pool
and look up the other components.

Rare components take little value storage. The maps still cost space and
accessing several components involves extra lookups. Growing a pool by
copying live values to a larger array mid-tick would leave references
pointing into the old array.

### Archetype tables

Entities with the same component types share a table, with a column per type.
A query scans matching tables with aligned rows. Adding poison moves entity
42 to a table with an additional column. To preserve references to health
and position, the new component would need to be accessible before the row
moves at cleanup. The payoff depends on how much time games spend streaming
several components together and how often the combinations change.

## Open implementation questions

Check the hard cases before settling the design. Adding a second required
component to an existing entity can make it eligible without extending the
pool being scanned. Removing and re-adding a component must leave the new
value intact after cleanup. Specify whether the replacement can appear in
an already running query. Test nested queries, growth and repeated turnover
at capacity. Compare the cost of tracking membership with collecting matching
handles into reusable scratch space when a query starts.

## What must a rollback preserve?

The live layout and the snapshot layout are separate choices. Direct pools
can save membership bits and only occupied values at the cost of gathering
and scattering them. Sparse sets can save live rows in order and either
copy the maps or rebuild them on restore. Tables can save occupied rows
with their composition and order. All need entity generations and enough
allocator state to reproduce future entity identities.

If query order can affect gameplay, restoration has to reproduce it. For
example, two players reach the same pickup. Packed order can change after
an unrelated removal. Decide whether the API promises an order and give
contested actions an explicit tie-break when that order matters to the rules.

## Proposal — managed arrays for component storage

Keep the component values free of managed references. Let the library own
typed C# arrays and reuse them across ticks. Save the contents and the
metadata needed for rollback. Array identity and addresses have no gameplay
meaning. This keeps local access through ordinary C# references possible.

Preallocate flat arrays when capacity is known. If a pool must grow during
an update, one option is to append fixed-size arrays of values and grow only
the directory of arrays. A reference into an existing page survives that
change. Decide separately how to reserve pages and handle exhaustion. A
pool needs room for additions before the tick's removed rows can be reused.

A short headless experiment compared managed arrays, separate native buffers
and a contiguous native arena with the same sparse sets and span-based loops.
For movement, status turnover and four large inventories, changing the bytes
copied per save mattered more than the backing memory. Preallocated managed
arrays incurred no observed hot-loop allocations. This leaves growth costs,
host GC pressure, physics and more complex queries untested.

## Pool and collection capacity

Both capacity policies are open.

Separate the number of inventories in the world from the number of slots
in one inventory. A game can give every player eight slots and still let
the library grow the pool when another player joins.

For component pools, compare a required upfront capacity with automatic
growth and an optional reservation during setup. A fixed pool has predictable
memory cost but can run out during a burst of removals and additions.
Automatic growth needs a way to preserve live references and can allocate
during a tick. A reservation would be a performance hint. Test a discarded
prediction that grows a pool, then replay with fewer entities. Extra space
must have no effect on entity IDs, query order or gameplay outcomes.

For collections inside a component, try inline storage when a feature has
a natural limit. A variable-length collection needs a separate ownership
and rollback policy. Copying a struct containing a `List<T>` would leave
predicted and verified inventories sharing the same items. One option is
a typed handle resolved against each frame's own collection storage.
Test that changing or freeing the predicted list leaves verified reads
intact and that restore recovers the original contents and order.

## Remaining comparisons

Try a sparse set as the general-purpose baseline and direct indexing as the
simple comparison. Keep the implementation behind the same gameplay API.
Defer archetypes unless a representative workload demonstrates a need.

Compare a dense movement pass, frequent status changes, and a few large
inventories in a world of small entities. Include saving, restoring, verified
reads and a complete correction. Measure live memory separately from history.
Use a case that removes the current component during a query and verifies
that each eligible entity is processed once.
