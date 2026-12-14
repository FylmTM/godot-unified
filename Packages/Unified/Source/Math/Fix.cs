using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Unified;

/// <summary>Signed fixed point with 16 fractional bits. Arithmetic rounds to nearest, ties away from zero.</summary>
public readonly record struct Fix : IComparable<Fix> {
    internal const int FractionBits = 16;
    public const long Scale = 1L << FractionBits;
    public static Fix Zero => default;
    public static Fix One => new(Scale);
    public long Raw { get; }

    private Fix(long raw) => Raw = raw;

    public static Fix FromRaw(long raw) => new(raw);
    public static Fix FromRatio(long numerator, long denominator) => Divide((Int128)numerator << FractionBits, denominator);
    public static implicit operator Fix(int value) => new((long)value << FractionBits);

    /// <summary>
    /// Round a float from the native solver or a level file to the nearest fixed-point value. The same float bits give
    /// the same result on every peer. Throws for a value that is not finite or does not fit.
    /// </summary>
    public static Fix FromSingle(float value) {
        double scaled = Math.Round((double)value * Scale, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(scaled) || Math.Abs(scaled) >= long.MaxValue) {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Expected a finite value that fits a Fix.");
        }
        return new((long)scaled);
    }

    /// <summary>Discard the fractional part toward zero. Throws when the whole part won't fit.</summary>
    public int ToInt32() => checked((int)(Raw / Scale));

    /// <summary>Convert at a display or native physics boundary. May lose precision.</summary>
    public float ToSingle() => (float)Raw / Scale;
    public override string ToString() => ((decimal)Raw / Scale).ToString(CultureInfo.InvariantCulture);

    public int CompareTo(Fix other) => Raw.CompareTo(other.Raw);
    public static bool operator <(Fix a, Fix b) => a.Raw < b.Raw;
    public static bool operator >(Fix a, Fix b) => a.Raw > b.Raw;
    public static bool operator <=(Fix a, Fix b) => a.Raw <= b.Raw;
    public static bool operator >=(Fix a, Fix b) => a.Raw >= b.Raw;

    public static Fix operator +(Fix a, Fix b) => new(checked(a.Raw + b.Raw));
    public static Fix operator -(Fix a, Fix b) => new(checked(a.Raw - b.Raw));
    public static Fix operator -(Fix value) => new(checked(-value.Raw));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fix operator *(Fix a, Fix b) {
        // Most speeds and step durations fit in 32 raw bits. Their product and rounding bias fit in a long.
        if (a.Raw == unchecked((int)a.Raw) && b.Raw == unchecked((int)b.Raw)) {
            long product = a.Raw * b.Raw;
            long bias = Scale / 2 + (product >> 63);
            return new((product + bias) >> FractionBits);
        }
        return FromProduct((Int128)a.Raw * b.Raw);
    }

    public static Fix operator /(Fix a, Fix b) => FromRatio(a.Raw, b.Raw);

    public static Fix Abs(Fix value) => new(Math.Abs(value.Raw));
    public static Fix Min(Fix a, Fix b) => a.Raw <= b.Raw ? a : b;
    public static Fix Max(Fix a, Fix b) => a.Raw >= b.Raw ? a : b;
    public static Fix Clamp(Fix value, Fix min, Fix max) => new(Math.Clamp(value.Raw, min.Raw, max.Raw));

    /// <summary>Clamp progress to [0, 1] and round the weighted sum once.</summary>
    public static Fix Lerp(Fix start, Fix end, Fix progress) {
        long weight = Math.Clamp(progress.Raw, 0, Scale);
        return FromProduct((Int128)start.Raw * (Scale - weight) + (Int128)end.Raw * weight);
    }

    public static Fix Sqrt(Fix value) {
        ArgumentOutOfRangeException.ThrowIfNegative(value.Raw, nameof(value));
        return Root((UInt128)value.Raw << FractionBits);
    }

    internal static Fix FromProduct(Int128 product) {
        // A signed shift rounds down. At a negative half-step keep the lower integer.
        long bias = product < 0 ? Scale / 2 - 1 : Scale / 2;
        return new(checked((long)((product + bias) >> FractionBits)));
    }

    internal static Fix Divide(Int128 numerator, Int128 denominator) {
        Int128 half = Int128.Abs(denominator) / 2;
        Int128 adjusted = numerator < 0 ? numerator - half : numerator + half;
        return new(checked((long)(adjusted / denominator)));
    }

    internal static Fix Root(UInt128 square) {
        UInt128 root = square <= ulong.MaxValue ? FloorRoot((ulong)square) : FloorRoot(square);
        // The midpoint between root and root + 1 squares to root² + root + 1/4.
        if (square - root * root > root) {
            root++;
        }
        return new(checked((long)root));
    }

    internal static T FloorRoot<T>(T square) where T : IBinaryInteger<T>, IUnsignedNumber<T> {
        if (square == T.Zero) {
            return T.Zero;
        }
        T upper = T.One << (1 + int.CreateChecked(T.Log2(square)) / 2);
        while (true) {
            T next = (upper + square / upper) >> 1;
            if (next >= upper) {
                return upper;
            }
            upper = next;
        }
    }
}
