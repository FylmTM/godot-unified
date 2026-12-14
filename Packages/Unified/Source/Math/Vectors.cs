using System.Runtime.CompilerServices;

namespace Unified;

public readonly record struct Fix2(Fix X, Fix Y) {
    public static Fix2 Zero => default;
    public static Fix2 operator +(Fix2 a, Fix2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Fix2 operator -(Fix2 a, Fix2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Fix2 operator -(Fix2 value) => new(-value.X, -value.Y);
    public static Fix2 operator *(Fix2 value, Fix scale) => new(value.X * scale, value.Y * scale);
    public static Fix2 operator *(Fix scale, Fix2 value) => value * scale;
    public static Fix2 operator /(Fix2 value, Fix scale) => new(value.X / scale, value.Y / scale);

    public static Fix2 Lerp(Fix2 start, Fix2 end, Fix progress) =>
        new(Fix.Lerp(start.X, end.X, progress), Fix.Lerp(start.Y, end.Y, progress));

    public static Fix Dot(Fix2 a, Fix2 b) =>
        Fix.FromProduct(checked((Int128)a.X.Raw * b.X.Raw + (Int128)a.Y.Raw * b.Y.Raw));

    public Fix LengthSquared() => Dot(this, this);
    public Fix Length() => Fix.Root(Square);

    /// <summary>A unit direction, or zero for a zero vector.</summary>
    public Fix2 Normalized() {
        var magnitude = new Magnitude(Square);
        return new(magnitude.Normalize(X), magnitude.Normalize(Y));
    }

    /// <summary>Inclusive distance test on the stored coordinates, before any rounding.</summary>
    public bool IsWithin(Fix2 other, Fix radius) => Magnitude.IsWithin(X, other.X, Y, other.Y, default, default, radius);
    private UInt128 Square => Magnitude.Square(X) + Magnitude.Square(Y);
}

public readonly record struct Fix3(Fix X, Fix Y, Fix Z) {
    public static Fix3 Zero => default;

    /// <summary>Round a solver or level position to fixed point, component by component, as <see cref="Fix.FromSingle"/>.</summary>
    public static Fix3 FromVector3(System.Numerics.Vector3 value) =>
        new(Fix.FromSingle(value.X), Fix.FromSingle(value.Y), Fix.FromSingle(value.Z));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fix3 operator +(Fix3 a, Fix3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Fix3 operator -(Fix3 a, Fix3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Fix3 operator -(Fix3 value) => new(-value.X, -value.Y, -value.Z);
    public static Fix3 operator *(Fix3 value, Fix scale) => new(value.X * scale, value.Y * scale, value.Z * scale);
    public static Fix3 operator *(Fix scale, Fix3 value) => value * scale;
    public static Fix3 operator /(Fix3 value, Fix scale) => new(value.X / scale, value.Y / scale, value.Z / scale);

    public static Fix3 Lerp(Fix3 start, Fix3 end, Fix progress) =>
        new(Fix.Lerp(start.X, end.X, progress), Fix.Lerp(start.Y, end.Y, progress), Fix.Lerp(start.Z, end.Z, progress));

    public static Fix Dot(Fix3 a, Fix3 b) =>
        Fix.FromProduct(checked((Int128)a.X.Raw * b.X.Raw + (Int128)a.Y.Raw * b.Y.Raw + (Int128)a.Z.Raw * b.Z.Raw));

    public Fix LengthSquared() => Dot(this, this);
    public Fix Length() => Fix.Root(Square);

    /// <summary>A unit direction, or zero for a zero vector.</summary>
    public Fix3 Normalized() {
        var magnitude = new Magnitude(Square);
        return new(magnitude.Normalize(X), magnitude.Normalize(Y), magnitude.Normalize(Z));
    }

    /// <summary>Inclusive distance test on the stored coordinates, before any rounding.</summary>
    public bool IsWithin(Fix3 other, Fix radius) => Magnitude.IsWithin(X, other.X, Y, other.Y, Z, other.Z, radius);
    private UInt128 Square => Magnitude.Square(X) + Magnitude.Square(Y) + Magnitude.Square(Z);
}

internal readonly struct Magnitude {
    private readonly ulong _length;
    private readonly int _shift;

    internal Magnitude(UInt128 squared) {
        if (squared <= ulong.MaxValue) {
            // Fill unused bits in pairs so even a one-unit input retains precision through the root.
            ulong small = (ulong)squared;
            int extra = (int)ulong.LeadingZeroCount(small) / 2;
            _length = Fix.FloorRoot(small << (2 * extra));
            _shift = Fix.FractionBits + extra;
        } else {
            _length = (ulong)Fix.FloorRoot(squared);
            _shift = Fix.FractionBits;
        }
    }

    internal Fix Normalize(Fix axis) {
        if (_length == 0) {
            return default;
        }
        if (_length <= uint.MaxValue) {
            // After scaling, each component before the division has at most 32 + 16 significant bits.
            long numerator = axis.Raw << _shift;
            long half = (long)_length / 2;
            return Fix.FromRaw((numerator >= 0 ? numerator + half : numerator - half) / (long)_length);
        }
        return Fix.Divide((Int128)axis.Raw << _shift, _length);
    }

    internal static UInt128 Square(Fix axis) => (UInt128)((Int128)axis.Raw * axis.Raw);

    internal static bool IsWithin(Fix x, Fix otherX, Fix y, Fix otherY, Fix z, Fix otherZ, Fix radius) {
        ArgumentOutOfRangeException.ThrowIfNegative(radius.Raw, nameof(radius));
        // Subtract in wide coordinates. Rejecting a single large axis bounds the sum of three squares.
        Int128 dx = (Int128)x.Raw - otherX.Raw;
        Int128 dy = (Int128)y.Raw - otherY.Raw;
        Int128 dz = (Int128)z.Raw - otherZ.Raw;
        if (Int128.Abs(dx) > radius.Raw || Int128.Abs(dy) > radius.Raw || Int128.Abs(dz) > radius.Raw) {
            return false;
        }
        return (UInt128)(dx * dx) + (UInt128)(dy * dy) + (UInt128)(dz * dz) <= Square(radius);
    }
}
