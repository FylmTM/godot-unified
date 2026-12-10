using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Unified.Sim;

/// <summary>A table slot's bookkeeping, kept apart from the items so they hold only game data.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Slot
{
    /// <summary>Free-list link: index + 1 of the next free slot (0: the end).</summary>
    public int NextFree;

    /// <summary>Bumped on every spawn; 0 is never live, so a default handle is the null handle.</summary>
    public uint Generation;

    public bool Alive;
    private byte _pad0, _pad1, _pad2;
}

/// <summary>A reference to a table item kept across ticks; typed, so a Handle&lt;Enemy&gt; is no Handle&lt;Gem&gt;.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct Handle<T> : IEquatable<Handle<T>> where T : unmanaged
{
    public readonly uint Index;

    /// <summary>0: the null handle.</summary>
    public readonly uint Generation;

    public Handle(uint index, uint generation)
    {
        Index = index;
        Generation = generation;
    }

    /// <summary>A key unique among the live and past items of one table: what views key an entity by.</summary>
    public ulong Key => (ulong)Generation << 32 | Index;

    public bool Equals(Handle<T> other) => Index == other.Index && Generation == other.Generation;

    public override bool Equals(object? obj) => obj is Handle<T> other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Index, Generation);

    public static bool operator ==(Handle<T> a, Handle<T> b) => a.Equals(b);

    public static bool operator !=(Handle<T> a, Handle<T> b) => !a.Equals(b);
}

/// <summary>
/// A fixed-capacity table of <typeparamref name="T"/> with generational handles, held inline in the state block.
/// <typeparamref name="TItems"/> and <typeparamref name="TSlots"/> are inline arrays of one length (the capacity) of
/// T and of <see cref="Slot"/>: a game names a table once, with a <c>global using</c> alias. Indices are stable (no
/// swap-remove); freed slots are reused last-in first-out and zeroed, so equal states hash equal. The default value
/// is an empty table.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct Table<T, TItems, TSlots>
    where T : unmanaged
    where TItems : unmanaged
    where TSlots : unmanaged
{
    private TItems _items;
    private TSlots _slots;
    private int _freeHead; // index + 1 of the first free slot below _highWater (0: none)
    private int _highWater; // one past the highest slot used since the table was last empty
    private int _count;
    private int _pad;

    /// <summary>The number of items the table holds at most.</summary>
    public static int Capacity
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Unsafe.SizeOf<TItems>() / Unsafe.SizeOf<T>();
    }

    /// <summary>The live items.</summary>
    public readonly int Count => _count;

    /// <summary>Every item, live or not, by index.</summary>
    [UnscopedRef]
    public Span<T> Items
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => MemoryMarshal.CreateSpan(ref Unsafe.As<TItems, T>(ref _items), Capacity);
    }

    [UnscopedRef]
    private Span<Slot> Slots
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => MemoryMarshal.CreateSpan(ref Unsafe.As<TSlots, Slot>(ref _slots), Capacity);
    }

    /// <summary>The item at a table index, live or not: for index structures a tick builds in scratch (a grid).</summary>
    [UnscopedRef]
    public ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref Items[index];
    }

    /// <summary>The item a handle from a walk (<see cref="Live"/>) names, without checking its generation.</summary>
    [UnscopedRef]
    public ref T this[Handle<T> handle]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref Items[(int)handle.Index];
    }

    /// <summary>The handle of the item at a table index (its slot's current generation).</summary>
    public Handle<T> HandleAt(int index) => new((uint)index, Slots[index].Generation);

    /// <summary>Whether a handle names a live item (not null, not stale).</summary>
    public bool Contains(Handle<T> handle) =>
        handle.Generation != 0 && handle.Index < (uint)Capacity && Slots[(int)handle.Index].Alive &&
        Slots[(int)handle.Index].Generation == handle.Generation;

    /// <summary>Allocates a zeroed item and gives its handle; false when the table is full.</summary>
    public bool TrySpawn(out Handle<T> handle)
    {
        Span<Slot> slots = Slots;
        int index;
        if (_freeHead > 0)
        {
            index = _freeHead - 1;
            _freeHead = slots[index].NextFree;
        }
        else if (_highWater < Capacity)
        {
            index = _highWater++;
        }
        else
        {
            handle = default;
            return false;
        }
        ref Slot slot = ref slots[index];
        slot.Generation++;
        if (slot.Generation == 0) slot.Generation = 1;
        slot.Alive = true;
        slot.NextFree = 0;
        _count++;
        handle = new((uint)index, slot.Generation);
        return true;
    }

    /// <summary>Frees the item a handle names and zeroes it; false for a stale or null handle.</summary>
    public bool Despawn(Handle<T> handle)
    {
        if (!Contains(handle)) return false;
        int index = (int)handle.Index;
        Items[index] = default;
        ref Slot slot = ref Slots[index];
        slot.Alive = false;
        slot.NextFree = _freeHead;
        _freeHead = index + 1;
        _count--;
        return true;
    }

    /// <summary>
    /// A walk over the live items' handles in index order: <c>foreach (var handle in table.Live())</c>, then
    /// <c>ref var item = ref table[handle]</c>. Despawning the current item is safe; an item spawned during the walk is
    /// visited only when it reuses a free slot ahead of it.
    /// </summary>
    [UnscopedRef]
    public LiveWalk Live() => new(Slots, _highWater);

    /// <summary>The walk <see cref="Live"/> starts.</summary>
    public ref struct LiveWalk
    {
        private readonly Span<Slot> _slots;
        private readonly int _end;
        private int _index;

        internal LiveWalk(Span<Slot> slots, int end)
        {
            Debug.Assert(end <= slots.Length);
            _slots = slots;
            _end = end;
            _index = -1;
        }

        public readonly LiveWalk GetEnumerator() => this;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            while (++_index < _end)
            {
                if (_slots[_index].Alive) return true;
            }
            return false;
        }

        public readonly Handle<T> Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => new((uint)_index, _slots[_index].Generation);
        }
    }
}
