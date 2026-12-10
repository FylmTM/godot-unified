#if !NUMBERS_F32
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Unified.Numerics;

/// <summary>
/// The sim's number: fixed point with 16 fraction bits (<see cref="Raw"/> is the value times 2^16), stored in a
/// <see cref="long"/> (Q48.16), or with NUMBERS_FIXED32 in an <see cref="int"/> (Q16.16: half the state, the same
/// arithmetic, every operation on the long <see cref="Raw"/>; a value outside ±32768 wraps when stored). Every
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

#if NUMBERS_FIXED32
    private readonly int _raw;

    /// <summary>The value times 2^16: what the state block, the checksum and a snapshot hold.</summary>
    public long Raw
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _raw;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private FP(long raw)
    {
        Debug.Assert(raw == (int)raw, $"FP: {raw / 65536.0} is outside Q16.16's range");
        _raw = (int)raw;
    }
#else
    /// <summary>The value times 2^16: what the state block, the checksum and a snapshot hold.</summary>
    public readonly long Raw;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private FP(long raw) => Raw = raw;
#endif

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
    /// for a value computed in a tick. Plain arithmetic, so NativeAOT can run a class's initialiser of these at compile
    /// time and read the results as data, with no initialisation check where they are used.
    /// </summary>
    public static FP FromDouble(double value) =>
        new(value >= 0 ? (long)(value * OneRaw + 0.5) : -(long)(-value * OneRaw + 0.5));

    /// <summary>A uniform number in [0, 1) from the top 16 of 64 random bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP FromUnitBits(ulong bits) => new((long)(bits >> (64 - FractionBits)));

    /// <summary>The whole number nearest zero (truncation), clamped to [lo, hi].</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ToIntClamped(int lo, int hi)
    {
        long whole = Raw >= 0 ? Raw >> FractionBits : -(-Raw >> FractionBits); // clamped as integers: no bound wraps
        return (int)Math.Clamp(whole, lo, hi);
    }

    /// <summary>The value as a float: for views, logs and tests only, never back into the sim.</summary>
    public float ToFloat() => Raw / (float)OneRaw;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator +(FP a, FP b) => new(a.Raw + b.Raw);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator -(FP a, FP b) => new(a.Raw - b.Raw);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator -(FP a) => new(-a.Raw);

    /// <summary>The product, rounded to nearest (a half up). |a·b| below 2^31.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP operator *(FP a, FP b) => new((a.Raw * b.Raw + (OneRaw >> 1)) >> FractionBits);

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
