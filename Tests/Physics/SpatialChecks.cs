using System.Numerics;
using Unified;
using static Unified.Tests.Assertions;

namespace PhysicsTests;

internal static class SpatialChecks {
    public static void Run() {
        SpatialQueries();
        CrowdedOverlap();
        TerrainLifetime();
        CorrectedTerrain();
        DistinctGeometry();
    }

    private static void DistinctGeometry() {
        static ulong Tile(int[] triangles) {
            using var frame = new OwnedFrame();
            var world = frame.EnablePhysics(Vector3.Zero);
            ReadOnlySpan<Vector3> corners = [new(-1, 0, -1), new(-1, 0, 1), new(1, 0, -1), new(1, 0, 1)];
            world.Add(frame.Create(), new Terrain(corners, triangles));
            return frame.MatchDigest();
        }

        // The same square split along opposite diagonals. Bounds, pose, material and area agree.
        ulong first = Tile([0, 1, 2, 2, 1, 3]);
        Check(first == Tile([0, 1, 2, 2, 1, 3]));
        Check(first != Tile([0, 1, 3, 0, 3, 2]));
    }

    private static void SpatialQueries() {
        using var frame = new OwnedFrame();
        var physics = frame.EnablePhysics(Vector3.Zero);
        var first = frame.Create();
        var second = frame.Create();
        frame.Destroy(first);
        first = frame.Create();
        Check(first.Index < second.Index && first.Generation > second.Generation);
        var sphere = Body.Sphere(Vector3.Zero, 1, Motion.Static);
        physics.Add(second, sphere with { Category = 2 });
        physics.Add(first, sphere with { IsSensor = true });
        var origin = new Vector3(-3, 0, 0);
        var segment = new Vector3(6, 0, 0);
        Check(physics.Raycast(origin, segment, out var hit) && hit.Entity == first);
        Check(Vector3.Distance(hit.Point, -Vector3.UnitX) < 0.001f && MathF.Abs(hit.Fraction - 1f / 3) < 0.001f);
        Check(physics.Raycast(origin, segment, out hit, includeSensors: false) && hit.Entity == second);
        Check(physics.Raycast(origin, segment, out hit, mask: 2) && hit.Entity == second);
        Check(!physics.Raycast(origin, segment, out _, mask: 4));
        var graze = origin + Vector3.UnitY * 1.15f;
        Check(!physics.Raycast(graze, segment, out _));
        Check(physics.SphereCast(graze, 0.25f, segment, out var swept) && swept.Entity == first);
        Check(swept.Fraction is > 0.4f and < 0.45f);
        Check(physics.SphereCast(graze, 0.25f, segment, out hit, includeSensors: false) && hit.Entity == second);
        Check(physics.SphereCast(graze, 0.25f, segment, out hit, mask: 2) && hit.Entity == second);
        Check(!physics.SphereCast(graze, 0.25f, segment, out _, mask: 4));
        Throws<ArgumentOutOfRangeException>(() => physics.SphereCast(origin, -1, segment, out _));
        Throws<ArgumentOutOfRangeException>(() => physics.SphereCast(origin, float.NaN, segment, out _));
        Throws<ArgumentOutOfRangeException>(() => physics.SphereCast(origin, 1, Vector3.Zero, out _));

        var beyond = frame.Create();
        physics.Add(beyond, Body.Sphere(Vector3.UnitX * 4, 0.5f, Motion.Static));
        Check(physics.Raycast(Vector3.Zero, segment, out hit) && hit.Entity == beyond);
        Check(physics.SphereCast(Vector3.Zero, 0.25f, segment, out hit) && hit.Entity == beyond);
        frame.Destroy(beyond);

        Span<Entity> hits = stackalloc Entity[3];
        hits[0] = second;
        Check(!physics.TryOverlapSphere(Vector3.Zero, 2, [], out int total) && total == 2);
        Check(!physics.TryOverlapSphere(Vector3.Zero, 2, hits[..1], out int count) && count == 2 && hits[0] == second);
        Check(physics.TryOverlapSphere(Vector3.Zero, 2, hits, out count) && count == 2 && hits[..count].SequenceEqual([first, second]));
        Check(physics.TryOverlapSphere(Vector3.Zero, 2, hits, out count, 2) && count == 1 && hits[0] == second);
        Check(physics.TryOverlapSphere(Vector3.Zero, 2, hits, out count, includeSensors: false) && count == 1 && hits[0] == second);
        var many = new Entity[256];
        Check(physics.TryOverlapSphere(Vector3.Zero, 2, many, out count) && many.AsSpan(0, count).SequenceEqual([first, second]));

        using var verified = new OwnedFrame();
        frame.CopyTo(verified);
        physics.SetPose(second, -Vector3.UnitX, Quaternion.Identity);
        Check(physics.Raycast(origin, segment, out hit) && hit.Entity == second);
        Check(verified.Physics().Raycast(origin, segment, out hit) && hit.Entity == first);
        frame.Destroy(second);
        Check(physics.Raycast(origin, segment, out hit) && hit.Entity == first);
        frame.Destroy(first);
        Check(!physics.Raycast(origin, segment, out _));

        verified.CopyTo(frame);
        Check(physics.Raycast(origin, segment, out hit) && hit.Entity == first);
        Check(physics.SphereCast(graze, 0.25f, segment, out hit) && hit == swept);
        physics.SetEnabled(first, false);
        Check(!physics.Read(first).Enabled && physics.Raycast(origin, segment, out hit) && hit.Entity == second);
        physics.SetEnabled(first, true);
        Check(physics.Read(first).Enabled && physics.Raycast(origin, segment, out hit) && hit.Entity == first);
    }

    private static void CrowdedOverlap() {
        using var frame = new OwnedFrame();
        var world = frame.EnablePhysics(Vector3.Zero);
        var entities = Enumerable.Range(0, 257).Select(_ => frame.Create()).ToArray();
        for (int i = entities.Length - 1; i >= 0; i--) {
            world.Add(entities[i], Body.Sphere(Vector3.Zero, 1, Motion.Static));
        }

        // The large-query path reuses its buffer. An undersized call must leave the entire caller buffer intact.
        var hits = new Entity[entities.Length];
        Array.Fill(hits, entities[^1]);
        Check(!world.TryOverlapSphere(Vector3.Zero, 1, hits.AsSpan(1), out int count));
        Check(count == entities.Length && hits.All(hit => hit == entities[^1]));
        Check(world.TryOverlapSphere(Vector3.Zero, 1, hits, out count));
        Check(count == entities.Length && hits.SequenceEqual(entities));
        world.SetEnabled(entities[0], false);
        Check(world.TryOverlapSphere(Vector3.Zero, 1, hits, out count));
        Check(count == entities.Length - 1 && hits.AsSpan(0, count).SequenceEqual(entities.AsSpan(1)));
        Check(world.TryOverlapSphere(Vector3.Zero, 1, hits, out count, mask: 0) && count == 0);
    }

    private static void CorrectedTerrain() {
        static void Tile(PhysicsWorld world, Entity entity, float x, float height) {
            ReadOnlySpan<Vector3> points = [new(-1, height, -1), new(0, height, 1), new(1, height, -1)];
            world.Add(entity, new Terrain(points, [0, 1, 2]) { Position = new Vector3(x, 0, 0) });
        }

        static Session<int> Start() {
            Entity left = default;
            return new Session<int>(
                1,
                frame => {
                    var physics = frame.EnablePhysics(Vector3.Zero);
                    left = frame.Create();
                    Tile(physics, left, -3, 0);
                    physics.Add(frame.Create(), Body.Box(Vector3.Zero, Vector3.One, Motion.Static));
                    Tile(physics, frame.Create(), 3, 2);
                },
                frame => {
                    var physics = frame.Physics();
                    if (frame.Tick == 1) {
                        // Replace the first mesh while a hull and a later mesh keep their native slots.
                        Check(physics.Remove(left));
                        Tile(physics, left, -3, frame.Input(0));
                    }
                    physics.Step();
                    ReadOnlySpan<int> probes = [-3, 0, 3];
                    foreach (int x in probes) {
                        Check(physics.Raycast(new Vector3(x, 5, 0), -10 * Vector3.UnitY, out var hit));
                        frame.Emit(hit.Point.Y);
                    }
                }
            );
        }

        using var clean = Start();
        using var late = Start();
        Check(StateHash.Match(clean.Verified) == StateHash.Match(late.Verified));
        var expected = new List<TickEvent<float>>();
        var actual = new List<TickEvent<float>>();
        clean.Events<float>().Confirmed += expected.Add;
        late.Events<float>().Confirmed += actual.Add;
        for (int tick = 1; tick <= 3; tick++) {
            clean.Submit(tick, 0, tick == 1 ? -1 : 0);
            Check(clean.Advance() && late.Advance());
        }
        late.Submit(1, 0, -1);
        late.Reconcile();
        // Correct again from the saved replacement itself.
        late.Submit(2, 0, 0);
        late.Submit(3, 0, 0);
        late.Reconcile();
        Check(late.ReplayedTicks == 5 && actual.Count == 9 && actual.SequenceEqual(expected));
        Check(StateHash.Match(clean.Verified) == StateHash.Match(late.Verified));
        float[] heights = [-1, 1, 2];
        foreach (var hit in actual) {
            Check(MathF.Abs(hit.Value - heights[hit.Index]) < 0.001f);
        }
    }

    private static void TerrainLifetime() {
        using var frame = new OwnedFrame();
        using var original = new OwnedFrame();
        using var pending = new OwnedFrame();
        using var fresh = new OwnedFrame();
        var world = frame.EnablePhysics(-Vector3.UnitY * 10);
        var floor = frame.Create();
        var ball = frame.Create();
        Vector3[] vertices = [new(-2, 0, -2), new(-2, 0, 2), new(2, 0, -2), new(2, 0, 2)];
        int[] triangles = [0, 1, 2, 2, 1, 3];
        Throws<ArgumentException>(() => world.Add(floor, new Terrain(vertices, [0, 1])));
        Throws<ArgumentException>(() => world.Add(floor, new Terrain(vertices, [0, 1, 4])));
        Throws<ArgumentException>(() => world.Add(floor, new Terrain(vertices, [0, 0, 0])));
        Check(!world.Has(floor));
        world.Add(floor, new Terrain(vertices, triangles) { Category = 2 });
        world.Add(ball, Body.Sphere(new Vector3(0, 0.495f, 0), 0.5f));
        world.Step();
        var enter = new PhysicsEvent(floor, ball, false, ContactPhase.Enter);
        Check(world.Events.SequenceEqual([enter]));
        frame.CopyTo(original);

        static float Height(PhysicsWorld physics, Entity expected) {
            var origin = new Vector3(0.3f, 2, 0.4f);
            Check(physics.Raycast(origin, -4 * Vector3.UnitY, out var hit, mask: 2) && hit.Entity == expected);
            return hit.Point.Y;
        }

        // Change the source data and replace the surface while a contact is active.
        for (int i = 0; i < vertices.Length; i++) {
            vertices[i].Y = -1;
        }
        Check(MathF.Abs(Height(world, floor)) < 0.001f);
        Check(world.Remove(floor));
        world.Add(floor, new Terrain(vertices, triangles) { Category = 2 });
        Check(MathF.Abs(Height(world, floor) + 1) < 0.001f);
        frame.CopyTo(pending);
        pending.CopyTo(fresh);
        pending.Dispose();
        original.CopyTo(frame);
        original.Dispose();
        Check(MathF.Abs(Height(world, floor)) < 0.001f);
        world.Step();
        Check(world.Events.SequenceEqual([enter with { Phase = ContactPhase.Stay }]));
        frame.Dispose();

        // This checkpoint is now the sole owner of the replacement geometry.
        Check(MathF.Abs(Height(fresh.Physics(), floor) + 1) < 0.001f);
        fresh.Physics().Step();
        Check(fresh.Physics().Events.SequenceEqual([enter with { Phase = ContactPhase.Exit }]));
    }
}
