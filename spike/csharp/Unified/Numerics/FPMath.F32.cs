#if NUMBERS_F32
using System;
using System.Runtime.CompilerServices;

namespace Unified.Numerics;

// The f32 control: dmath's procedures, operation for operation, so the control computes the Odin sim's bits.
public static partial class FPMath
{
    /// <summary>The hardware square root (IEEE-exact).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP Sqrt(FP x) => FP.FromFloat(MathF.Sqrt(x.Value));

    /// <summary>x·x + y·y, in that order.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP LengthSq(FPVector2 v) => v.X * v.X + v.Y * v.Y;

    /// <summary>The length.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FP Length(FPVector2 v) => Sqrt(v.X * v.X + v.Y * v.Y);

    private static readonly FP NormalizeEps = FP.FromDouble(0.0001);

    /// <summary>dmath.normalize2: v scaled to length 1; zero when its length is at most 0.0001.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FPVector2 Normalize(FPVector2 v)
    {
        FP length = Length(v);
        if (length <= NormalizeEps) return default;
        return new(v.X / length, v.Y / length);
    }

    /// <summary>dmath.clamp_length2: v scaled down to length <paramref name="maxLength"/> when it is longer.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FPVector2 ClampLength(FPVector2 v, FP maxLength)
    {
        FP lengthSq = v.X * v.X + v.Y * v.Y;
        if (lengthSq <= maxLength * maxLength) return v;
        FP scale = maxLength / Sqrt(lengthSq);
        return new(v.X * scale, v.Y * scale);
    }

    private const float WholeFrom = 8388608f;
    private const float S0 = 6.2831855f, S1 = -41.341663f, S2 = 81.59255f, S3 = -75.40207f;
    private const float C1 = -19.739208f, C2 = 64.93937f, C3 = -85.44882f, C4 = 59.424343f;

    private static float Round(float x)
    {
        if (!(MathF.Abs(x) < WholeFrom)) return x;
        float whole = (int)x;
        float frac = x - whole;
        if (frac >= 0.5f) return whole + 1;
        if (frac < -0.5f) return whole - 1;
        return whole;
    }

    private static float WrapAngle(float turns)
    {
        if (!(MathF.Abs(turns) < WholeFrom)) return 0;
        float r = turns - (int)turns;
        if (r > 0.5f) return r - 1;
        if (r <= -0.5f) return r + 1;
        return r;
    }

    /// <summary>dmath.sin_cos: the sine and cosine of an angle in turns; exact at every eighth.</summary>
    public static (FP Sin, FP Cos) SinCos(FP turns)
    {
        float r = WrapAngle(turns.Value);
        float quarter = Round(r * 4);
        float f = r - quarter * 0.25f;
        float s, c;
        float eighth = Eighth.Value;
        if (MathF.Abs(f) == 0.125f)
        {
            s = f > 0 ? eighth : -eighth;
            c = eighth;
        }
        else
        {
            float u = f * f;
            s = f * (S0 + u * (S1 + u * (S2 + u * S3)));
            c = 1 + u * (C1 + u * (C2 + u * (C3 + u * C4)));
        }
        return ((int)quarter & 3) switch
        {
            0 => (FP.FromFloat(s), FP.FromFloat(c)),
            1 => (FP.FromFloat(c), FP.FromFloat(0 - s)),
            2 => (FP.FromFloat(0 - s), FP.FromFloat(0 - c)),
            _ => (FP.FromFloat(0 - c), FP.FromFloat(s)),
        };
    }
}
#endif
