# Unified

Unified is a personal toolkit for building cooperative games in C#.
The goal is to write a gameplay rule once, test it locally, and trust the
same rule in multiplayer. Two players trying to pick up one item should
require one rule for who gets it. The session handles late inputs and replays
that rule. The view handles what the players see while the outcome is uncertain.

This directory records the design of Unified v2.

## Running the first game

With the .NET 10 SDK, run `dotnet run --project Tests/Toy -c Release`.
Start with [the race](../Tests/Toy/ShardRace.cs) and
[its correction test](../Tests/Toy/Program.cs). A wrong input prediction
gives a shard to the wrong player. The test restores the saved frame and
replays the same rules against corrected input. The game supplies inputs
and collects events directly. There is no network session yet.

See [local development](Authoring.md#developing-a-game-alongside-unified)
to build a separate game against a checkout.

## Priorities

1. Make writing, changing, testing and debugging gameplay simple for a solo
   developer or small team. Keep the execution path easy for agents to follow.
2. Make simulation and presentation pleasant to author together. Catch common
   mistakes at compile time. Keep iteration fast.
3. Support different games, from a card game without physics to a busy action
   game. Let real games drive additions. We can change every consumer together.
4. Budget for prediction corrections on the target hardware. Measure
   complete corrections, allocations and build times on representative games.
5. Allow games to be developed and released without mandatory recurring costs.
   Keep the toolkit maintainable by one person.

## Projects

The library and its examples live here. Develop full games in separate
repositories. A game should be able to add Unified as a dependency and
use the same public APIs as the examples. The library must build and run
its tests independently of any external game.

| Planned project | What it should demonstrate or test |
|---|---|
| `Tests/Toy` | Fast headless checks of gameplay, commands, events, rollback and replay |
| `Examples/Minimal` | A complete small 3D Godot game with input, entity views and multiplayer |
| `Examples/Deckbuilder` | A UI-driven cooperative card encounter using commands without a physics world |
| `Examples/Horde` | A 2D crowd game with a repeatable headless performance workload |
| `Tools/Playground` | Selectable physics scenes for testing interactions and corrections |

Keep the examples small, playable and easy to read. Start with Toy and
add Minimal when connecting Godot. Add the other projects as their
workloads become useful. Reuse headless test scenarios across games.

## Design notes

- [Gameplay](Gameplay.md) covers components, systems, execution order and communication.
- [Frames and rollback](Frames.md) covers state, session behavior, testing and open storage decisions.
- [Component storage](Storage.md) compares layouts and their consequences for gameplay and rollback.
- [Physics](Physics.md) records solver, query and rollback cases to test when choosing a backend.
- [Authoring and views](Authoring.md) covers assets, the editor, rendering and presentation events.

The working direction is modern C# with close Godot .NET integration and a
simulation that can run headlessly. Godot supplies rendering, audio, UI and
the editor. A future host change can justify revisiting the integration then.
