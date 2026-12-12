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

Start with sequential execution. If profiling justifies parallelism, split a
specific workload inside a system. Preserve deterministic results, including
the order of effects. Automatic scheduling across systems is outside the
initial design.

## Communication

Use explicit calls for gameplay actions. A damage operation can invoke death
handling, which can award experience and drop loot in a visible order.
The initial design has no general signal bus. Typed events carry effects to
presentation. Their behavior under correction is covered in [Authoring](Authoring.md).

The proposed default for physics is to expose ordered contact and trigger
results after the step. Decide separately whether any interactions require a
callback during the step.

## Open questions

- Which query and component access syntax works best in practice? Try C#
  references first and compare pointers where they materially help. Keep one
  default for game code.
- What happens to active queries and borrowed component references when
  entities or components are added or removed? Specify this before relying on
  structural changes inside a loop.
- How should continuous input and discrete commands be declared, ordered and
  validated? Both need to replay through the same gameplay path.
