using System.Numerics;
using System.Runtime.CompilerServices;

namespace Unified;

// Each membership word covers one page. Growing the directory leaves existing refs intact.
internal abstract class Components {
    protected static int NextIndex = -1;
    internal ulong[] Members = [];

    internal bool Contains(int index) {
        int page = index >> 6;
        return page < Members.Length && (Members[page] & (1UL << index)) != 0;
    }

    internal bool Remove(int index) {
        if (!Contains(index)) {
            return false;
        }

        Members[index >> 6] &= ~(1UL << index);
        return true;
    }

    internal abstract void CopyTo(Frame destination, int wordCount);
    internal abstract void Save(BinaryWriter writer, int words);
    internal abstract void Load(BinaryReader reader, ReadOnlySpan<ulong> alive);
    internal abstract string Key { get; }
    internal abstract void Append(ref StateHash hash);
    internal abstract string? Compare(Components? actual, int index);
}

internal sealed partial class Components<T> : Components where T : unmanaged {
    // Process-local lookup only. Never use discovery order for iteration, identity or serialization.
    internal static readonly int Index = Interlocked.Increment(ref NextIndex);
    private T[]?[] _pages = [];

    internal override string Key => Identity.Name;

    private static class Identity {
        internal static readonly string Name = $"{typeof(T).Assembly.GetName().Name}/{typeof(T).FullName}";
        internal static readonly ulong Tag = TagForName();

        private static ulong TagForName() {
            StateHash hash = default;
            foreach (char character in Name) {
                hash.Add(character);
            }
            return hash.Value;
        }
    }

    internal override string? Compare(Components? actual, int index) {
        string path = $"Entity[{index}].{typeof(T).Name}";
        return actual is Components<T> pool && pool.Contains(index)
            ? ImageLayout<T>.Compare(in At(index), in pool.At(index), path)
            : $"{path} missing";
    }

    internal override void Append(ref StateHash hash) {
        // Empty pools can survive discarded predictions and have no gameplay meaning.
        int first = Members.AsSpan().IndexOfAnyExcept(0UL);
        if (first < 0) {
            return;
        }
        StateLayout<T>.Validate();
        var append = StateFields<T>.Append;
        var current = hash;
        current.Add(Identity.Tag);
        for (int page = first; page < Members.Length; page++) {
            ulong mask = Members[page];
            if (mask == 0) {
                continue;
            }
            current.Add(page);
            current.Add(mask);
            var values = _pages[page]!;
            while (mask != 0) {
                int slot = BitOperations.TrailingZeroCount(mask);
                current = append(current, in values[slot]);
                mask &= mask - 1;
            }
        }
        hash = current;
    }

    private void Grow(int count) {
        if (count > _pages.Length) {
            int length = Math.Max(count, _pages.Length * 2);
            Array.Resize(ref _pages, length);
            Array.Resize(ref Members, length);
        }
    }

    internal void Reserve(int capacity) {
        int count = ((capacity - 1) >> 6) + 1;
        Grow(count);
        for (int i = 0; i < count; i++) {
            _pages[i] ??= new T[64];
        }
    }

    internal ref T At(int index) => ref _pages[index >> 6]![index & 63];

    internal ref T Add(int index, T value) {
        int page = index >> 6;
        Grow(page + 1);
        _pages[page] ??= new T[64];
        Members[page] |= 1UL << index;
        ref var component = ref At(index);
        component = value;
        return ref component;
    }

    internal override void CopyTo(Frame destination, int wordCount) {
        var target = destination.Pool<T>();
        int length = Math.Min(Members.Length, wordCount);
        for (int i = 0; i < length; i++) {
            ulong mask = Members[i];
            if (mask == 0) {
                continue;
            }

            target.Grow(i + 1);
            target.Members[i] = mask;
            var source = _pages[i]!;
            var values = target._pages[i] ??= new T[64];
            // Avoid copying a whole page of inventories when only a few players have one.
            if (Unsafe.SizeOf<T>() >= 32 && BitOperations.PopCount(mask) <= 8) {
                while (mask != 0) {
                    int slot = BitOperations.TrailingZeroCount(mask);
                    values[slot] = source[slot];
                    mask &= mask - 1;
                }
            } else {
                source.AsSpan().CopyTo(values);
            }
        }
    }
}
