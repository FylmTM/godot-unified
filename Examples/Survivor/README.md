# Survivor

One to four players hold an arena against waves of grunts, runners and
brutes. Players fire on their own, dash, level up and pick upgrades.
Barrels blast enemies and crates. A fallen player respawns after a few
seconds, and a player who leaves and returns keeps their level. The
match ends when everyone is down. The best wave survived is saved once
a verified match raises it.

## Play

Leave the start circle to begin. Move with WASD and dash with Space.
Pick an upgrade with 1 or 2. A second couch player joins with F3, moves
with the arrow keys, dashes with right Ctrl and picks with 9 or 0. F4
removes them. Escape opens the menu to choose a role and difficulty and
to play solo, host, join or watch. A guest plays the host's difficulty
and record.

## Read

- [Simulation](Simulation) holds the rules. [Game.cs](Simulation/Game.cs)
  runs the tick in order. [Bodies.cs](Simulation/Bodies.cs) is the only
  file that talks to the solver in floats.
- [View](View) draws frames. Crowds use MultiMesh. Crates and barrels
  appear once confirmed, and banners wait for confirmed events.
- [Checks](Checks/Check.cs) cover the level, phases, presence, roles,
  picks, barrels, respawns, contact damage, the record and online roles,
  then run the scenarios: rollback, online play, churn, a late join and
  a committed replay.

## Check

```powershell
dotnet build Examples/Survivor -warnaserror
& $godot --headless --audio-driver Dummy --path Examples/Survivor -- --check
& $godot --headless --audio-driver Dummy --path Examples/Survivor -- --bench
```

Record the replay again with `UNIFIED_BLESS=1` after an intended rules
change, and commit it.
