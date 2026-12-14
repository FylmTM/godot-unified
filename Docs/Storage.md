# Optional components

Start with [typed state and tables](State.md). A runner with a position,
score and input owner needs one row. Use an `Entity` when independent
features need to attach data or when an object owns a physics body.
[Playground](../Examples/Playground/Simulation/Simulation.cs) keeps game
state and uses entities for bodies in the same match.

## Applying a status

Suppose a game defines `Health`, `Poison` and an empty `Immune` tag.
Each update should apply poison to living targets and remove it when
the timer expires. In a typed update, use `game.Frame` for component work.

```csharp
var frame = game.Frame;
foreach (var target in frame.Query().With<Health, Poison>().Without<Immune>()) {
    ref var health = ref frame.Edit<Health>(target);
    ref var poison = ref frame.Edit<Poison>(target);
    health.Points -= poison.Damage;
    if (--poison.Remaining == 0) {
        frame.Remove<Poison>(target);
    }
}
```

A query yields IDs in ascending entity slot order. Use `Read<T>` for a
read-only reference or `TryRead<T>` to copy an optional value. Use
`Has<T>` to test a tag. Contradictory terms throw when composing the query.

Changes are immediate. The loop starts with the matching entities, skips
destroyed or newly excluded ones and reads their current values. It cannot
visit a new spawn until a new loop starts, even if a slot was reused.
This lets a damage helper destroy the current target safely. Unrelated
adds, removals and growth preserve references to surviving components.
After removing a component or destroying its entity, release references
to its data. C# cannot revoke a reference already handed to gameplay.

Keep IDs across ticks. Reacquire references, queries and frames after
stepping or replay. A predicted slot can have a different history after
correction. Finish nested queries in reverse order. Ordinary `foreach`
does this automatically, including on early return.

## Cost

The frame allocates pages of 64 values by entity slot. A membership word
covers each page. The iterator borrows a reusable bitset for the current
loop. Checkpoint copies skip empty pages and can copy individual occupied
slots of large, sparse components. `Reserve<T>` prepares storage ahead of
play. [Query checks](../Tests/Toy/QueryChecks.cs) cover changes during
iteration, nested loops, growth and invalidation. The
[benchmarks](../Tests/Benchmarks/Storage.cs) time those operations separately
from typed table loops.

Components and solver resources share the session's in-process rollback
ring. For recovery across processes, rooms with entities use input replay.
A table-only game can also save a [portable snapshot](State.md).
