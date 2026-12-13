using System.Numerics;
using System.Runtime.CompilerServices;

namespace Unified;

internal sealed class Condition(Condition? previous, Components pool, bool exclude) {
    internal readonly Condition? Previous = previous;
    internal readonly Components Pool = pool;
    internal readonly bool Exclude = exclude;
}

// The frame lends each active iterator its own bitset. All copies of an iterator share its cursor.
internal sealed class Candidates {
    internal ulong[] Words = [];
    internal int Word;
    internal int Length;
    internal long Lease;
    internal long Version;
    internal Condition? Conditions;
}

public partial class Frame {
    private readonly Dictionary<(Condition?, Components, bool), Condition> _conditions = [];
    private readonly List<Candidates> _scratch = [];
    private int _depth;
    private long _compositionVersion;
    private int WordCount => ((_next - 1) >> 6) + 1;

    public Query<Entity> Query() => new(this, null);
    public Query<T> Query<T>() where T : IQueryResult<T>, allows ref struct {
        RequireWrite();
        return T.Select(new Query<T>(this, null));
    }

    internal void EnsureNoQueries() {
        if (_depth != 0) {
            throw new InvalidOperationException("Finish active queries before driving or disposing the session or frame.");
        }
    }

    internal Condition Append<C>(Condition? previous, bool exclude) where C : unmanaged {
        var pool = Pool<C>();
        var key = (previous, pool, exclude);
        if (_conditions.TryGetValue(key, out var cached)) {
            return cached;
        }

        for (var term = previous; term != null; term = term.Previous) {
            if (term.Pool == pool) {
                if (term.Exclude != exclude) {
                    throw new ArgumentException($"{typeof(C).Name} is both required and excluded.");
                }
                return previous!;
            }
        }

        var condition = new Condition(previous, pool, exclude);
        _conditions.Add(key, condition);
        return condition;
    }

    internal Candidates Begin(Condition? conditions) {
        ThrowIfDisposed();
        if (_depth == _scratch.Count) {
            _scratch.Add(new Candidates());
        }
        var cursor = _scratch[_depth];
        // A required component already implies a live entity. Start with its membership
        // so an empty or short pool does not scan the rest of the world.
        cursor.Conditions = conditions;
        var source = _alive;
        if (conditions is { Exclude: false }) {
            source = conditions.Pool.Members;
            conditions = conditions.Previous;
        }
        int length = Math.Min(WordCount, source.Length);
        if (cursor.Words.Length < length) {
            Array.Resize(ref cursor.Words, _alive.Length);
        }
        var words = cursor.Words.AsSpan(0, length);
        source.AsSpan(0, length).CopyTo(words);
        for (var term = conditions; term != null; term = term.Previous) {
            var members = term.Pool.Members;
            int common = Math.Min(length, members.Length);
            if (term.Exclude) {
                for (int i = 0; i < common; i++) {
                    words[i] &= ~members[i];
                }
            } else {
                length = common;
                for (int i = 0; i < common; i++) {
                    words[i] &= members[i];
                }
            }
        }

        cursor.Word = 0;
        cursor.Length = length;
        cursor.Version = _compositionVersion;
        _depth++;
        return cursor;
    }

    private void InvalidateSlot(int index) {
        // A new entity in the same slot cannot inherit the old one's turn.
        int word = index >> 6;
        for (int i = 0; i < _depth; i++) {
            var cursor = _scratch[i];
            if (word < cursor.Length) {
                cursor.Words[word] &= ~(1UL << index);
            }
        }
    }

    private static bool Matches(Condition? condition, int index) {
        for (var term = condition; term != null; term = term.Previous) {
            if (term.Pool.Contains(index) == term.Exclude) {
                return false;
            }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool Next(Candidates cursor, out Entity entity) {
        while (cursor.Word < cursor.Length) {
            ref ulong word = ref cursor.Words[cursor.Word];
            if (word == 0) {
                cursor.Word++;
                continue;
            }

            int index = (cursor.Word << 6) + BitOperations.TrailingZeroCount(word);
            word &= word - 1;
            // Recheck only this slot. A component missing now may be restored before a later slot's turn.
            if (cursor.Version == _compositionVersion || Matches(cursor.Conditions, index)) {
                entity = new Entity(index, _generations[index]);
                return true;
            }
        }
        entity = default;
        return false;
    }

    internal void End(Candidates cursor) {
        if (_scratch[_depth - 1] != cursor) {
            throw new InvalidOperationException("Dispose nested queries in reverse order.");
        }
        cursor.Lease++;
        _depth--;
    }
}
