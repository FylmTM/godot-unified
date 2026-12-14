using Unified;
using static Unified.Tests.Assertions;

namespace Toy;

internal static class RouteChecks {
    public static void Run() {
        Throws<ArgumentException>(() => new WalkGrid());
        Throws<ArgumentException>(() => new WalkGrid("..", "."));
        string[] rows = ["...#.", "S#G#.", "...#."];
        var level = new WalkGrid(rows);
        var copy = new WalkGrid(rows);
        rows[0] = "####.";
        Check(level.ContentHash == copy.ContentHash && level.ContentHash != new WalkGrid(rows).ContentHash);
        Throws<InvalidOperationException>(() => level.Marker('Z'));
        Throws<InvalidOperationException>(() => level.Marker('.'));

        var start = level.Marker('S');
        var goal = level.Marker('G');
        var routes = new GridRoutes(level);
        Check(routes.Distance(start) < 0 && routes.Next(start) == start);
        routes.SetGoal(goal);
        Check(routes.Distance(start) == 4 && routes.Next(start) == new GridCell(0, 0));
        Check(routes.Distance(goal) == 0 && routes.Next(goal) == goal);
        GridCell[] blocked = [new(1, 1), new(4, 1), new(-1, 0), new(5, 0), new(1, int.MaxValue)];
        foreach (var cell in blocked) {
            Check(routes.Distance(cell) < 0 && routes.Next(cell) == cell);
            routes.SetGoal(cell);
            Check(routes.Distance(start) < 0 && routes.Next(start) == start);
            routes.SetGoal(goal);
            Check(routes.Distance(start) == 4);
        }

        // The only remaining route on the edited level goes around the bottom.
        var detour = new GridRoutes(new WalkGrid(rows));
        detour.SetGoal(goal);
        GridCell at = start;
        foreach (var next in new GridCell[] { new(0, 2), new(1, 2), new(2, 2), goal }) {
            Check(detour.Next(at) == next && detour.Distance(next) == detour.Distance(at) - 1);
            at = next;
        }
    }
}
