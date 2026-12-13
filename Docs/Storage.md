# Component storage

The first implementation uses managed pages of 64 values indexed by entity
slot, allocated on first use. A membership word covers one page. Query
iteration uses reusable candidate bits in ascending slot order. Copying a
frame copies occupied pages and keeps the destination's spare capacity.
For large components on sparsely populated pages the copy visits only
occupied slots. This reduces copying while retaining the page allocation.
These are implementation choices. Game authors can add a status effect
without choosing a storage strategy.

## Agreed gameplay semantics

Gameplay changes take effect immediately. No manual flush or system
registration is required. Direct pages need no compaction. Destroying
an entity invalidates its generation and removes it from active queries
before its slot can be reused. The same rules apply during replay.

| Operation | What gameplay observes |
|---|---|
| Create | A usable entity, including any components supplied by its prototype |
| Add | The component is immediately accessible |
| Get or add | A mutable reference to the existing or newly added component |
| Remove or destroy | Membership or existence checks immediately report absence |
| Start a query | Only entities matching at the start of this query are candidates |
| Continue a query | Visit each candidate once if the same entity still exists and matches at its turn. Read current values |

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
Even one component on a page reserves room for 64 values. Four players with
large inventories can occupy four pages if their entity slots are far apart.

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

## Agreed query behavior

Suppose a loop over poisoned enemies processes A before B. A helper called
for A changes B. A nested query started after the change sees the current
world and has its own candidates.

| What the helper does | What the original loop sees at B's turn |
|---|---|
| Edits B's poison | B with the updated value |
| Removes B's poison and adds another | B once with the replacement, even after several replacements |
| Removes B's poison and leaves it absent | Skip B |
| Applies poison to a previously unpoisoned B | Skip B because it did not match at the start |
| Destroys B and creates a poisoned enemy in the same slot | Skip both. The new entity has a different generation |

Replacing poison invalidates the old component reference. The loop resolves
the current component when it visits B. Replacing it after B's turn never
gives B a second turn. If poison should first deal damage on the next tick,
store its application tick and check it in the damage rule.

### Regression case for a query with two required components

Give A both poison and health, B only health and C only poison. Query
for both components. While processing A, add poison to B. Only A should
appear in the original loop. A nested query should see both A and B.
Repeat with the component arguments reversed and with extra entities
that have only one component. The outcome must stay the same.

Limiting the scan to the original length of the health pool is insufficient.
B already occupied a health row when the query started. Looking up B's
poison only when the loop reaches that row would incorrectly include B.

### Query scratch space

Start with the intersection of live slots and required pools minus
excluded pools. Store one bit per candidate slot in reusable scratch
space for each active loop. Recheck membership on each visit if the
composition changed since the loop began.

With a bitset, destroying an entity must clear its slot in every active
query, including any word already being scanned. Reusing the slot must
never restore that bit. Removing a component alone must leave the bit
intact. For example, A removes poison from C and B restores it before C's
turn. C must still be visited with the replacement.

Compare dense and rare matches, nested queries, growth and destruction.
Include the cost of maintaining membership data and invalidating slots.
Verify that cleanup preserves the last replacement and that replay visits
the same entities in the same order.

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

## Managed arrays for component storage

Keep the component values free of managed references. Let the library own
typed C# arrays and reuse them across ticks. Save the contents and the
metadata needed for rollback. Array identity and addresses have no gameplay
meaning. This keeps local access through ordinary C# references possible.

Use `frame.Reserve(count)` for entity slots and `frame.Reserve<T>(count)`
for component pages covering the first `count` slots. Only the directory
of pages moves during growth. A reference into an existing page survives
that change. Each closed component type gets a process-local index for
fast lookup. Only membership and values matter to gameplay. Discovery
order must never determine a wire format or checksum.

A short headless experiment compared managed arrays, separate native buffers
and a contiguous native arena with the same sparse sets and span-based loops.
For movement, status turnover and four large inventories, changing the bytes
copied per save mattered more than the backing memory. Preallocated managed
arrays incurred no observed hot-loop allocations. This leaves growth costs,
host GC pressure, physics and more complex queries untested.

## Pool and collection capacity

**Agreed.** Component pools grow automatically. Games can reserve space
during setup to reduce allocations during play. The pool can grow beyond
the reservation while preserving references to surviving components.
Each checkpoint grows its free list as entities are destroyed. A large
live population alone does not require an equally large list of empty slots.

Collections inside components initially have fixed capacity. For example,
when a new player joins, the inventory pool can grow to accommodate them.
Each player's inventory still has eight slots. How the collection API
reports a full inventory remains open.

Test a prediction that grows a pool, then correct it and replay with fewer
entities. Compare with a clean run both with and without a reservation.
Extra space must have no effect on entity IDs, query order or gameplay
outcomes.

**Deferred.** Revisit growable collections and a general-purpose frame
heap when a feature needs them. Copying a struct containing a `List<T>`
would leave predicted and verified inventories sharing the same items.
One option is a typed handle resolved against each frame's own collection
storage. Test that changing or freeing the predicted list leaves verified
reads intact and that restore recovers the original contents and order.

## Remaining comparisons

Compare a sparse set to the current direct pages for rare, large components.
Keep the implementation behind the same gameplay API.
Defer archetypes unless a representative workload demonstrates a need.

Compare a dense movement pass, frequent status changes, and a few large
inventories in a world of small entities. Include saving, restoring, verified
reads and a complete correction. Measure live memory separately from history.
Use a case that removes the current component during a query and verifies
that each eligible entity is processed once.
