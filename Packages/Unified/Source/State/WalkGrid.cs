namespace Unified;

public readonly record struct GridCell(int X, int Y);

/// <summary>Immutable level. Rows run from top to bottom. '#' blocks movement. Other cells can carry game markers.</summary>
public sealed class WalkGrid {
    private readonly string[] _rows;

    public int Width => _rows[0].Length;
    public int Height => _rows.Length;
    public ulong ContentHash { get; }

    public WalkGrid(params ReadOnlySpan<string> rows) {
        if (rows.IsEmpty || string.IsNullOrEmpty(rows[0])) {
            throw new ArgumentException("Supply at least one cell.", nameof(rows));
        }
        _rows = rows.ToArray();
        if ((long)Width * Height > Array.MaxLength) {
            throw new ArgumentException("The level has too many cells for a route field.", nameof(rows));
        }
        StateHash hash = default;
        hash.Add(Width);
        hash.Add(Height);
        for (int y = 0; y < Height; y++) {
            if (_rows[y]?.Length != Width) {
                throw new ArgumentException($"Expected {Width} cells in row {y}.", nameof(rows));
            }
            foreach (char tile in _rows[y]) {
                hash.Add(tile);
            }
        }
        ContentHash = hash.Value;
    }

    public bool IsOpen(GridCell cell) =>
        (uint)cell.X < (uint)Width && (uint)cell.Y < (uint)Height && _rows[cell.Y][cell.X] != '#';

    /// <summary>Find one required marker, reporting a missing or duplicated marker at load time.</summary>
    public GridCell Marker(char symbol) {
        GridCell? found = null;
        for (int y = 0; y < Height; y++) {
            for (int x = 0; x < Width; x++) {
                if (_rows[y][x] == symbol) {
                    if (found.HasValue) {
                        throw new InvalidOperationException($"Duplicate marker '{symbol}' at ({x}, {y}).");
                    }
                    found = new GridCell(x, y);
                }
            }
        }
        return found ?? throw new InvalidOperationException($"Missing marker '{symbol}'.");
    }
}

/// <summary>Shortest four-way routes to one destination. Give each match its own scratch space and set the goal every update.</summary>
public sealed class GridRoutes {
    private readonly WalkGrid _grid;
    private readonly GridCell[] _queue;
    private readonly GridCell[] _next;
    private readonly int[] _distance;
    private GridCell? _goal;

    public GridRoutes(WalkGrid grid) {
        ArgumentNullException.ThrowIfNull(grid);
        _grid = grid;
        int size = grid.Width * grid.Height;
        _queue = new GridCell[size];
        _next = new GridCell[size];
        _distance = new int[size];
    }

    private int Index(GridCell cell) => cell.Y * _grid.Width + cell.X;

    /// <summary>Distance in steps, or -1 if the start or goal is blocked, outside the level or disconnected.</summary>
    public int Distance(GridCell from) => _goal.HasValue && _grid.IsOpen(from) ? _distance[Index(from)] : -1;

    /// <summary>One step toward the goal. Stay put at the goal or when there is no route.</summary>
    public GridCell Next(GridCell from) => Distance(from) > 0 ? _next[Index(from)] : from;

    public void SetGoal(GridCell goal) {
        if (_goal == goal) {
            return;
        }
        _goal = goal;
        Array.Fill(_distance, -1);
        if (!_grid.IsOpen(goal)) {
            return;
        }

        // Search outwards from the goal once. The first visit breaks equal-length ties in a fixed order.
        _distance[Index(goal)] = 0;
        _queue[0] = goal;
        int tail = 1;
        for (int head = 0; head < tail; head++) {
            var cell = _queue[head];
            int distance = _distance[Index(cell)] + 1;
            Visit(new(cell.X, cell.Y - 1));
            Visit(new(cell.X - 1, cell.Y));
            Visit(new(cell.X + 1, cell.Y));
            Visit(new(cell.X, cell.Y + 1));

            void Visit(GridCell neighbor) {
                if (!_grid.IsOpen(neighbor)) {
                    return;
                }
                int index = Index(neighbor);
                if (_distance[index] < 0) {
                    _distance[index] = distance;
                    _next[index] = cell;
                    _queue[tail++] = neighbor;
                }
            }
        }
    }
}
