using Unified;
using static Unified.Tests.Assertions;

namespace Benchmarks;

internal static partial class Program {
    private static void Navigation() {
        const int side = 16;
        const int stride = side + 1;
        const int walkers = 2048;
        var vertices = new Fix3[stride * stride];
        var indices = new List<int>();
        for (int z = 0; z <= side; z++) {
            for (int x = 0; x <= side; x++) {
                int i = z * stride + x;
                vertices[i] = new Fix3(x, Fix.FromRatio(x + z, 8), z);
                if (x != side && z != side) {
                    indices.AddRange([i, i + 1, i + stride, i + 1, i + stride + 1, i + stride]);
                }
            }
        }
        var mesh = new WalkMesh(vertices, indices.ToArray());
        var routes = new MeshRoutes(mesh);
        var crowd = new MeshLocation[walkers];
        var starts = new MeshLocation[walkers];
        var spawn = new RandomStream(7);
        for (int i = 0; i < walkers; i++) {
            Fix x = Fix.FromRatio(spawn.Next(1024), 64);
            Fix z = Fix.FromRatio(spawn.Next(1024), 64);
            Check(mesh.TryLocate(new Fix3(x, 0, z), side, out starts[i]));
        }

        Console.WriteLine($"{walkers} walkers on {mesh.TriangleCount} sloped triangles");
        Check(mesh.TryLocate(vertices[0], 0, out var first));
        Check(mesh.TryLocate(vertices[^1], 0, out var last));
        bool reverse = false;
        Measure("mesh retarget", 4, () => {
            reverse = !reverse;
            routes.SetGoal(reverse ? first : last);
        });
        Check(routes.Reachable(first.Triangle));
        Fix step = Fix.FromRatio(1, 16);
        Measure("mesh crowd step", 4, () => {
            for (int i = 0; i < crowd.Length; i++) {
                crowd[i] = routes.Advance(crowd[i], step);
            }
        }, () => starts.CopyTo(crowd, 0));
        Check(crowd[0] != starts[0] && routes.Advance(crowd[0], 100) == last);

        var shove = new Fix2(Fix.FromRatio(1, 4), -step);
        Measure("mesh knockback", 4, () => {
            for (int i = 0; i < crowd.Length; i++) {
                crowd[i] = mesh.Move(crowd[i], shove);
            }
        }, () => starts.CopyTo(crowd, 0));
        Check(crowd[0] != starts[0] && mesh.TryLocate(crowd[0].Position, 0, out _));

        Fix reach = Fix.FromRatio(1, 2);
        var grid = new SpatialGrid<int>(default, reach, side * 2, side * 2, walkers);
        var points = starts.Select(at => new Fix2(at.Position.X, at.Position.Z)).ToArray();
        int hits = 0;
        Measure("grid rebuild + queries", 4, () => {
            grid.Clear();
            for (int i = 0; i < points.Length; i++) {
                grid.Add(i, points[i]);
            }
            hits = 0;
            foreach (var point in points) {
                foreach (var other in grid.Within(point, reach)) {
                    hits++;
                }
            }
        });
        Check(hits > walkers && hits < walkers * walkers);
        Console.WriteLine($"  {walkers} queries, radius {reach}, {hits} hits including self");
    }
}
