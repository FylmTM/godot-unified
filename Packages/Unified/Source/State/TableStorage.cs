using System.Runtime.CompilerServices;

namespace Unified;

internal interface IGameStorage : IFrameExtension {
    TableRows<T> Resolve<T>(Table<T> table) where T : unmanaged;
    void Append(ref StateHash hash);
    string? Compare(IGameStorage actual);
    // Record who left and who returned in every member table, whether or not the update edits it this tick.
    void StampMembers(ReadOnlySpan<PlayerRef> joined, ReadOnlySpan<PlayerRef> left, int tick);
}

internal interface IMemberStamp {
    void Stamp(ITableRows table, ReadOnlySpan<PlayerRef> joined, ReadOnlySpan<PlayerRef> left, int tick);
}

internal sealed partial class GameStorage<TState> : IGameStorage where TState : unmanaged {
    private readonly List<ITableRows> _tables = [];
    internal TState Value;

    public bool CanSave => true;

    public void Append(ref StateHash hash) {
        hash.AddValue(in Value);
        hash.Add(_tables.Count);
        foreach (var table in _tables) {
            table.Append(ref hash);
        }
    }

    internal static GameStorage<TState> From(Frame frame) =>
        frame.TryGetExtension<IGameStorage>(out var storage) && storage is GameStorage<TState> game
            ? game
            : throw new InvalidOperationException($"This frame has no {typeof(TState).Name} game state.");

    internal Table<T> Add<T>(int capacity) where T : unmanaged {
        int id = _tables.Count + 1;
        _tables.Add(new TableRows<T>(id, capacity));
        return new Table<T>(id);
    }

    // Member tables are fixed at initialization, so copies share this list.
    private List<(int Index, IMemberStamp Stamp)> _members = [];

    internal Members<T> AddMembers<T>(int capacity) where T : unmanaged {
        var rows = Add<MemberRow<T>>(capacity);
        _members.Add((rows.Id - 1, MemberStamp<T>.Instance));
        return new Members<T>(rows);
    }

    public void StampMembers(ReadOnlySpan<PlayerRef> joined, ReadOnlySpan<PlayerRef> left, int tick) {
        foreach (var (index, stamp) in _members) {
            stamp.Stamp(_tables[index], joined, left, tick);
        }
    }

    public TableRows<T> Resolve<T>(Table<T> table) where T : unmanaged {
        if (table.Id <= 0 || table.Id > _tables.Count || _tables[table.Id - 1] is not TableRows<T> rows) {
            throw Missing(table);
        }
        return rows;
    }

    private static InvalidOperationException Missing<T>(Table<T> table) where T : unmanaged =>
        new($"No {typeof(T).Name} table #{table.Id}. Create the table during initialization.");

    public IFrameExtension CreateCopy() {
        var copy = new GameStorage<TState> { Value = Value, _members = _members };
        foreach (var rows in _tables) {
            copy._tables.Add(rows.CreateCopy());
        }
        return copy;
    }

    public void CopyTo(IFrameExtension destination) {
        var target = (GameStorage<TState>)destination;
        target.Value = Value;
        for (int i = 0; i < _tables.Count; i++) {
            _tables[i].CopyTo(target._tables[i]);
        }
    }

    public void Dispose() { }
}

internal interface ITableRows {
    string? Compare(ITableRows actual);
    void Save(BinaryWriter writer);
    void Load(BinaryReader reader);
    ITableRows CreateCopy();
    void CopyTo(ITableRows destination);
    void Append(ref StateHash hash);
}

internal sealed partial class TableRows<T> : ITableRows where T : unmanaged {
    internal readonly int Id;
    internal readonly int Capacity;
    internal ulong[] Births;
    private T[] _items;
    private int[] _free;
    private int _freeCount;
    internal int Length { get; private set; }
    internal ulong Generation { get; private set; }
    internal int Count => Length - _freeCount;

    public void Append(ref StateHash hash) {
        AppendLayout(ref hash);
        // Prepare the reader at tick zero even if the table has no live rows yet.
        var append = StateFields<T>.Append;
        var current = hash;
        for (int i = 0; i < Length; i++) {
            if (Births[i] != 0) {
                current.Add(i);
                current.Add(Births[i]);
                current = append(current, in _items[i]);
            }
        }
        hash = current;
    }

    internal void AppendLayout(ref StateHash hash) {
        hash.Add(Id);
        hash.Add(Capacity);
        hash.Add(Generation);
        hash.Add(Length);
        hash.Add(_freeCount);
        for (int i = 0; i < _freeCount; i++) {
            hash.Add(_free[i]);
        }
    }

    internal TableRows(int id, int capacity) : this(id, capacity, capacity) { }

    private TableRows(int id, int capacity, int reserve) {
        Id = id;
        Capacity = capacity;
        Births = new ulong[reserve];
        _items = new T[reserve];
        _free = new int[reserve];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool Contains(Handle<T> handle) =>
        handle.TableId == Id && (uint)handle.Index < (uint)Length &&
        handle.Generation != 0 && Births[handle.Index] == handle.Generation;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref T Resolve(Handle<T> handle) {
        if (!Contains(handle)) {
            throw Missing(handle);
        }
        return ref _items[handle.Index];
    }

    // Row access for keyed storage built on a table. The caller checks Births first.
    internal ref T At(int index) => ref _items[index];

    private InvalidOperationException Missing(Handle<T> handle) => new($"Missing {typeof(T).Name} {handle} in table #{Id}.");

    internal bool TryAdd(T value, out Handle<T> handle) {
        if (Count == Capacity) {
            handle = default;
            return false;
        }
        // A table-wide birth order also gives overlapping loops a constant-size membership snapshot.
        Generation = checked(Generation + 1);
        int index = _freeCount == 0 ? Length++ : _free[--_freeCount];
        Births[index] = Generation;
        _items[index] = value;
        handle = new Handle<T>(index, Id, Generation);
        return true;
    }

    internal bool Remove(Handle<T> handle) {
        if (!Contains(handle)) {
            return false;
        }
        int index = handle.Index;
        _items[index] = default;
        Births[index] = 0;
        _free[_freeCount++] = index;
        return true;
    }

    public ITableRows CreateCopy() {
        var copy = new TableRows<T>(Id, Capacity, Length);
        CopyTo(copy);
        return copy;
    }

    public void CopyTo(ITableRows destination) {
        var copy = (TableRows<T>)destination;
        // The live table reserves every slot. History grows geometrically only as slots are first reached.
        if (copy._items.Length < Length) {
            int reserve = (int)Math.Min(Capacity, Math.Max(Length, 2L * copy._items.Length));
            copy._items = new T[reserve];
            copy.Births = new ulong[reserve];
            copy._free = new int[reserve];
        }

        // A restored shorter prefix cannot expose stale rows. TryAdd always writes both value and birth.
        _items.AsSpan(0, Length).CopyTo(copy._items);
        Births.AsSpan(0, Length).CopyTo(copy.Births);
        _free.AsSpan(0, _freeCount).CopyTo(copy._free);
        copy.Length = Length;
        copy.Generation = Generation;
        copy._freeCount = _freeCount;
    }
}
