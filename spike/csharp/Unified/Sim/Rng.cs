using System;
using System.Runtime.CompilerServices;
using Unified.Numerics;

namespace Unified.Sim;

/// <summary>
/// Random numbers, integer-only, on SplitMix64's mixing function: keyed rolls (a hash of what a roll names, nothing in
/// the block) and <see cref="RngStream"/>, one stream of plain state.
/// </summary>
public static class Rng
{
    internal const ulong Gamma = 0x9E3779B97F4A7C15;

    /// <summary>SplitMix64's output function: a bijection on ulong with full avalanche.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Mix64(ulong value)
    {
        ulong z = value;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }

    /// <summary>A purpose enum's value as roll bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Bits<TEnum>(TEnum value) where TEnum : unmanaged, Enum => Unsafe.SizeOf<TEnum>() switch
    {
        1 => Unsafe.As<TEnum, byte>(ref value),
        2 => Unsafe.As<TEnum, ushort>(ref value),
        4 => Unsafe.As<TEnum, uint>(ref value),
        _ => Unsafe.As<TEnum, ulong>(ref value),
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong RollBits(ulong seed, uint tick, ulong purpose, ulong key, ulong index)
    {
        ulong bits = Mix64(seed + Gamma);
        bits = Mix64((bits ^ tick) + Gamma);
        bits = Mix64((bits ^ purpose) + Gamma);
        bits = Mix64((bits ^ key) + Gamma);
        return Mix64((bits ^ index) + Gamma);
    }

    /// <summary>
    /// A keyed roll uniform in [0, n) (n > 0) on tick <paramref name="tick"/> of a session with this seed, named by
    /// purpose, key and index: it reads no state, so a view computes the same one. Unbiased (Lemire, rejection).
    /// </summary>
    public static uint RollBelowAt<TPurpose>(ulong seed, uint tick, uint n, TPurpose purpose, ulong key = 0, int index = 0)
        where TPurpose : unmanaged, Enum
    {
        ulong bits = RollBits(seed, tick, Bits(purpose), key, (ulong)index);
        ulong product = (bits >> 32) * n;
        if ((uint)product < n)
        {
            uint threshold = (0 - n) % n;
            while ((uint)product < threshold)
            {
                bits = Mix64(bits + Gamma);
                product = (bits >> 32) * n;
            }
        }
        return (uint)(product >> 32);
    }

    /// <summary>A keyed roll uniform in [0, 1), named like RollBelowAt's.</summary>
    public static FP RollUnitAt<TPurpose>(ulong seed, uint tick, TPurpose purpose, ulong key = 0, int index = 0)
        where TPurpose : unmanaged, Enum =>
        FP.FromUnitBits(RollBits(seed, tick, Bits(purpose), key, (ulong)index));

    /// <summary>
    /// 32 bits for a scripted player: a hash of (seed, slot, the <paramref name="period"/>-tick block tick (>= 1) is
    /// in), so a script holds an input for a block and answers any tick in any order.
    /// </summary>
    public static uint ScriptBits(ulong seed, int slot, uint tick, uint period)
    {
        ulong block = (tick - 1) / period;
        ulong x = seed * Gamma ^ (ulong)(slot + 1) * 0xBF58476D1CE4E5B9 ^ (block + 1) * 0x94D049BB133111EB;
        x ^= x >> 31;
        x *= 0xD6E8FEB86659FD93;
        x ^= x >> 32;
        return (uint)x;
    }
}

/// <summary>One stream of random numbers: its state is the whole of it, plain data for the block.</summary>
public struct RngStream
{
    public ulong State;

    public RngStream(ulong seed) => State = seed;

    /// <summary>The next 64 bits.</summary>
    public ulong Next()
    {
        State += Rng.Gamma;
        return Rng.Mix64(State);
    }

    /// <summary>Uniform in [0, n) (n > 0), unbiased.</summary>
    public uint Below(uint n)
    {
        ulong product = (Next() >> 32) * n;
        if ((uint)product < n)
        {
            uint threshold = (0 - n) % n;
            while ((uint)product < threshold) product = (Next() >> 32) * n;
        }
        return (uint)(product >> 32);
    }
}
