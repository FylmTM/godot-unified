#if !NUMBERS_F32
using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Unified.Numerics;

/// <summary>
/// The sim's number: Q48.16 fixed point in a <see cref="long"/> (<see cref="Raw"/> is the value times 2^16). Every
/// operation is integer arithmetic, so the same inputs give the same bits on every CPU, runtime and code generator
/// (JIT tiers, ReadyToRun, NativeAOT, Mono): determinism holds by construction, with nothing for a compiler to fuse
/// or reorder. Overflow wraps silently, like <see cref="long"/>: the sim keeps its values far below the limits each
/// operation names.
/// </summary>
public readonly struct FP : IEquatable<FP>, IComparable<FP>
{
    /// <summary>Bits after the point: the resolution is 2^-16 (about 1.5e-5).</summary>
    public const int FractionBits = 16;

    /// <summary>The raw value of 1.</summary>
    public const long OneRaw = 1L << FractionBits;

    /// <summary>The value times 2^16: what the state block, the checksum and a snapshot hold.</summary>
    public readonly long Raw;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private FP(long raw) => Raw = raw;

    /// <summary>0.</summary>
    public static FP Zero => default;

    /// <summary>1.</summary>
    public static FP One => new(OneRaw);

    /// <summary>0.5.</summary>
    public static FP Half => new(OneRaw >> 1);

    /// <summary>The number whose raw value is <paramref name="raw"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP FromRaw(long raw) => new(raw);

    /// <summary>A whole number, exactly.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator FP(int value) => new((long)value << FractionBits);

    /// <summary>
    /// The nearest number to a constant (a half rounds away from zero). For tuning constants, initialised once:
    /// scaling by 2^16 is exact in a double and the rounding is IEEE's, so every platform gets the same raw value. Never
    /// for a value computed in a tick.
    /// </summary>
    public static FP FromDouble(double value) =>
        new((long)Math.Round(value * OneRaw, MidpointRounding.AwayFromZero));

    /// <summary>A uniform number in [0, 1) from the top 16 of 64 random bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP FromUnitBits(ulong bits) => new((long)(bits >> (64 - FractionBits)));

    /// <summary>The whole number nearest zero (truncation), clamped to [lo, hi].</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ToIntClamped(int lo, int hi)
    {
        if (this <= lo) return lo;
        if (this >= hi) return hi;
        return (int)(Raw >= 0 ? Raw >> FractionBits : -(-Raw >> FractionBits));
    }

    /// <summary>The value as a float: for views, logs and tests only, never back into the sim.</summary>
    public float ToFloat() => Raw / (float)OneRaw;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator +(FP a, FP b) => new(a.Raw + b.Raw);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator -(FP a, FP b) => new(a.Raw - b.Raw);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator -(FP a) => new(-a.Raw);

    /// <summary>The product, rounded toward negative infinity. |a·b| below 2^31.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator *(FP a, FP b) => new((a.Raw * b.Raw) >> FractionBits);

    /// <summary>The product with a whole number, exactly.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator *(FP a, int b) => new(a.Raw * b);

    /// <summary>The product with a whole number, exactly.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator *(int a, FP b) => new(a * b.Raw);

    /// <summary>The quotient, rounded toward zero. |a| below 2^31; b nonzero (a zero b throws, on every platform alike).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator /(FP a, FP b) => new((a.Raw << FractionBits) / b.Raw);

    /// <summary>The quotient by a whole number, rounded toward zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator /(FP a, int b) => new(a.Raw / b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(FP a, FP b) => a.Raw == b.Raw;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(FP a, FP b) => a.Raw != b.Raw;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <(FP a, FP b) => a.Raw < b.Raw;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >(FP a, FP b) => a.Raw > b.Raw;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <=(FP a, FP b) => a.Raw <= b.Raw;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >=(FP a, FP b) => a.Raw >= b.Raw;

    public bool Equals(FP other) => Raw == other.Raw;

    public override bool Equals(object? obj) => obj is FP other && Equals(other);

    public override int GetHashCode() => Raw.GetHashCode();

    public int CompareTo(FP other) => Raw.CompareTo(other.Raw);

    public override string ToString() => ToFloat().ToString(CultureInfo.InvariantCulture);
}
#endif
