# Gameplay

## Agreed model

An entity has a stable reference and a set of typed components. Mutable
gameplay state lives in components, including singletons for global state.
The frame is the game's entry point to that state, player input, commands,
time, deterministic randomness, assets and optional services such as physics.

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
    f.Physics.Step();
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

Use a named filter when the combination deserves a name or the loop needs
explicit read and write permissions. Each component in the filter is
required. For example, `Mover` exposes the entity, a writable `ref Position`
and a `ref readonly Velocity`.

```csharp
foreach (var mover in frame.Query<Mover>().With<Player>().Without<Dead>()) {
    int bonus = frame.TryRead<Haste>(mover.Entity, out var haste) ? haste.Bonus : 0;
    mover.Position.X += mover.Velocity.X + bonus;
}
```

Use a typed query such as `frame.Query<Position, Health>()` for a local
operation. The result gives access to both components without repeating
their types. Use `frame.Query()` when only the entity handles are needed.

```csharp
foreach (var entity in frame.Query().With<Player>().Without<Dead>()) {
    AwardExperience(frame, entity);
}
```

All three forms apply all conditions together. `With<T>()` requires a component
without exposing its data. `Without<T>()` excludes entities that have it.
Use `frame.Has<T>(entity)` for a check at the moment of action. Suppose
one player revives another during the loop. With `Without<Dead>()`, the
revived player [was never a candidate](Storage.md#agreed-query-behavior).
With a check inside the loop instead, they can act if their turn is still ahead.

On the frame, `Read<T>(entity)` returns a read-only reference and
`Edit<T>(entity)` returns a writable reference. For optional data,
`TryRead<T>(entity, out var value)` copies the value when present.
The movement loop includes players with and without haste.

### Proposal — deconstruct typed matches

A named outer query can describe the player casting an aura. Each cast
starts a fresh query for targets. An enemy killed by the first cast is
already excluded from the second.

```csharp
foreach (var caster in frame.Query<Caster>().With<Player>()) {
    foreach (var (enemy, position, health) in frame.Query<Position, Health>().With<Enemy>().Without<Dead>()) {
        if (!InRange(caster, position.Value)) {
            continue;
        }

        health.Value.Damage(caster.Aura.Damage);
        if (health.Value.Current <= 0) {
            frame.Add<Dead>(enemy);
        }
    }
}
```

In this proposal the first item is the entity. The remaining items are
short-lived reference wrappers in type argument order. `.Value` returns
a reference to the live component. Deconstructing into ordinary component
values can silently discard the result of a mutating method such as
`Damage`. The usual [reference lifetime rules](Storage.md#agreed-gameplay-semantics)
apply even when a wrapper is still in scope.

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

## Open questions

- Should typed matches use `.Value` for both components? A mutable frame
  would allow edits to either. A named filter can restrict individual fields.
- How should a game declare a named filter so its fields and required
  components stay in sync with minimal boilerplate?
- How should continuous input and discrete commands be declared, ordered and
  validated? Both need to replay through the same gameplay path.
