using System.Runtime.CompilerServices;

namespace Unified.Numerics;

/// <summary>
/// The sim's math on <see cref="FP"/> (dmath's counterpart). This file holds what both number types share; each
/// variant's file (FPMath.Fixed.cs, FPMath.F32.cs) holds sqrt, lengths, normalize and sin/cos, the operations whose
/// best form depends on the representation.
/// </summary>
public static partial class FPMath
{
    /// <summary>The smaller: <paramref name="a"/> when below <paramref name="b"/>, else <paramref name="b"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP Min(FP a, FP b) => a < b ? a : b;

    /// <summary>The larger: <paramref name="a"/> when above <paramref name="b"/>, else <paramref name="b"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP Max(FP a, FP b) => a > b ? a : b;

    /// <summary><paramref name="x"/> limited to [lo, hi] (lo when below it, hi when above).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP Clamp(FP x, FP lo, FP hi) => x < lo ? lo : (hi < x ? hi : x);

    /// <summary>The magnitude.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP Abs(FP x) => x < FP.Zero ? -x : x;

    /// <summary>Each component limited to [lo, hi].</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FPVector2 Clamp(FPVector2 v, FP lo, FP hi) => new(Clamp(v.X, lo, hi), Clamp(v.Y, lo, hi));

    /// <summary>sin and cos of an eighth of a turn: Dir8's diagonal, which SinCos returns exactly there.</summary>
    public static readonly FP Eighth = FP.FromDouble(0.70710677);

    /// <summary>
    /// The 8 compass directions k·45° as unit vectors {cos, sin}, the same values SinCos gives at k/8 turns.
    /// </summary>
    public static readonly FPVector2[] Dir8 =
    [
        new(1, 0),
        new(Eighth, Eighth),
        new(0, 1),
        new(-Eighth, Eighth),
        new(-1, 0),
        new(-Eighth, -Eighth),
        new(0, -1),
        new(Eighth, -Eighth),
    ];

    /// <summary>v turned counter-clockwise by an angle in turns: {x·cos − y·sin, x·sin + y·cos}.</summary>
    public static FPVector2 Rotate2(FPVector2 v, FP turns)
    {
        (FP sin, FP cos) = SinCos(turns);
        return new(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
    }

    /// <summary>An input axis byte as −1..1 (−128 reads as −1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP Axis(sbyte x) => (FP)(x > -127 ? x : -127) / 127;

    /// <summary>Two axis bytes as a stick: each −1..1, its length at most 1.</summary>
    public static FPVector2 Stick(sbyte x, sbyte y) => ClampLength(new(Axis(x), Axis(y)), 1);

    /// <summary>A −1..1 value as an axis byte, rounded half away from zero (the client's side of Axis).</summary>
    public static sbyte AxisI8(FP x) => (sbyte)(x * 127 + (x >= FP.Zero ? FP.Half : -FP.Half)).ToIntClamped(-127, 127);
}
