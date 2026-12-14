using System.Runtime.CompilerServices;

namespace Unified;

/// <summary>Table identity within one game's layout. Keep this value in state and resolve it against the current frame.</summary>
public readonly record struct Table<T> where T : unmanaged {
    public int Id { get; }
    internal Table(int id) => Id = id;
}

/// <summary>One occupant of one table. The default handle never names a row.</summary>
public readonly record struct Handle<T> where T : unmanaged {
    public int Index { get; }
    public int TableId { get; }
    public ulong Generation { get; }

    internal Handle(int index, int tableId, ulong generation) {
        Index = index;
        TableId = tableId;
        Generation = generation;
    }
}

/// <summary>Short-lived access to a table. Release any row reference before removing that row.</summary>
public readonly ref struct TableEditor<T> where T : unmanaged {
    private readonly TableReader<T> _reader;
    internal TableEditor(Frame frame, TableRows<T> rows) => _reader = new(frame, rows);

    public int Count => _reader.Count;
    public int Capacity => _reader.Capacity;
    public bool Contains(Handle<T> handle) => _reader.Contains(handle);
    public ref readonly T Read(Handle<T> handle) => ref _reader.Read(handle);
    public ref T Edit(Handle<T> handle) => ref _reader.Rows.Resolve(handle);

    public Handle<T> Add(T value) {
        if (!TryAdd(value, out var handle)) {
            throw Full();
        }
        return handle;
    }

    private InvalidOperationException Full() => new($"Table {typeof(T).Name} #{_reader.Rows.Id} is full ({Capacity} rows).");

    public bool TryAdd(T value, out Handle<T> handle) => _reader.Rows.TryAdd(value, out handle);
    public bool Remove(Handle<T> handle) => _reader.Rows.Remove(handle);
    public TableReader<T>.Enumerator GetEnumerator() => _reader.GetEnumerator();
}

/// <summary>Read a single predicted or verified table. Acquire again after driving the session.</summary>
public readonly ref struct TableReader<T> where T : unmanaged {
    private readonly Frame _frame;
    private readonly long _revision;
    private readonly TableRows<T> _rows;

    internal TableReader(Frame frame, TableRows<T> rows) {
        _frame = frame;
        _revision = frame.Revision;
        _rows = rows;
    }

    internal TableRows<T> Rows {
        get {
            _frame.ValidateRevision(_revision);
            return _rows;
        }
    }

    public int Count => Rows.Count;
    public int Capacity => Rows.Capacity;
    /// <summary>Include allocator state that determines future handles. Add live handles and gameplay fields separately.</summary>
    public void AppendLayout(ref StateHash hash) => Rows.AppendLayout(ref hash);
    public bool Contains(Handle<T> handle) => Rows.Contains(handle);
    public ref readonly T Read(Handle<T> handle) => ref Rows.Resolve(handle);
    public Enumerator GetEnumerator() => new(this);

    /// <summary>Visit surviving rows in slot order. Spawns after the loop starts wait for the next loop.</summary>
    public ref struct Enumerator {
        private readonly TableReader<T> _reader;
        private readonly int _end;
        private readonly ulong _last;
        private int _next;

        internal Enumerator(TableReader<T> reader) {
            _reader = reader;
            var rows = reader.Rows;
            _end = rows.Length;
            _last = rows.Generation;
        }

        public Handle<T> Current { get; private set; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext() {
            var rows = _reader.Rows;
            while (_next < _end) {
                int index = _next++;
                ulong generation = rows.Births[index];
                if (generation != 0 && generation <= _last) {
                    Current = new Handle<T>(index, rows.Id, generation);
                    return true;
                }
            }
            return false;
        }
    }
}
