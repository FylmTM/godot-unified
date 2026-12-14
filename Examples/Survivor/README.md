# Survivor

One to four players hold an arena against waves of grunts, runners and
brutes. Players fire on their own, dash, level up and pick upgrades.
Barrels blast enemies and crates. A fallen player respawns after a few
seconds, and a player who leaves and returns keeps their level. The
match ends when everyone is down. The best wave survived is saved once
a verified match raises it.

## Play

Leave the start circle to begin. Move with WASD or the left stick, dash
with Space or pad A and pick an upgrade with 1 and 2 or pad X and Y. A
second couch player joins with F3, moves with the arrow keys or a second
pad, dashes with right Ctrl and picks with 9 or 0. F4 removes them.
Escape or Start opens the menu to choose a role and difficulty and to
play solo, host, join or watch. A guest plays the host's difficulty and
record.

Picks travel as orders in the input, so two presses in one tick both
count, in order. In a debug build F2 opens the dev orders: XP, the next
wave and spawns. A debug host allows them through its Setup. A shipped
host ignores them, including from a debug guest.

Events play effects, synthesized sounds, camera shake and pad rumble as
soon as they are predicted. Banners and the match-over panel wait for
confirmation.

## Read

- [Simulation](Simulation) holds the rules. [Game.cs](Simulation/Game.cs)
  runs the tick in order. [Bodies.cs](Simulation/Bodies.cs) is the only
  file that talks to the solver in floats.
- [View](View) draws frames. Crowds use MultiMesh. Crates and barrels
  appear once confirmed, and banners wait for confirmed events.
- [Checks](Checks/Check.cs) cover the level, phases, presence, roles,
  picks, barrels and their blast, respawns, contact damage, gems and XP,
  Hard, dev orders, the record, hosting again and online roles. Each
  driven check verifies rollback on every tick. Then the scenarios run:
  rollback, a full online room, churn, a late join and a committed
  replay.

## Check

```powershell
dotnet build Examples/Survivor -warnaserror
& $godot --headless --audio-driver Dummy --path Examples/Survivor -- --check
& $godot --headless --audio-driver Dummy --path Examples/Survivor -- --bench
```

Record the replay again with `UNIFIED_BLESS=1` after an intended rules
change, and commit it.
