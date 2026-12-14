namespace Unified;

/// <summary>A deterministic, mutable SplitMix64 sequence. Store it in frame state and advance it by reference.</summary>
public struct RandomStream(ulong seed) {
    private ulong _state = seed;

    /// <summary>Derive a sequence from a stable gameplay key without consuming another sequence.</summary>
    public static RandomStream For(ulong seed, ulong key) => new(Mix(seed ^ Mix(key)));

    private static ulong Mix(ulong value) {
        unchecked {
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }
    }

    public ulong NextUInt64() {
        _state = unchecked(_state + 0x9E3779B97F4A7C15UL);
        return Mix(_state);
    }

    public int Next(int exclusiveMax) => Next(0, exclusiveMax);

    /// <summary>Uniform integer in [min, exclusiveMax). The range must be nonempty.</summary>
    public int Next(int min, int exclusiveMax) {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(exclusiveMax, min);
        uint range = unchecked((uint)(exclusiveMax - min));
        // Multiply a uniform 32-bit sample by the range. Reject excess samples to keep buckets equally likely.
        while (true) {
            ulong product = (NextUInt64() >> 32) * range;
            uint low = unchecked((uint)product);
            if (low >= range || low >= unchecked(0u - range) % range) {
                return unchecked(min + (int)(product >> 32));
            }
        }
    }

    public void Shuffle<T>(Span<T> items) where T : unmanaged {
        for (int i = items.Length - 1; i > 0; i--) {
            int other = Next(i + 1);
            (items[i], items[other]) = (items[other], items[i]);
        }
    }
}
