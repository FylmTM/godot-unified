using System.Numerics;

namespace Unified;

/// <summary>Fold gameplay values in a stable order. For finding divergent replays, never authentication.</summary>
public struct StateHash {
    public ulong Value { get; private set; }

    public void Add(long value) => Add(unchecked((ulong)value));

    public void Add(ulong value) {
        unchecked {
            Value ^= value + 0x9E3779B97F4A7C15UL;
            Value = BitOperations.RotateLeft(Value, 27) * 0x94D049BB133111EBUL;
        }
    }

    public void Add<T>(Handle<T> handle) where T : unmanaged {
        Add(handle.TableId);
        Add(handle.Index);
        Add(handle.Generation);
    }
}
