using Unified;
using static Unified.Tests.Assertions;

namespace Toy;

internal static class CrowdChecks {
    public static void Run(WalkMesh mesh) {
        Queries();
        CompareWithScan();
        Replay(mesh);
    }

    private static void Queries() {
        Throws<ArgumentOutOfRangeException>(() => new SpatialGrid<int>(default, 0, 3, 3, 4));
        Throws<ArgumentOutOfRangeException>(() => new SpatialGrid<int>(default, 1, -3, 3, 4));
        Throws<ArgumentOutOfRangeException>(() => new SpatialGrid<int>(default, 1, 3, 3, 0));
        var grid = new SpatialGrid<int>(new(-1, -1), 1, 3, 3, 4);
        Throws<ArgumentOutOfRangeException>(() => grid.Within(default, -1));
        grid.Add(3, new(1, 0));
        grid.Add(1, new(0, -1));
        grid.Add(2, new(0, -1));
        grid.Add(4, new(1, 1));
        Throws<InvalidOperationException>(() => grid.Add(5, default));
        var order = new List<int>();
        foreach (var hit in grid.Within(default, 1)) {
            order.Add(hit.Value);
            int duplicates = 0;
            foreach (var same in grid.Within(hit.Position, 0)) {
                Check(hit.Position == same.Position);
                duplicates++;
            }
            Check(duplicates == (hit.Value == 3 ? 1 : 2));
        }
        Check(order.SequenceEqual([1, 2, 3]));
        Throws<InvalidOperationException>(() => {
            foreach (var hit in grid.Within(default, 2)) {
                grid.Clear();
            }
        });
        Check(grid.Count == 0 && !grid.Within(default, 2).MoveNext());
        var min = Fix.FromRaw(long.MinValue);
        var max = Fix.FromRaw(long.MaxValue);
        grid.Add(1, new(min, 0));
        grid.Add(2, new(max, 0));
        var extreme = grid.Within(new(max, 0), max);
        Check(extreme.MoveNext() && extreme.Current.Value == 2 && !extreme.MoveNext());
    }

    private static void CompareWithScan() {
        var grid = new SpatialGrid<int>(new(-3, -3), Fix.FromRatio(3, 4), 8, 8, 128);
        var positions = new Fix2[grid.Capacity];
        var random = new RandomStream(83);
        Fix Coordinate() => Fix.FromRatio(random.Next(-96, 97), 16);
        for (int i = 0; i < positions.Length; i++) {
            positions[i] = new Fix2(Coordinate(), Coordinate());
            grid.Add(i, positions[i]);
        }
        var seen = new bool[grid.Count];
        for (int i = 0; i < 128; i++) {
            Array.Clear(seen);
            var center = new Fix2(Coordinate(), Coordinate());
            var radius = Fix.FromRatio(random.Next(96), 16);
            foreach (var hit in grid.Within(center, radius)) {
                Check(!seen[hit.Value] && hit.Position == positions[hit.Value]);
                seen[hit.Value] = true;
            }
            for (int j = 0; j < positions.Length; j++) {
                Check(seen[j] == positions[j].IsWithin(center, radius));
            }
        }
    }

    private static void Replay(WalkMesh mesh) {
        const int count = 3;
        Fix reach = 1;
        Fix push = Fix.FromRatio(1, 4);
        Match<Table<MeshLocation>, bool> Start() {
            var grid = new SpatialGrid<Handle<MeshLocation>>(default, reach, 6, 6, count);
            return new(1, frame => {
                frame.State = frame.CreateTable<MeshLocation>(count);
                var walkers = frame.Edit(frame.State);
                for (int i = 0; i < count; i++) {
                    var point = new Fix3(Fix.FromRatio(i + 1, 2), 0, 1);
                    Check(mesh.TryLocate(point, 0, out var spawn));
                    walkers.Add(spawn);
                }
            }, frame => {
                var walkers = frame.Edit(frame.State);
                grid.Clear();
                foreach (var id in walkers) {
                    var p = walkers.Read(id).Position;
                    grid.Add(id, new(p.X, p.Z));
                }

                // Separate from neighbors at their starting poses. A pulse adds knockback.
                var knockback = frame.Input(0) ? new Fix2(1, -2) : default;
                foreach (var id in walkers) {
                    ref var at = ref walkers.Edit(id);
                    var center = new Fix2(at.Position.X, at.Position.Z);
                    var delta = knockback;
                    foreach (var other in grid.Within(center, reach)) {
                        if (other.Value != id) {
                            delta += (center - other.Position).Normalized() * push;
                        }
                    }
                    at = mesh.Move(at, delta);
                    frame.Emit(at);
                }
            }, predict: _ => false);
        }

        using var clean = Start();
        using var delayed = Start();
        var expected = new List<TickEvent<MeshLocation>>();
        var actual = new List<TickEvent<MeshLocation>>();
        clean.Session.Events<MeshLocation>().Confirmed += expected.Add;
        delayed.Session.Events<MeshLocation>().Confirmed += actual.Add;
        for (int tick = 1; tick <= 4; tick++) {
            clean.Session.Submit(tick, 0, tick == 1);
            Check(clean.Session.Advance() && delayed.Session.Advance());
        }
        Check(expected.Count == count * 4 && expected[1].Value.Position == new Fix3(2, 0, 0));
        Check(expected[2].Value.Position == new Fix3(3, 1, 0));
        for (int tick = 1; tick <= 4; tick++) {
            delayed.Session.Submit(tick, 0, tick == 1);
        }
        delayed.Session.Reconcile();
        Check(delayed.Session.ReplayedTicks == 4 && expected.SequenceEqual(actual));
        Check(StateHash.Match(delayed.Session.Verified) == StateHash.Match(clean.Session.Verified));
    }
}
