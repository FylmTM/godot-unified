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
public static void Initialize(Frame f)
{
    Match.Initialize(f);
    Players.Spawn(f);
}

public static void Update(Frame f)
{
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
results after the step. Decide separately whether any interactions require a
callback during the step.

Immediate ECS changes do not guarantee that the physics solver can accept
the same edit mid-step. For example, releasing a grab during contact handling
may require disabling a joint and removing it after the solver finishes.
If views can query physics after a tick, verify that end-of-tick cleanup
leaves those queries valid.

## Open questions

- Which query and component access syntax works best in practice? Try C#
  references first and compare pointers where they materially help. Keep one
  default for game code.
- How should continuous input and discrete commands be declared, ordered and
  validated? Both need to replay through the same gameplay path.
