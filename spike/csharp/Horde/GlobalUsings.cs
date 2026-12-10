// The game's names for the library's generic types: C# has no associated types, so a game spells its tick, its
// tables and its simulation once, here.
global using Unified.Numerics;
global using Unified.Sim;
global using Tick = Unified.Sim.Tick<Horde.State, Horde.World, Horde.Input, Horde.Hero, Horde.Command>;
global using EnemyTable = Unified.Sim.Table<Horde.Enemy, Unified.Sim.Inline4096<Horde.Enemy>, Unified.Sim.Inline4096<Unified.Sim.Slot>>;
global using BoltTable = Unified.Sim.Table<Horde.Bolt, Unified.Sim.Inline2048<Horde.Bolt>, Unified.Sim.Inline2048<Unified.Sim.Slot>>;
global using BombTable = Unified.Sim.Table<Horde.Bomb, Unified.Sim.Inline128<Horde.Bomb>, Unified.Sim.Inline128<Unified.Sim.Slot>>;
global using BlastTable = Unified.Sim.Table<Horde.Blast, Unified.Sim.Inline128<Horde.Blast>, Unified.Sim.Inline128<Unified.Sim.Slot>>;
global using GemTable = Unified.Sim.Table<Horde.Gem, Unified.Sim.Inline4096<Horde.Gem>, Unified.Sim.Inline4096<Unified.Sim.Slot>>;
global using HordeSim = Unified.Sim.Sim<Horde.Game, Horde.State, Horde.World, Horde.Input, Horde.Hero, Horde.Command>;
global using HordeBench = Unified.Sim.Bench<Horde.Game, Horde.State, Horde.World, Horde.Input, Horde.Hero, Horde.Command>;
