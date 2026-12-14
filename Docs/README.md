# Unified

Write the rules of a co-op game in C#. Run them in a test, a Godot scene
or a server. A match remembers the state needed to replay a tick when an
input arrives late. Views choose which results to show immediately.

**[Walk through a game](Walkthrough.md)** from a disputed pickup to a
recorded network match. To start a new project, use the
[Godot template](Authoring.md#start-a-new-game).

## Run it

Use the pinned .NET 11 SDK. The first example runs without Godot.

```sh
dotnet run --project Tests/Toy -c Release -- --trace
dotnet build Examples/Minimal
```

Open `Examples/Minimal/project.godot` with Godot 4.8 stable .NET.
WASD controls Mint, arrows control Coral and R restarts the match.
The action games use 64 ticks per second. Deckbuilder advances one
round per tick.

| Example | What to try | What to read |
|---|---|---|
| [Minimal](../Examples/Minimal) | Race to five shards with six ticks of delay | [Update](../Examples/Minimal/Simulation/Game.cs) and [PilotView](../Examples/Minimal/View/PilotView.cs) |
| [Beacon](../Examples/Beacon) | Defend a crystal solo. Press F2 to host, join or watch a room | [Rules and combat](../Examples/Beacon/Simulation/Battle.cs) and [launch modes](../Examples/Beacon/View/Launch.cs) |
| [Deckbuilder](../Examples/Deckbuilder) | Click two cards, resolve with Enter, save with F5 and restore with F9 | [Commands and previews](../Examples/Deckbuilder/Simulation/Encounter.cs) |
| [Horde](../Examples/Horde) | Use Tab to switch between swarm and maze pursuit | [Crowd movement](../Examples/Horde/Simulation) |
| [Playground](../Examples/Playground) | Select stacks, gates or the obstacle course with 1, 2 or 3 | [Physics setup](Physics.md) and [character movement](../Examples/Playground/Simulation/Course.cs) |
| [Survivor](../Examples/Survivor) | Hold an arena against waves with up to four players. Escape opens the menu to host or join | [Rules](../Examples/Survivor/Simulation/Game.cs), [scenario checks](../Examples/Survivor/Checks/Check.cs) and [cautious views](../Examples/Survivor/View/Stage.cs) |

## Where to make a change

- **Game rules** live in `Simulation/`. Start with [gameplay](Gameplay.md),
  [typed state](State.md) and [arithmetic](Arithmetic.md). Use
  [components](Storage.md) for variable sets of data or physics bodies.
- **Presentation** lives in `View/`. The [Godot host](Views.md) drives
  a single match. Use [resources and scenes](Authoring.md) for editable
  settings and visuals.
- **Simulation and services** live in [Packages](../Packages).
  [Frames](Frames.md) explain prediction and rollback.
  [Networking](Networking.md) covers trusted direct connections, rejoin,
  spectators and recordings. [Physics](Physics.md) is optional.

## Verify it

In PowerShell 7.2+, `./Tests/Check.ps1` runs the core and Beacon in
separate processes with managed CPU intrinsics enabled and disabled.
For the complete local suite supply the path to the Godot .NET console
executable and install the [native prerequisites](Physics.md).

```powershell
./Tests/Check.ps1 -Godot $godot -Physics
```

This adds all six headless games, separate TCP and UDP rooms with a
disconnect and replay, and solver checks. Add `-Bench` for short
measurements. Test exports separately on each target. See the
[export checks](Authoring.md#export-checks).
