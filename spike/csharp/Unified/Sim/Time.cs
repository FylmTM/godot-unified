using System;
using System.Runtime.InteropServices;
using Unified.Numerics;

namespace Unified.Sim;

/// <summary>Game time: the ticks the game ran, which stand still while it is paused (a State's Clock).</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct GameTime : IEquatable<GameTime>, IComparable<GameTime>
{
    public readonly uint Value;

    public GameTime(uint value) => Value = value;

    public static GameTime operator +(GameTime time, uint ticks) => new(time.Value + ticks);

    /// <summary>The ticks from b to a.</summary>
    public static uint operator -(GameTime a, GameTime b) => a.Value - b.Value;

    public static bool operator ==(GameTime a, GameTime b) => a.Value == b.Value;

    public static bool operator !=(GameTime a, GameTime b) => a.Value != b.Value;

    public static bool operator <(GameTime a, GameTime b) => a.Value < b.Value;

    public static bool operator >(GameTime a, GameTime b) => a.Value > b.Value;

    public static bool operator <=(GameTime a, GameTime b) => a.Value <= b.Value;

    public static bool operator >=(GameTime a, GameTime b) => a.Value >= b.Value;

    public bool Equals(GameTime other) => Value == other.Value;

    public override bool Equals(object? obj) => obj is GameTime other && Equals(other);

    public override int GetHashCode() => (int)Value;

    public int CompareTo(GameTime other) => Value.CompareTo(other.Value);

    public override string ToString() => Value.ToString();
}

/// <summary>Game time and the co-op pause, in the block: the harness advances Time before every tick unless Paused.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Clock
{
    public GameTime Time;
    public bool Paused;
    private byte _pad0, _pad1, _pad2;
}

/// <summary>
/// A countdown on game time: when it started and the game time it ends, so nothing decrements it and a rollback
/// restores it with the block. The default was never started: done, not running.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct Timer
{
    public GameTime Start;
    public GameTime Target;

    /// <summary>Whether it is running at <paramref name="time"/>: started and not yet at its end.</summary>
    public readonly bool RunningAt(GameTime time) => time < Target;

    /// <summary>Whether it is done at <paramref name="time"/>: at or past its end, or never started.</summary>
    public readonly bool DoneAt(GameTime time) => time >= Target;
}

/// <summary>Conversions between seconds and ticks.</summary>
public static class Ticks
{
    /// <summary>The whole ticks nearest to <paramref name="seconds"/> at <paramref name="tickHz"/> (0 for none).</summary>
    public static uint Of(FP seconds, int tickHz)
    {
        FP scaled = seconds * tickHz + FP.Half;
        if (!(scaled > FP.Zero)) return 0;
        return (uint)scaled.ToIntClamped(0, int.MaxValue);
    }
}
