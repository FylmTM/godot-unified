using System;

namespace Horde;

/// <summary>
/// Scripted inputs for the bench and the trace: pure functions of (seed, slot, tick), so any tick can be asked for in
/// any order.
/// </summary>
public static class Script
{
    private const uint Period = 32; // ticks a scripted direction holds
    private const uint IdleOneIn = 6; // one block in this many the scripted hero stands still

    /// <summary>The hero in a slot walks one of 8 directions, drawn again every Period ticks (some blocks standing still).</summary>
    public static Input Input(ulong seed, int slot, uint tick)
    {
        uint bits = Rng.ScriptBits(seed, slot, tick, Period);
        if (bits % IdleOneIn == 0) return default;
        FPVector2 move = FPMath.Dir8[bits / IdleOneIn % 8];
        return new Input { Dx = FPMath.AxisI8(move.X), Dy = FPMath.AxisI8(move.Y) };
    }

    /// <summary>A level-up pick at the start of every Period block, whether or not one is pending.</summary>
    public static void Commands(ulong seed, int slot, uint tick, ref Inputs<Input, Command> inputs)
    {
        if ((tick - 1) % Period != 0) return;
        uint bits = Rng.ScriptBits(seed, slot, tick, Period);
        inputs.AddCommand(slot, Command.Pick((Upgrade)(bits / 7 % 7)));
    }

    private const int BenchHalf = 24; // the bench's population starts spread over a square of twice this

    /// <summary>
    /// The bench's setup: the population held at <paramref name="count"/> (the waves refill to it, the heroes take no
    /// damage and start with every weapon high), pre-spawned over the arena from a fixed stream.
    /// </summary>
    public static void BenchPrepare(ref State state, int count)
    {
        state.BenchHold = (uint)Math.Min(count, Tuning.MaxEnemies);
        var rng = new RngStream((ulong)count);
        for (int i = 0; i < state.BenchHold; i++)
        {
            FP x = (FP)(int)rng.Below(BenchHalf * 200) / 100 - BenchHalf; // whole centimetres
            FP y = (FP)(int)rng.Below(BenchHalf * 200) / 100 - BenchHalf;
            if (!state.Enemies.TrySpawn(out Handle<Enemy> handle)) break;
            EnemyKind kind = Tuning.SpawnKinds[rng.Below((uint)Tuning.SpawnKinds.Length)];
            state.Enemies[handle] = Enemies.Fresh(kind, new(x, y), 0, default);
        }
    }
}
