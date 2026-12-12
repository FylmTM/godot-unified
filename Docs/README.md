# Unified

Unified is a personal toolkit for building cooperative games in C#.
The goal is to write a gameplay rule once, test it locally, and trust the
same rule in multiplayer. Two players trying to pick up one item should
require one rule for who gets it. The session handles late inputs and replays
that rule. The view handles what the players see while the outcome is uncertain.

This directory records the design of the rewrite. The implementation starts
from an empty tree.

## Priorities

1. Make writing, changing, testing and debugging gameplay simple for a solo
   developer or small team. Keep the execution path easy for agents to follow.
2. Make simulation and presentation pleasant to author together. Catch common
   mistakes at compile time. Keep iteration fast.
3. Support different games, from a card game without physics to a busy action
   game. Let real games drive additions. We can change every consumer together.
4. Leave enough time for prediction corrections on the target hardware.
   Measure representative games before investing in optimizations.
5. Allow games to be developed and released without mandatory recurring costs.
   Keep the toolkit maintainable by one person.

## Design notes

- [Gameplay](Gameplay.md) covers components, systems, execution order and communication.
- [Frames and rollback](Frames.md) covers state, session behavior, testing and open storage decisions.
- [Component storage](Storage.md) compares layouts and their consequences for gameplay and rollback.
- [Physics](Physics.md) records solver, query and rollback cases to test when choosing a backend.
- [Authoring and views](Authoring.md) covers assets, the editor, rendering and presentation events.

The working direction is modern C# with close Godot .NET integration and a
simulation that can run headlessly. Godot supplies rendering, audio, UI and
the editor. A future host change can justify revisiting the integration then.
