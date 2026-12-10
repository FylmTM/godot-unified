namespace Horde;

// horde: a 2D co-op horde arena. 1-4 heroes hold out against thousands of enemies with weapons that fire on their
// own: bolts, chain lightning and bombs. The files, by feature: Game (this: the descriptor and the tick), Tuning,
// Input, State, Events, Heroes, Enemies, Weapons, Gems and Script.

/// <summary>The tick's timing zones (the bench's zone pass).</summary>
public enum Zone : byte
{
    Heroes,
    Waves,
    Steer,
    Weapons,
    Deaths,
    Gems,
    Phase,
}

/// <summary>The game, as the harness, the bench and the tests see it.</summary>
public readonly struct Game : IGame<State, World, Input, Hero, Command>
{
    public static string Name => "horde";

    public static int TickHz => Tuning.TickHz;

    public static string[] ZoneNames { get; } = ["heroes", "waves", "steer", "weapons", "deaths", "gems", "phase"];

    public static World CreateWorld() => new();

    /// <summary>One tick: the systems in their order, each group a timing zone.</summary>
    public static void Tick(ref Tick t)
    {
        using (t.Zone(Zone.Heroes))
        {
            Heroes.PlaceNew(ref t);
            Heroes.ApplyCommands(ref t);
            Heroes.Move(ref t);
        }
        using (t.Zone(Zone.Waves))
        {
            Enemies.SpawnWaves(ref t);
        }
        using (t.Zone(Zone.Steer))
        {
            Enemies.BuildGrid(t.World.Grid, ref t.State.Enemies);
            Enemies.Steer(ref t);
            Heroes.Hurt(ref t);
        }
        using (t.Zone(Zone.Weapons))
        {
            Weapons.Fire(ref t);
            Weapons.MoveBolts(ref t);
            Weapons.FlyBombs(ref t);
            Weapons.AgeBlasts(ref t);
        }
        using (t.Zone(Zone.Deaths))
        {
            Enemies.Kill(ref t);
        }
        using (t.Zone(Zone.Gems))
        {
            Gems.Pull(ref t);
            Gems.LevelUp(ref t);
        }
        using (t.Zone(Zone.Phase))
        {
            Heroes.RespawnDowned(ref t);
            Heroes.AdvancePhase(ref t);
        }
    }

    public static Input ScriptedInput(ulong seed, int slot, uint tick) => Script.Input(seed, slot, tick);

    public static void ScriptedCommands(ulong seed, int slot, uint tick, ref Inputs<Input, Command> inputs) =>
        Script.Commands(seed, slot, tick, ref inputs);

    public static void BenchPrepare(ref State state, World world, int count) => Script.BenchPrepare(ref state, count);
}
