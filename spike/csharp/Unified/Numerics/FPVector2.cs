using System;
using System.Runtime.CompilerServices;

namespace Unified.Numerics;

/// <summary>A 2D vector of <see cref="FP"/>: each operation is the per-component one, x then y.</summary>
public struct FPVector2 : IEquatable<FPVector2>
{
    public FP X;
    public FP Y;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public FPVector2(FP x, FP y)
    {
        X = x;
        Y = y;
    }

    /// <summary>(0, 0).</summary>
    public static FPVector2 Zero => default;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FPVector2 operator +(FPVector2 a, FPVector2 b) => new(a.X + b.X, a.Y + b.Y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FPVector2 operator -(FPVector2 a, FPVector2 b) => new(a.X - b.X, a.Y - b.Y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FPVector2 operator -(FPVector2 a) => new(-a.X, -a.Y);

    /// <summary>Each component plus <paramref name="s"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FPVector2 operator +(FPVector2 a, FP s) => new(a.X + s, a.Y + s);

    /// <summary>Each component minus <paramref name="s"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FPVector2 operator -(FPVector2 a, FP s) => new(a.X - s, a.Y - s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FPVector2 operator *(FPVector2 a, FP s) => new(a.X * s, a.Y * s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FPVector2 operator *(FPVector2 a, int s) => new(a.X * s, a.Y * s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FPVector2 operator /(FPVector2 a, FP s) => new(a.X / s, a.Y / s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(FPVector2 a, FPVector2 b) => a.X == b.X && a.Y == b.Y;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(FPVector2 a, FPVector2 b) => !(a == b);

    public readonly bool Equals(FPVector2 other) => this == other;

    public override readonly bool Equals(object? obj) => obj is FPVector2 other && Equals(other);

    public override readonly int GetHashCode() => HashCode.Combine(X, Y);

    public override readonly string ToString() => $"({X}, {Y})";
}
