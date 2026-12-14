# Unified

Unified is a personal toolkit for building cooperative games in C#.
The goal is to write a gameplay rule once, test it locally, and trust the
same rule in multiplayer. Two players trying to pick up one item should
require one rule for who gets it. The session handles late inputs and replays
that rule. The view handles what the players see while the outcome is uncertain.

This directory records the design of Unified v2.

## Running the first game

With the .NET 11 SDK, run `dotnet run --project Tests/Toy -c Release`.
Start with [the race](../Tests/Toy/ShardRace.cs) and
[its correction test](../Tests/Toy/Program.cs). A wrong input prediction
gives a shard to the wrong player. The [session](Frames.md) corrects the earlier result and
verifies the winner. The test drives it directly without a transport.

See [local development](Authoring.md#developing-a-game-alongside-unified)
to build a separate game against a checkout.

## Playing in Godot

Build `dotnet build Examples/Minimal` and run the project with Godot 4.8
stable .NET. Move with WASD and the arrow keys. Press R to restart.
First to five shards wins. Both players are local. The [host](../Examples/Minimal/View/Main.cs)
delays the second player's inputs by six ticks to demonstrate prediction.
Mint moves on prediction. Coral, the reward and the HUD wait for confirmation.

Try [Beacon](Networking.md) for a 3D game that also runs in two processes
with a local server. It uses typed tables, fixed-point movement, an animated
companion, predicted attacks and a recorded replay.

Build `dotnet build Examples/Playground` to try [physics](Physics.md).
Select the stack or gates with 1 or 2. Space launches the ball, L toggles
eight ticks of input delay, P pauses, period steps and R restarts.

Build `dotnet build Examples/Deckbuilder` to play one cooperative card
encounter. Choose cards with A/S/D and J/K/L or click them. Select again
to pass. Enter resolves a round. Delay P2 to see the predicted outcome
before the second player's card arrives. R restarts.

Build `dotnet build Examples/Horde` for the 2D crowd example. Move with
WASD and the arrows. Keep moving to trigger the pulse and cross every
half second. The target and duration come from a Godot resource.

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

The [packages](../Packages) keep C# in `Source/` and the optional physics
adapter in [Native/](../Packages/Unified.Physics/Native). Games in separate
repositories can import [Unified.props](../Unified.props) to use the same
projects as the examples.

Each Godot example keeps gameplay in `Simulation/`, scenes and presentation
in `View/`, and headless checks in `Checks/` or the game's console host.
Start with the [Minimal rules](../Examples/Minimal/Simulation/Game.cs),
then follow a pickup through the [host](../Examples/Minimal/View/Main.cs)
and the [late input check](../Examples/Minimal/Checks/CheckRace.cs).

| Project | What it should demonstrate or test |
|---|---|
| `Tests/Toy` | Fast headless checks of gameplay, commands, events, rollback and replay |
| `Tests/Benchmarks` | Repeatable movement, turnover, checkpoint and correction workloads |
| `Tests/Physics` | Contacts, triggers, spatial queries, grips, terrain, parallel execution and replay |
| `Examples/Minimal` | A small 3D Godot game with two local players and delayed input |
| `Examples/Deckbuilder` | A UI-driven cooperative card encounter using commands without a physics world |
| `Examples/Horde` | A 2D crowd game with a repeatable headless performance workload |
| `Examples/Playground` | Two physics scenes with delayed input, pause and single stepping |
| `Examples/Beacon` | A cooperative 3D defense game with a dedicated local server and replays |

Keep the examples small, playable and easy to read. Add the other projects
as their workloads become useful. Reuse headless test scenarios across games.

## Design notes

- [Gameplay](Gameplay.md) covers components, systems, execution order and communication.
- [Game-owned state](State.md) covers typed tables, lifetimes and handle reuse.
- [Arithmetic](Arithmetic.md) explains fixed point, exact units and compiler checks.
- [Networking](Networking.md) runs two clients and records their game.
- [Drawing a corrected game](Views.md) covers timelines, smoothing and teleports.
- [Frames and rollback](Frames.md) covers state, session behavior, testing and open storage decisions.
- [Component storage](Storage.md) compares layouts and their consequences for gameplay and rollback.
- [Physics](Physics.md) covers the optional solver, queries, rollback and build requirements.
- [Authoring and views](Authoring.md) covers assets, the editor, rendering and presentation events.

The working direction is modern C# with close Godot .NET integration and a
simulation that can run headlessly. Godot supplies rendering, audio, UI and
the editor. A future host change can justify revisiting the integration then.
