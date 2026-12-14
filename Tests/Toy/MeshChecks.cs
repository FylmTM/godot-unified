using Unified;
using static Unified.Tests.Assertions;

namespace Toy;

internal static class MeshChecks {
    public static void Run() {
        var mesh = Floors();
        Check(mesh.TriangleCount == 12);
        Check(new WalkMesh(mesh.Vertices, mesh.Triangles).ContentHash == mesh.ContentHash);
        Throws<ArgumentException>(() => new WalkMesh(mesh.Vertices, [0, 1]));
        Throws<ArgumentException>(() => new WalkMesh(mesh.Vertices, [0, 1, -1]));
        Throws<ArgumentException>(() => new WalkMesh(mesh.Vertices, [0, 1, 1]));
        Throws<ArgumentException>(() => new WalkMesh(mesh.Vertices, [0, 1, 2, 2, 1, 0]));
        Throws<ArgumentException>(() => new WalkMesh(mesh.Vertices, [0, 1, 2, 2, 3, 0, 2, 3, 0]));
        Throws<ArgumentException>(() => new WalkMesh([new(0, 0, 0), new(1, 0, 0), new(0, 32768, 1)], [0, 1, 2]));
        Throws<ArgumentOutOfRangeException>(() => mesh.TryNearest(default, -1, out _));

        Check(mesh.TryLocate(new(1, 0, 1), 0, out var start) && start.Triangle == 0);
        Check(mesh.TryLocate(new(3, 0, 1), 1, out var ramp) && ramp.Position.Y == 1);
        Check(mesh.TryLocate(new(1, 3, 1), 2, out var upper) && upper.Position.Y == 5);
        Check(mesh.TryLocate(new(5, 2, 5), 0, out var goal));
        Check(mesh.Connected(start.Triangle, goal.Triangle) && !mesh.Connected(start.Triangle, upper.Triangle));
        Check(!mesh.TryLocate(new(1, 3, 1), 1, out _));
        Check(!mesh.TryLocate(new(3, 2, 3), 5, out _));
        Check(!mesh.TryLocate(new(Fix.FromRaw(long.MinValue), 0, 1), 0, out _));
        Check(!mesh.TryNearest(new(-2, 0, 1), 1, out _));
        Check(mesh.TryNearest(new(-1, 0, 1), 1, out var near) && near.Position == new Fix3(0, 0, 1));

        var routes = new MeshRoutes(mesh);
        Check(!routes.Reachable(start.Triangle) && routes.Advance(start, 1) == start);
        routes.SetGoal(goal);
        Check(routes.Cost(start.Triangle) > 0 && routes.Cost(goal.Triangle) == 0 && routes.Cost(upper.Triangle) == null);
        Check(routes.Advance(upper, 3) == upper && routes.Advance(start, 100) == goal);
        Throws<ArgumentOutOfRangeException>(() => routes.Advance(start, -1));
        var forged = start with { Triangle = int.MaxValue };
        Check(routes.Advance(forged, 1) == forged);
        routes.SetGoal(forged);
        Check(!routes.Reachable(start.Triangle));
        routes.SetGoal(goal);
        WalkAroundCorner(mesh, routes, start, goal);
        routes.SetGoal(start);
        var nearby = new MeshLocation(start.Triangle, new Fix3(2, 0, 1));
        routes.SetGoal(nearby);
        Check(routes.Advance(start, 1) == nearby);
        Projections();
        Movement(mesh, start, upper);
        CrowdChecks.Run(mesh);
        Replay(mesh, start, goal, upper);
    }

    private static void Projections() {
        // The rounded orthogonal projection of (1, 1) onto x + z/2 = 1 is outside.
        var flat = new WalkMesh([new(0, 0, 0), new(1, 0, 0), new(0, 0, 2)], [0, 1, 2]);
        Check(flat.TryNearest(new(1, 0, 1), 1, out var snapped));
        Check(snapped.Position.IsWithin(new(1, 0, 1), Fix.FromRatio(45, 100)));
        Check(flat.TryLocate(snapped.Position, 0, out var exact) && exact == snapped);
        Check(flat.TryLocate(default, 0, out var corner));
        Check(flat.Move(corner, new(1, 1)) == snapped);
        for (int w = 1; w <= 6; w++) {
            for (int d = 1; d <= 6; d++) {
                var ramp = new WalkMesh([new(0, 0, 0), new(-w, 1, 0), new(0, -2, d)], [0, 1, 2]);
                for (int x = 1; x <= w; x++) {
                    for (int z = 1; z <= d; z++) {
                        Check(ramp.TryNearest(new(-x, 0, z), 10, out var projected));
                        Check(ramp.TryLocate(projected.Position, 0, out var floor) && floor == projected);
                    }
                }
            }
        }
    }

    private static void Movement(WalkMesh mesh, MeshLocation start, MeshLocation upper) {
        Check(mesh.Move(start, default) == start);
        Check(mesh.Move(start, new(4, 0)).Position == new Fix3(5, 2, 1));
        Check(mesh.Move(start, new(3, -3)).Position == new Fix3(4, 2, 0));
        Check(mesh.Move(start, new(10, -5)).Position == new Fix3(6, 2, 0));
        Check(mesh.Move(start, new(0, 10)).Position == new Fix3(1, 0, 2));
        Check(mesh.Move(upper, new(4, 0)).Position == new Fix3(2, 5, 1));
        // A straight jump across the missing floor would end on the far walkway.
        Check(mesh.Move(start, new(4, 4)).Position == new Fix3(5, 2, 2));
        var outside = start with { Position = new(-1, 0, 0) };
        Check(mesh.Move(outside, new(1, 0)) == outside);
        Throws<ArgumentOutOfRangeException>(() => mesh.Move(start, new(Fix.FromRaw(long.MinValue), 0)));

        // The tangent to 2x + z = 5 rounds outside. It must keep sliding past both seams.
        var angled = new WalkMesh([
            new(0, 0, 0), new(2, 0, 1), new(-1, 0, 2), new(1, 0, 3),
            new(-2, 0, 4), new(0, 0, 5), new(-3, 0, 6), new(-1, 0, 7)
        ], [0, 1, 3, 0, 3, 2, 2, 3, 5, 2, 5, 4, 4, 5, 7, 4, 7, 6]);
        Check(angled.TryLocate(new(1, 0, 1), 0, out var inside));
        var slide = angled.Move(inside, new(3, 7));
        Check(slide.Position.IsWithin(new(Fix.FromRatio(-2, 5), 0, Fix.FromRatio(29, 5)), Fix.FromRaw(2)));
        Check(angled.TryLocate(slide.Position, 0, out _));
    }

    private static void WalkAroundCorner(WalkMesh mesh, MeshRoutes routes, MeshLocation start, MeshLocation goal) {
        Fix stride = Fix.FromRatio(1, 8);
        var at = start;
        for (int step = 0; step < 128 && at != goal; step++) {
            var next = routes.Advance(at, stride);
            Check(next != at && next.Position.IsWithin(at.Position, stride + Fix.FromRaw(2)));
            Check(mesh.TryLocate(next.Position, 0, out _));
            Check(next.Position.X >= 4 || next.Position.Z <= 2);
            Check(routes.Cost(next.Triangle) <= routes.Cost(at.Triangle));
            at = next;
        }
        Check(at == goal);
    }

    private static void Replay(WalkMesh mesh, MeshLocation start, MeshLocation goal, MeshLocation upper) {
        Match<MeshLocation, bool> Start() {
            var routes = new MeshRoutes(mesh);
            return new(1, frame => frame.State = start, frame => {
                routes.SetGoal(frame.Input(0) ? goal : upper);
                frame.State = routes.Advance(frame.State, 1);
                frame.Emit(frame.State.Triangle);
            });
        }
        using var clean = Start();
        using var late = Start();
        var expected = new List<TickEvent<int>>();
        var actual = new List<TickEvent<int>>();
        clean.Session.Events<int>().Confirmed += expected.Add;
        late.Session.Events<int>().Confirmed += actual.Add;
        for (int tick = 1; tick <= 8; tick++) {
            clean.Session.Submit(tick, 0, true);
            Check(clean.Session.Advance() && late.Session.Advance());
        }
        Check(late.Predicted == start && clean.Predicted != start);
        for (int tick = 1; tick <= 8; tick++) {
            late.Session.Submit(tick, 0, true);
        }
        late.Session.Reconcile();
        Check(late.Session.ReplayedTicks == 8 && expected.SequenceEqual(actual));
        Check(StateHash.Match(late.Session.Verified) == StateHash.Match(clean.Session.Verified));
    }

    // A ramp runs east to a walkway that turns south. A disconnected balcony overlaps the starting floor.
    private static WalkMesh Floors() {
        Fix3[] vertices = [
            new(0, 0, 0), new(2, 0, 0), new(2, 0, 2), new(0, 0, 2),
            new(4, 2, 0), new(4, 2, 2), new(6, 2, 0), new(6, 2, 2),
            new(4, 2, 4), new(6, 2, 4), new(4, 2, 6), new(6, 2, 6),
            new(0, 5, 0), new(2, 5, 0), new(2, 5, 2), new(0, 5, 2)
        ];
        return new WalkMesh(vertices, [
            0, 1, 2, 0, 3, 2,   1, 4, 5, 1, 5, 2,   4, 6, 7, 4, 7, 5,
            5, 7, 9, 5, 9, 8,   8, 9, 11, 8, 11, 10,   12, 13, 14, 12, 14, 15
        ]);
    }
}
