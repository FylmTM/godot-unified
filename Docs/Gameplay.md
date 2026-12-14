# Gameplay

For homogeneous collections start with [game-owned tables](State.md).
This page covers actors with changing combinations of components.

## Component model

An entity has a stable reference and a set of typed components. Mutable
gameplay state lives in components, including singletons for global state.
The frame gives gameplay access to state, player input, tick and optional
services such as physics.

Use ordinary C# structs for components. A feature groups its components,
logic and tests. Systems are ordinary static methods. The game calls them
directly, so a reader can follow execution order, conditions and module
boundaries through normal C# calls. Systems retain no mutable gameplay state.

Start with the feature's update method and keep related helpers together.
Split out a rule when it needs a second caller, a focused test or a clearer
home. A feature can grow without acquiring a separate system for every step.

An illustrative game could look like this. The names and signatures are open.

```csharp
public static void Initialize(Frame f) {
    Match.Initialize(f);
    Players.Spawn(f);
}

public static void Update(Frame f) {
    Movement.Update(f);
    f.Physics().Step();
    Pickups.Collect(f);
    Match.Update(f);
}
```

Initialization establishes a new game's state once. Restoring a saved tick
resumes from that state. A card game can omit the physics step entirely.
The [mutation rules](Storage.md#agreed-gameplay-semantics) apply across
ordinary calls, including helpers inside a query.

Start with sequential execution. If profiling justifies parallelism, split a
specific workload inside a system. Preserve deterministic results, including
the order of effects. Automatic scheduling across systems is outside the
initial design.

## Agreed query model

Start with a named filter for loops that work directly with components.
Each component in the filter is required. For example, `Mover` exposes
the entity, a writable `ref Position` and a `ref readonly Velocity`.
Read-only access applies through that field. Gameplay can still edit the
component through the mutable frame.

```csharp
foreach (var mover in frame.Query<Mover>().With<Player>().Without<Dead>()) {
    int bonus = frame.TryRead<Haste>(mover.Entity, out var haste) ? haste.Bonus : 0;
    mover.Position.X += mover.Velocity.X + bonus;
}
```

Use `frame.Query()` to get entity handles. This also covers one-off
queries where a helper needs an entity or a component is only needed
conditionally. A player casting an aura reads each enemy's position.
Only enemies in range need their health resolved.

```csharp
foreach (var caster in frame.Query<Caster>().With<Player>()) {
    foreach (var enemy in frame.Query().With<Enemy, Position, Health>().Without<Dead>()) {
        if (InRange(caster, frame.Read<Position>(enemy))) {
            Damage.Apply(frame, enemy, caster.Aura.Damage);
        }
    }
}
```

Both forms apply all conditions together. `With<T>()` requires a component
without binding its data. Multiple type arguments require all of them.
`Without<T>()` excludes entities that have it.
Use `frame.Has<T>(entity)` for a check at the moment of action. Suppose
one player revives another during the loop. With `Without<Dead>()`, the
revived player [was never a candidate](Storage.md#agreed-query-behavior).
With a check inside the loop instead, they can act if their turn is still ahead.

On the frame, `Read<T>(entity)` returns a read-only reference and
`Edit<T>(entity)` returns a writable reference. For optional data,
`TryRead<T>(entity, out var value)` copies the value when present.
The movement loop includes players with and without haste.

For an optional write, check `Has` and take a named reference with `Edit`.
Keep the two calls together so nothing can remove the component in between.
For example, a hit can halve horizontal speed for targets with velocity.

```csharp
if (frame.Has<Velocity>(target)) {
    ref var velocity = ref frame.Edit<Velocity>(target);
    velocity.X /= 2;
}
```

Use `Add` when a component must be new. A duplicate throws. If two players
can mark the same target, check `Has<Marked>` before adding the mark and
awarding the first player. Both actions belong inside the same guard.

Use `GetOrAdd` to keep an existing component or supply its starting value
on first use. Like `Add`, it returns a writable reference. For example,
a new combo starts with a multiplier of one.

```csharp
ref var combo = ref frame.GetOrAdd(player, new Combo { Multiplier = 1 });
combo.Hits++;
```

Omitting the value uses `default(T)`, which skips a struct's parameterless
constructor. Pass `new Combo()` to run it. C# evaluates arguments on every
call. If initialization draws a random number, guard it with `Has` and
call `Add` only when the component is missing.

Use `Set` when a new value should replace the entire component. For example,
`frame.Set(target, new Poison(damage))` applies poison on the first hit and
replaces its strength on later hits. Replacement updates the stored value
in place, so a filter already bound to that component sees the change.

If a game expects exactly one instance, add it as an ordinary component.
Use `ref var state = ref frame.Singleton<Encounter>();` to update it.
Missing or duplicate instances throw. A session view returns a read-only
reference. Taking a value copy, as in `var preview = session.Verified.Singleton<Encounter>();`,
lets the [card game](../Examples/Deckbuilder/Simulation/Encounter.cs) preview a turn
without changing the original deck.

**Deferred.** Revisit anonymous typed matches and deconstruction if a
game frequently needs a third way to express a query. Keep the two forms
above independent of pointer support and component storage.

### Declaring a filter

Declare each component once. Fields can reference unmanaged structs or
enums, such as a unit's stance. Include an entity field when the loop needs
the handle. A compiler source generator derives the required types and
binds each field using the frame's read or edit operation.

```csharp
[Filter]
internal ref partial struct Mover {
    public readonly Entity Entity;
    public ref Position Position;
    public ref readonly Velocity Velocity;
}
```

The compiler reports component copies and duplicate bindings at the
declaration. Private filters can live inside a partial feature class.
Keep filters and enclosing types non-generic. A read-only field rejects
assignment, but invoking a mutating struct method through it can modify
a defensive copy. Call mutating methods through writable fields.
The [reference lifetime rules](Storage.md#agreed-gameplay-semantics)
apply to filter fields. Reacquire references after a helper removes and
replaces a component.

## Communication

Use explicit calls for gameplay actions. A damage operation can invoke death
handling, which can award experience and drop loot in a visible order.
Keep that order in the calling code whenever one step depends on another.
Consider a signal only when independent listeners have a concrete reason to
subscribe. The initial design has no general signal bus. Typed events carry effects to
presentation. Their behavior under correction is covered in [Authoring](Authoring.md).

Consider exposing the same read-only frame access to gameplay predicates
and views. For example, a station can decide whether to accept an item and
its indicator can show the answer using the same function. The action must
check again when it executes because another player may have acted first.

The proposed default for physics is to expose ordered contact and trigger
results after the step. See [Physics](Physics.md) for when a callback might
be necessary and how to test changes made during a step.

## Player actions

Start with [typed tick inputs](Frames.md#input-and-commands). Shard Race
predicts continued movement and requires an explicit dash. An action's
consequences, including which player wins a contested pickup, are determined
inside gameplay.
