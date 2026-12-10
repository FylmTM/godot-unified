#if NUMBERS_F32
using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Unified.Numerics;

/// <summary>
/// The f32 control (README.md, Numbers): the same API as the fixed-point FP over a hardware <see cref="float"/>,
/// computing what the Odin sim computes, operation for operation (+ − × ÷ and sqrt, never fused). It measures what
/// C# costs apart from what fixed point costs, and its checksums match the Odin horde's bit for bit. Not a
/// determinism proposal: nothing here proves another runtime or CPU gives the same bits.
/// </summary>
public readonly struct FP : IEquatable<FP>, IComparable<FP>
{
    /// <summary>The number.</summary>
    public readonly float Value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private FP(float value) => Value = value;

    /// <summary>0.</summary>
    public static FP Zero => default;

    /// <summary>1.</summary>
    public static FP One => new(1f);

    /// <summary>0.5.</summary>
    public static FP Half => new(0.5f);

    /// <summary>The number whose float value is <paramref name="value"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP FromFloat(float value) => new(value);

    /// <summary>A whole number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator FP(int value) => new(value);

    /// <summary>The nearest float to a constant (as an Odin `f32(x)` constant).</summary>
    public static FP FromDouble(double value) => new((float)value);

    /// <summary>A uniform number in [0, 1) from the top 24 of 64 random bits (sim.roll_f32's).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP FromUnitBits(ulong bits) => new((bits >> 40) * (1.0f / 16777216.0f));

    /// <summary>dmath.to_i32_clamped: truncation toward zero, clamped to [lo, hi]; NaN gives lo.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ToIntClamped(int lo, int hi)
    {
        if (!(Value > lo)) return lo;
        if (Value >= hi) return hi;
        return (int)Value;
    }

    /// <summary>The value as a float.</summary>
    public float ToFloat() => Value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator +(FP a, FP b) => new(a.Value + b.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator -(FP a, FP b) => new(a.Value - b.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator -(FP a) => new(-a.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator *(FP a, FP b) => new(a.Value * b.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator *(FP a, int b) => new(a.Value * b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator *(int a, FP b) => new(a * b.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator /(FP a, FP b) => new(a.Value / b.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator /(FP a, int b) => new(a.Value / b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(FP a, FP b) => a.Value == b.Value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(FP a, FP b) => a.Value != b.Value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <(FP a, FP b) => a.Value < b.Value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >(FP a, FP b) => a.Value > b.Value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <=(FP a, FP b) => a.Value <= b.Value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >=(FP a, FP b) => a.Value >= b.Value;

    public bool Equals(FP other) => Value.Equals(other.Value);

    public override bool Equals(object? obj) => obj is FP other && Equals(other);

    public override int GetHashCode() => Value.GetHashCode();

    public int CompareTo(FP other) => Value.CompareTo(other.Value);

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}
#endif
