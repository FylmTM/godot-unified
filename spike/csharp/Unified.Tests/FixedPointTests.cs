#if !NUMBERS_F32
using System;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Unified.Numerics;

namespace Unified.Tests;

[TestClass]
public sealed class FixedPointTests
{
    private static double D(FP x) => x.Raw / (double)FP.OneRaw;

    [TestMethod]
    public void ArithmeticRoundsAsDocumented()
    {
        Assert.AreEqual(FP.FromRaw(4), FP.FromRaw(7) * FP.Half); // 3.5 raw units, to nearest, a half up
        Assert.AreEqual(FP.FromRaw(-3), FP.FromRaw(-7) * FP.Half);
        Assert.AreEqual(FP.FromRaw(-4), FP.FromRaw(-9) * FP.Half);
        Assert.AreEqual(FP.FromRaw(21845), FP.One / 3); // toward zero
        Assert.AreEqual(FP.FromRaw(-21845), -FP.One / 3);
        Assert.AreEqual((FP)6, (FP)2 * 3);
        Assert.AreEqual(FP.FromDouble(0.5), FP.Half);
        Assert.AreEqual(7, FP.FromDouble(0.0001).Raw);
        Assert.AreEqual(-3, FP.FromDouble(-3.7).ToIntClamped(-100, 100)); // truncation
        Assert.AreEqual(3, FP.FromDouble(3.7).ToIntClamped(-100, 100));
        Assert.AreEqual(-100, FP.FromDouble(-300).ToIntClamped(-100, 100));
    }

    [TestMethod]
    public void ISqrtIsExactFloor()
    {
        ulong[] edges = [0, 1, 2, 3, 4, 15, 16, 17, (1UL << 32) - 1, 1UL << 32, (1UL << 62) - 1, 1UL << 62, (1UL << 63) - 1, 1UL << 63,
            (ulong)uint.MaxValue * uint.MaxValue - 1, (ulong)uint.MaxValue * uint.MaxValue, ulong.MaxValue - 1, ulong.MaxValue];
        foreach (ulong n in edges) AssertFloorRoot(n);
        for (ulong r = 1; r < 1UL << 31; r = r * 3 + 1)
        {
            AssertFloorRoot(r * r - 1);
            AssertFloorRoot(r * r);
            AssertFloorRoot(r * r + 1);
        }
        var random = new Random(1);
        for (int i = 0; i < 100_000; i++) AssertFloorRoot((ulong)random.NextInt64(long.MaxValue) * 2 + (ulong)(i & 1));
    }

    private static void AssertFloorRoot(ulong n)
    {
        ulong r = FPMath.ISqrt(n);
        Assert.IsTrue((UInt128)r * r <= n && (UInt128)(r + 1) * (r + 1) > n, $"ISqrt({n}) = {r}");
    }

    [TestMethod]
    public void NormalizeAndClampLengthAreAccurate()
    {
        var random = new Random(2);
        for (int i = 0; i < 100_000; i++)
        {
            var v = new FPVector2(FP.FromRaw(random.NextInt64(-(30L << 16), 30L << 16)),
                FP.FromRaw(random.NextInt64(-(30L << 16), 30L << 16)));
            double length = Math.Sqrt(D(v.X) * D(v.X) + D(v.Y) * D(v.Y));
            FPVector2 unit = FPMath.Normalize(v);
            if (length <= 0.0001)
            {
                Assert.AreEqual(FPVector2.Zero, unit);
                continue;
            }
            Assert.AreEqual(1, Math.Sqrt(D(unit.X) * D(unit.X) + D(unit.Y) * D(unit.Y)), 1e-4);
            Assert.AreEqual(D(v.X) / length, D(unit.X), 1e-4);
            FP max = FP.FromDouble(2.24);
            FPVector2 clamped = FPMath.ClampLength(v, max);
            double clampedLength = Math.Sqrt(D(clamped.X) * D(clamped.X) + D(clamped.Y) * D(clamped.Y));
            Assert.IsTrue(clampedLength <= D(max) + 1e-4, $"{v} clamped to {clamped}");
            if (length > D(max)) Assert.AreEqual(D(max), clampedLength, 1e-4);
            else Assert.AreEqual(v, clamped);
        }
        Assert.AreEqual(FPVector2.Zero, FPMath.Normalize(new(FP.FromRaw(4), FP.FromRaw(-3)))); // length 5 raw < eps
    }

    [TestMethod]
    public void NormalizeAndClampLengthAreMirrorSymmetric()
    {
        var random = new Random(5);
        for (int i = 0; i < 100_000; i++)
        {
            var v = new FPVector2(FP.FromRaw(random.NextInt64(-(30L << 16), 30L << 16)),
                FP.FromRaw(random.NextInt64(-(30L << 16), 30L << 16)));
            Assert.AreEqual(-FPMath.Normalize(v), FPMath.Normalize(-v), $"{v}");
            Assert.AreEqual(-FPMath.ClampLength(v, FP.FromDouble(2.24)), FPMath.ClampLength(-v, FP.FromDouble(2.24)), $"{v}");
        }
    }

    [TestMethod]
    public void SinCosIsAccurateAndExactAtEighths()
    {
        for (long raw = -3 * FP.OneRaw; raw <= 3 * FP.OneRaw; raw += 7)
        {
            (FP sin, FP cos) = FPMath.SinCos(FP.FromRaw(raw));
            double turns = raw / (double)FP.OneRaw;
            Assert.AreEqual(Math.Sin(2 * Math.PI * turns), D(sin), 2e-5, $"sin at {turns}");
            Assert.AreEqual(Math.Cos(2 * Math.PI * turns), D(cos), 2e-5, $"cos at {turns}");
        }
        for (int k = -16; k <= 16; k++)
        {
            (FP sin, FP cos) = FPMath.SinCos(FP.FromRaw(k * FP.OneRaw / 8));
            FPVector2 expected = FPMath.Dir8[((k % 8) + 8) % 8];
            Assert.AreEqual(expected, new FPVector2(cos, sin), $"{k}/8 turns");
        }
    }

    /// <summary>
    /// The bits of a fixed sweep of every math operation, pinned: integer arithmetic is the same everywhere, and this is
    /// what a run on another OS, CPU or code generator (JIT, NativeAOT) proves.
    /// </summary>
    [TestMethod]
    public void MathSweepBitsArePinned()
    {
        var bits = new long[4 * 4096];
        int at = 0;
        for (int i = 0; i < 4096; i++)
        {
            FP x = FP.FromRaw((i - 2048) * 1237L);
            FP y = FP.FromRaw((i * 7919L) % (40L << 16) - (20L << 16));
            FPVector2 unit = FPMath.Normalize(new(x, y));
            (FP sin, _) = FPMath.SinCos(x);
            bits[at++] = FPMath.Sqrt(FPMath.Abs(y)).Raw;
            bits[at++] = unit.X.Raw ^ unit.Y.Raw << 20;
            bits[at++] = sin.Raw;
            bits[at++] = (x / FPMath.Max(FPMath.Abs(y), FP.One)).Raw ^ (x * y).Raw << 24;
        }
        ulong hash = XxHash3.HashToUInt64(MemoryMarshal.AsBytes(bits.AsSpan()));
        Assert.AreEqual(0xe7372ec5eb1b8296UL, hash, $"the sweep's bits changed: {hash:x16}");
    }
}
#endif
