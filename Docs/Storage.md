# Component storage

**Open decision.** Aim for one storage model behind ordinary typed queries
and component access. Game authors should be able to add a status effect
without choosing a storage strategy.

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
Removing it can fill the gap with the last row and update that owner's map
entry. A query can walk the smaller pool and look up the other components.

Rare components take little value storage. The maps still cost space and
accessing several components involves extra lookups. Removing one poison
component can invalidate a reference to another entity's poison. A query
walking packed order must handle the row that moved into the gap.

### Archetype tables

Entities with the same component types share a table, with a column per type.
A query scans matching tables with aligned rows. Adding poison moves entity
42 to a table with an additional column. This can move its health and position
too. Table lookup, moving rows, updating locations and handling active queries
add complexity. The payoff depends on how much time games spend streaming
several components together and how often the combinations change.

## Open decision — when do structural changes take effect?

Keep identity separate from access. A homing projectile can remember its
target's entity handle and resolve it against the current frame. The proposed
API gives a system a short-lived C# `ref` to edit the resolved value in place.
There is no use case for storing that reference in gameplay state or a view.

Even a local reference needs a lifetime rule. Suppose a helper destroys an
enemy while its caller holds a reference to the player's health. If the
player occupied the last row of a packed health pool, removing the enemy can
move the player into the gap. A write through the old reference can succeed
without changing the player's health.

### Proposal — immediate access, delayed storage reuse

Queuing all changes until a system returns makes common operations awkward.
A spawner configures a prototype's components and hands the entity to another
helper immediately. A status effect may need to be added and updated inside
an existing loop. A transfer removes the old holder and sets the new one
before an ownership check. None should require a manual flush.

- Make creation and addition visible to direct reads and fresh queries
  immediately. Consider a typed `GetOrAdd<T>` for optional state.
- Make removal and destruction immediately visible to membership and
  existence checks. Treat a reference to the removed value as expired.
- Defer moving surviving rows and recycling slots until no gameplay code
  can still be using them. Growth must also preserve existing references.
  Evaluate the end of the tick before saving as the first cleanup boundary.
- A running query should exclude new matches and skip entities that stop
  matching before their turn. A fresh query in the same method sees the
  changed world. This concerns membership. Values remain live.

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

## Proposal to evaluate

Try a sparse set as the general-purpose baseline and direct indexing as the
simple comparison. Keep the implementation behind the same gameplay API.
Defer archetypes unless a representative workload demonstrates a need.

Compare a dense movement pass, frequent status changes, and a few large
inventories in a world of small entities. Include saving, restoring, verified
reads and a complete correction. Measure live memory separately from history.
Use a case that removes the current component during a query and verifies
that each eligible entity is processed once. Agree on which mutations a
query supports before choosing how references and iterators work.
