namespace Unified;

/// <summary>Reusable point index. Rebuild from the current frame before querying, including on replay.</summary>
public sealed class SpatialGrid<T> where T : unmanaged {
    public readonly record struct Entry(T Value, Fix2 Position);

    private readonly Fix2 _origin;
    private readonly long _size;
    private readonly int _columns;
    private readonly int _rows;
    private readonly int[] _first;
    private readonly int[] _last;
    private readonly int[] _next;
    private readonly Entry[] _entries;
    private long _version;

    public int Count { get; private set; }
    public int Capacity => _entries.Length;

    public SpatialGrid(Fix2 origin, Fix cellSize, int columns, int rows, int capacity) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cellSize.Raw, nameof(cellSize));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _origin = origin;
        _size = cellSize.Raw;
        _columns = columns;
        _rows = rows;
        _first = new int[checked(columns * rows)];
        _last = new int[_first.Length];
        _next = new int[capacity];
        _entries = new Entry[capacity];
    }

    public void Clear() {
        Array.Clear(_first);
        Count = 0;
        _version++;
    }

    /// <summary>Append a point. Outlying points use border cells and retain their actual coordinates.</summary>
    public void Add(T value, Fix2 position) {
        if (Count == Capacity) {
            throw new InvalidOperationException($"Spatial grid capacity of {Capacity} exceeded.");
        }
        int column = Cell((Int128)position.X.Raw - _origin.X.Raw, _columns);
        int row = Cell((Int128)position.Y.Raw - _origin.Y.Raw, _rows);
        int cell = row * _columns + column;
        int index = Count++;
        _entries[index] = new Entry(value, position);
        _next[index] = 0;
        // Zero means empty. Store one-based links so Clear only resets cell heads.
        if (_first[cell] == 0) {
            _first[cell] = index + 1;
        } else {
            _next[_last[cell]] = index + 1;
        }
        _last[cell] = index;
        _version++;
    }

    private int Cell(Int128 offset, int count) {
        if (offset <= 0) {
            return 0;
        }
        if (offset <= long.MaxValue) {
            return (int)Math.Min((long)offset / _size, count - 1);
        }
        return (int)Int128.Min(offset / _size, count - 1);
    }

    /// <summary>Inclusive circle. Visit cells row by row, then points in insertion order. Do not edit the grid during a query.</summary>
    public Query Within(Fix2 center, Fix radius) => new(this, center, radius);

    public ref struct Query {
        private readonly SpatialGrid<T> _grid;
        private readonly long _version;
        private readonly Fix2 _center;
        private readonly Fix _radius;
        private readonly int _left;
        private readonly int _right;
        private readonly int _bottom;
        private int _column;
        private int _row;
        private int _link;

        internal Query(SpatialGrid<T> grid, Fix2 center, Fix radius) {
            ArgumentOutOfRangeException.ThrowIfNegative(radius.Raw, nameof(radius));
            _grid = grid;
            _version = grid._version;
            _center = center;
            _radius = radius;
            Int128 x = (Int128)center.X.Raw - grid._origin.X.Raw;
            Int128 y = (Int128)center.Y.Raw - grid._origin.Y.Raw;
            _left = grid.Cell(x - radius.Raw, grid._columns);
            _right = grid.Cell(x + radius.Raw, grid._columns);
            _bottom = grid.Cell(y + radius.Raw, grid._rows);
            _column = _left;
            _row = grid.Cell(y - radius.Raw, grid._rows);
        }

        public Entry Current { get; private set; }
        public Query GetEnumerator() => this;

        public bool MoveNext() {
            if (_version != _grid._version) {
                throw new InvalidOperationException("The spatial grid changed during a query.");
            }
            while (true) {
                while (_link == 0) {
                    if (_row > _bottom) {
                        return false;
                    }
                    _link = _grid._first[_row * _grid._columns + _column];
                    if (++_column > _right) {
                        _column = _left;
                        _row++;
                    }
                }
                int index = _link - 1;
                _link = _grid._next[index];
                ref readonly var entry = ref _grid._entries[index];
                if (entry.Position.IsWithin(_center, _radius)) {
                    Current = entry;
                    return true;
                }
            }
        }
    }
}
