using System.Numerics;

namespace Unified;

/// <summary>Fold gameplay values in a stable order. For finding divergent replays, never authentication.</summary>
public struct StateHash {
    public ulong Value { get; private set; }

    /// <summary>Hash the roster, game-owned state, tables and integer-backed ECS. Reject unsupported extensions.</summary>
    public static ulong Match(ReadOnlyFrame frame) => frame.MatchDigest();

    /// <summary>Include all integer-backed instance fields in declaration order. The first call compiles the field reader.</summary>
    public void AddValue<T>(in T value) where T : unmanaged => this = StateFields<T>.Append(this, in value);

    public void Add(long value) => Add(unchecked((ulong)value));

    /// <summary>Add text by its UTF-16 code units and length, so "ab" + "c" differs from "a" + "bc".</summary>
    public void Add(string value) {
        ArgumentNullException.ThrowIfNull(value);
        Add(value.Length);
        foreach (char c in value) {
            Add((ulong)c);
        }
    }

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

public readonly partial struct ReadOnlyFrame {
    internal ulong MatchDigest() => Source.MatchDigest();
}

public partial class Frame {
    private Components[]? _digestPools;

    internal ulong MatchDigest() {
        ThrowIfDisposed();
        StateHash hash = default;
        hash.Add(Tick);
        hash.Add(Roster.Length);
        foreach (var player in Roster) {
            hash.Add(player.Id);
        }
        if (_extensions != null) {
            foreach (var (type, extension) in _extensions) {
                if (extension is IGameStorage game) {
                    game.Append(ref hash);
                } else if (!extension.TryAppendDigest(ref hash)) {
                    throw new InvalidOperationException($"Missing deterministic digest for {type.Name}.");
                }
            }
        }
        if (_next > 0) {
            hash.Add(_next);
            for (int i = 0; i < _next; i++) {
                hash.Add(_generations[i]);
            }
            hash.Add(_freeCount);
            for (int i = 0; i < _freeCount; i++) {
                hash.Add(_free[i]);
            }
            // Pool indices depend on discovery order within this process.
            _digestPools ??= _pools.OfType<Components>().OrderBy(pool => pool.Key, StringComparer.Ordinal).ToArray();
            foreach (var pool in _digestPools) {
                pool.Append(ref hash);
            }
        }
        return hash.Value;
    }
}
