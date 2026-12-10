using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Unified.Numerics;

namespace Unified.Sim;

/// <summary>
/// Ids sorted into square cells by a counting sort: scratch in the game's World, never in the block. A pass that needs
/// it rebuilds it from the block (Begin, Add per item, End), so a rollback never leaves it stale, and its answers
/// come in a fixed order: by row, then column, then the order the ids were added.
/// </summary>
public sealed class Grid
{
    private readonly int[] _cellStart; // cell c's ids are _ids[_cellStart[c] .. _cellStart[c + 1]]
    private readonly int[] _ids;
    private readonly int[] _addedId;
    private readonly int[] _addedCell;
    private FPVector2 _origin;
    private FP _cellSize;
    private int _columns;
    private int _rows;
    private int _count;
    private bool _sorted;

    /// <summary>A grid of at most <paramref name="cells"/> cells holding at most <paramref name="capacity"/> ids.</summary>
    public Grid(int cells, int capacity)
    {
        _cellStart = new int[cells + 1];
        _ids = new int[capacity];
        _addedId = new int[capacity];
        _addedCell = new int[capacity];
    }

    /// <summary>Starts a rebuild: columns × rows cells of cellSize from origin (their smallest corner), empty.</summary>
    public void Begin(FPVector2 origin, FP cellSize, int columns, int rows)
    {
        Debug.Assert(columns > 0 && rows > 0 && columns * rows < _cellStart.Length);
        Debug.Assert(cellSize > FP.Zero);
        _origin = origin;
        _cellSize = cellSize;
        _columns = columns;
        _rows = rows;
        _count = 0;
        _sorted = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private (int Column, int Row) Cell(FPVector2 pos) =>
        (((pos.X - _origin.X) / _cellSize).ToIntClamped(0, _columns - 1),
            ((pos.Y - _origin.Y) / _cellSize).ToIntClamped(0, _rows - 1));

    /// <summary>Adds an id at a position (between Begin and End); false when the grid is full.</summary>
    public bool Add(int id, FPVector2 pos)
    {
        if (_count >= _ids.Length) return false;
        (int column, int row) = Cell(pos);
        _addedId[_count] = id;
        _addedCell[_count] = row * _columns + column;
        _count++;
        return true;
    }

    /// <summary>Finishes a rebuild: sorts the added ids into their cells, each cell's in the order added.</summary>
    public void End()
    {
        int cells = _columns * _rows;
        Span<int> start = _cellStart.AsSpan(0, cells + 1);
        start.Clear();
        for (int i = 0; i < _count; i++) start[_addedCell[i]]++;
        int sum = 0;
        for (int cell = 0; cell < cells; cell++)
        {
            sum += start[cell];
            start[cell] = sum; // the cell's end, for now
        }
        start[cells] = sum;
        for (int i = _count - 1; i >= 0; i--) // backwards, so each cell keeps the order added
        {
            int cell = _addedCell[i];
            _ids[--start[cell]] = _addedId[i];
        }
        _sorted = true;
    }

    /// <summary>
    /// The ids in the 3 × 3 cells around pos's cell, a run of ids per row, rows from the smallest y:
    /// <c>foreach (ReadOnlySpan&lt;int&gt; row in grid.Near(pos)) foreach (int id in row)</c>. With a cell size at least
    /// a query's reach, these are all the candidates within it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Rows Near(FPVector2 pos)
    {
        Debug.Assert(_sorted, "Grid.Near: call End first");
        (int column, int row) = Cell(pos);
        int first = Math.Max(column - 1, 0), last = Math.Min(column + 1, _columns - 1);
        return new(_ids, _cellStart, _columns, first, last, Math.Max(row - 1, 0), Math.Min(row + 1, _rows - 1));
    }

    /// <summary>The ids in the cells the box between corners low and high touches (clamped to the grid), a run per row.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Rows Box(FPVector2 low, FPVector2 high)
    {
        Debug.Assert(_sorted, "Grid.Box: call End first");
        (int firstColumn, int firstRow) = Cell(low);
        (int lastColumn, int lastRow) = Cell(high);
        if (firstColumn > lastColumn) (firstColumn, lastColumn) = (lastColumn, firstColumn);
        if (firstRow > lastRow) (firstRow, lastRow) = (lastRow, firstRow);
        return new(_ids, _cellStart, _columns, firstColumn, lastColumn, firstRow, lastRow);
    }

    /// <summary>
    /// The rows of a block of cells, each the run of ids its cells hold (a row's cells are adjacent in the sorted ids),
    /// so the inner loop is a plain span walk.
    /// </summary>
    public ref struct Rows
    {
        private readonly ReadOnlySpan<int> _ids;
        private readonly ReadOnlySpan<int> _cellStart;
        private readonly int _columns, _firstColumn, _lastColumn, _lastRow;
        private int _row; // the next row
        private ReadOnlySpan<int> _current;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Rows(int[] ids, int[] cellStart, int columns, int firstColumn, int lastColumn, int firstRow, int lastRow)
        {
            _ids = ids;
            _cellStart = cellStart;
            _columns = columns;
            _firstColumn = firstColumn;
            _lastColumn = lastColumn;
            _lastRow = lastRow;
            _row = firstRow;
        }

        public readonly Rows GetEnumerator() => this;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            if (_row > _lastRow) return false;
            int rowBase = _row++ * _columns;
            _current = _ids[_cellStart[rowBase + _firstColumn].._cellStart[rowBase + _lastColumn + 1]];
            return true;
        }

        public readonly ReadOnlySpan<int> Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _current;
        }
    }
}
