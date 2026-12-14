using Unified;

namespace Horde;

// Authored once. The simulation and the board both use these cells.
internal sealed class Maze {
    public const int Tile = 50;
    private const int Clearance = 14;
    private readonly GridCell[] _open;
    public WalkGrid Grid { get; }
    public Point Pulse { get; }
    public Point Cross { get; }

    public Maze(string[] rows) {
        Grid = new WalkGrid(rows);
        if (Grid.Width != Swarm.Width / Tile || Grid.Height != Swarm.Height / Tile) {
            throw new ArgumentException($"Expected a {Swarm.Width / Tile} by {Swarm.Height / Tile} maze in Swarm.tres.");
        }
        Pulse = Center(Grid.Marker('P'));
        Cross = Center(Grid.Marker('C'));
        if (Pulse.X < Swarm.Radius || Pulse.X > Swarm.Width - Swarm.Radius ||
            Pulse.Y < Swarm.Radius || Pulse.Y > Swarm.Height - Swarm.Radius) {
            throw new ArgumentException("Place P at least one pulse radius from the edge of Swarm.tres.");
        }
        var routes = new GridRoutes(Grid);
        routes.SetGoal(Cell(Cross));
        var open = new List<GridCell>();
        for (int y = 0; y < Grid.Height; y++) {
            for (int x = 0; x < Grid.Width; x++) {
                var cell = new GridCell(x, y);
                if (Grid.IsOpen(cell)) {
                    if (routes.Distance(cell) < 0) {
                        throw new ArgumentException($"No route from ({x}, {y}) to C in Swarm.tres.");
                    }
                    open.Add(cell);
                }
            }
        }
        _open = open.ToArray();
    }

    public static GridCell Cell(Point point) => new(point.X / Tile, point.Y / Tile);

    private static Point Center(GridCell cell) => new(cell.X * Tile + Tile / 2, cell.Y * Tile + Tile / 2);

    public Point Spawn(int lane, int tick, int x, int y) {
        var cell = _open[(lane + tick) % _open.Length];
        return new Point(cell.X * Tile + x % Tile, cell.Y * Tile + y % Tile);
    }

    public Point Slide(Point from, int x, int y) {
        if (!Fits(x, from.Y)) {
            x = from.X;
        }
        return new Point(x, Fits(x, y) ? y : from.Y);
    }

    private bool Fits(int x, int y) =>
        Grid.IsOpen(Cell(new(x - Clearance, y - Clearance))) && Grid.IsOpen(Cell(new(x + Clearance, y - Clearance))) &&
        Grid.IsOpen(Cell(new(x - Clearance, y + Clearance))) && Grid.IsOpen(Cell(new(x + Clearance, y + Clearance)));

    public static Point Pursue(GridRoutes routes, Point from, Point target, int speed) {
        var cell = Cell(from);
        var waypoint = cell == Cell(target) ? target : Center(routes.Next(cell));
        return new Point(
            from.X + Math.Clamp(waypoint.X - from.X, -speed, speed),
            from.Y + Math.Clamp(waypoint.Y - from.Y, -speed, speed)
        );
    }
}
