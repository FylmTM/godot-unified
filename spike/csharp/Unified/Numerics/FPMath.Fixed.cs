#if !NUMBERS_F32
using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Unified.Numerics;

// Fixed point: lengths are taken from the raw squares (Q32) before any rounding, so a short vector keeps its
// precision, and each division is a single 64-bit one. Vector components stay below 32768 in magnitude (raw below
// 2^31), so a sum of raw squares fits a ulong and every intermediate here fits a long.
public static partial class FPMath
{
    /// <summary>The square root (0 for x <= 0), rounded down to the resolution.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP Sqrt(FP x) => x.Raw <= 0 ? FP.Zero : FP.FromRaw((long)ISqrt((ulong)x.Raw << FP.FractionBits));

    /// <summary>
    /// ⌊√n⌋ for every n, exactly. The hardware double sqrt gives an estimate within one of it and the two loops
    /// settle it on the integer answer, so the result never depends on how a platform rounds: deterministic by
    /// construction, and about as fast as the hardware sqrt itself.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ISqrt(ulong n)
    {
        // The estimate is at most 2^32 (ulong to double and the cast back are defined for every n on every
        // platform); held below 2^32 so the squares below can't wrap.
        ulong r = Math.Min((ulong)Math.Sqrt(n), uint.MaxValue);
        while (r * r > n) r--;
        while (r < uint.MaxValue && (r + 1) * (r + 1) <= n) r++;
        return r;
    }

    /// <summary>x² + y², from the raw squares, rounded down once.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP LengthSq(FPVector2 v)
    {
        long x = v.X.Raw, y = v.Y.Raw;
        return FP.FromRaw((x * x + y * y) >> FP.FractionBits);
    }

    /// <summary>The length.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP Length(FPVector2 v)
    {
        long x = v.X.Raw, y = v.Y.Raw;
        return FP.FromRaw((long)ISqrt((ulong)(x * x) + (ulong)(y * y)));
    }

    // Added before a >> 32: to nearest, so a vector and its mirror image scale to mirror images (no drift toward -x).
    private const long Round32 = 1L << 31;

    private const long NormalizeEpsRaw = 7; // 0.0001, rounded

    /// <summary>v scaled to length 1; zero when its length is at most 0.0001.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FPVector2 Normalize(FPVector2 v)
    {
        long x = v.X.Raw, y = v.Y.Raw;
        ulong lengthSq = (ulong)(x * x) + (ulong)(y * y); // Q32
        if (lengthSq <= NormalizeEpsRaw * NormalizeEpsRaw) return default;
        // The root at s more bits than Q16 where the square has room (s <= 14 keeps 2^(48+s) a long): a short
        // vector's length is then as precise as a long one's, not floored to 1/65536.
        int s = Math.Min(14, (BitOperations.LeadingZeroCount(lengthSq) - 1) >> 1);
        long length = (long)ISqrt(lengthSq << (2 * s)); // Q(16+s)
        long inverse = (1L << (48 + s)) / length; // 1/length in Q32; |x| <= length keeps x * inverse within 2^48
        return new(FP.FromRaw((x * inverse + Round32) >> 32), FP.FromRaw((y * inverse + Round32) >> 32));
    }

    /// <summary>v scaled down to length <paramref name="maxLength"/> (positive) when it is longer.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FPVector2 ClampLength(FPVector2 v, FP maxLength)
    {
        long x = v.X.Raw, y = v.Y.Raw, max = maxLength.Raw;
        ulong lengthSq = (ulong)(x * x) + (ulong)(y * y);
        if (lengthSq <= (ulong)(max * max)) return v;
        long length = (long)ISqrt(lengthSq); // above max, so above 0
        long scale = (max << 32) / length; // max/length in Q32; |x| <= length keeps x * scale within max << 32
        return new(FP.FromRaw((x * scale + Round32) >> 32), FP.FromRaw((y * scale + Round32) >> 32));
    }

    // sin(2π f) = f·S(f²) and cos(2π f) = 1 + f²·C(f²) on |f| <= 1/8 (dmath's minimax coefficients), evaluated in
    // Q30 so the polynomial's own error (about 1e-7) stays far below the result's resolution.
    private const int Q = 30;
    // Each rounded to Q30 at compile time (the cast is a constant expression), so they are immediates in the code.
    private const long S0 = (long)(6.2831855 * (1L << Q) + 0.5), S1 = -(long)(41.341663 * (1L << Q) + 0.5);
    private const long S2 = (long)(81.59255 * (1L << Q) + 0.5), S3 = -(long)(75.40207 * (1L << Q) + 0.5);
    private const long C1 = -(long)(19.739208 * (1L << Q) + 0.5), C2 = (long)(64.93937 * (1L << Q) + 0.5);
    private const long C3 = -(long)(85.44882 * (1L << Q) + 0.5), C4 = (long)(59.424343 * (1L << Q) + 0.5);

    /// <summary>
    /// The sine and cosine of an angle in turns (1 is a full circle), within 2e-5 of the true values. Exact at every
    /// eighth of a turn: SinCos(k/8) is Dir8[k].
    /// </summary>
    public static (FP Sin, FP Cos) SinCos(FP turns)
    {
        const long quarterRaw = FP.OneRaw / 4, eighthRaw = FP.OneRaw / 8;
        long r = turns.Raw & (FP.OneRaw - 1); // the turn's fraction, [0, 1)
        if (r > FP.OneRaw / 2) r -= FP.OneRaw; // (-1/2, 1/2]
        long quarter = (r + eighthRaw) >> 14; // the nearest quarter turn, a half up: -2..2
        long f = r - quarter * quarterRaw; // [-1/8, 1/8)
        FP s, c;
        if (f == -eighthRaw)
        {
            s = -Eighth;
            c = Eighth;
        }
        else
        {
            long f30 = f << (Q - FP.FractionBits);
            long u = (f30 * f30) >> Q;
            long sp = S2 + ((u * S3) >> Q);
            sp = S1 + ((u * sp) >> Q);
            sp = S0 + ((u * sp) >> Q);
            long cp = C3 + ((u * C4) >> Q);
            cp = C2 + ((u * cp) >> Q);
            cp = C1 + ((u * cp) >> Q);
            const long half = 1L << (Q - FP.FractionBits - 1);
            s = FP.FromRaw((((f30 * sp) >> Q) + half) >> (Q - FP.FractionBits));
            c = FP.FromRaw((((1L << Q) + ((u * cp) >> Q)) + half) >> (Q - FP.FractionBits));
        }
        return (quarter & 3) switch
        {
            0 => (s, c),
            1 => (c, -s),
            2 => (-s, -c),
            _ => (-c, s),
        };
    }
}
#endif
