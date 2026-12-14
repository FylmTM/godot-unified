using System.Numerics;
using Unified;
using static Unified.Tests.Assertions;

namespace PhysicsTests;

internal static class LevelChecks {
    public static void Run() {
        var rotation = Quaternion.Identity;
        var ramp = new LevelCollider("Slope", LevelShape.Convex, Vector3.Zero, rotation) {
            Vertices = [new(-1, 0, -1), new(-1, 0, 1), new(1, 0, 0), new(0, 1, 0)],
            Category = 2,
            Friction = 0.75f
        };
        var floor = new LevelCollider("Floor", LevelShape.Box, new(0, -0.5f, 0), rotation) { Size = new(8, 0.5f, 8) };
        var spawn = new LevelMarker("P1", new(0, 2, 0), rotation);
        var mesh = new WalkMesh([new(0, 0, 0), new(0, 0, 1), new(1, 0, 1)], [0, 1, 2]);
        var level = new StaticLevel([ramp, floor], [spawn], mesh);
        byte[] file = level.Encode();
        var copy = StaticLevel.Decode(file);
        Check(file.SequenceEqual(copy.Encode()));
        Check(level.ContentHash == copy.ContentHash && copy.Colliders[0].Vertices.SequenceEqual(ramp.Vertices));
        Check(copy.Markers.Single() == spawn && copy.Navigation?.ContentHash == mesh.ContentHash);
        Check(level.ContentHash != new StaticLevel([ramp, floor], [spawn]).ContentHash);
        Check(level.ContentHash != new StaticLevel([ramp, floor], [spawn with { Path = "P2" }], mesh).ContentHash);
        Check(level.ContentHash != new StaticLevel([ramp with { Friction = 0.5f }, floor], [spawn], mesh).ContentHash);

        using var frame = new OwnedFrame();
        var physics = frame.EnablePhysics(new Vector3(0, -10, 0));
        var ids = copy.AddTo(frame);
        Check(physics.Raycast(spawn.Position, new(0, -5, 0), out var hit, mask: 2) && hit.Entity == ids[0]);
        Check(physics.Raycast(spawn.Position, new(0, -5, 0), out hit, mask: 1) && hit.Entity == ids[1]);
        var ball = frame.Create();
        physics.Add(ball, Body.Sphere(spawn.Position, 0.35f));
        using var saved = new OwnedFrame();
        frame.CopyTo(saved);
        ulong Run() {
            for (int i = 0; i < 80; i++) {
                frame.Physics().Step(1 / 60f);
            }
            return frame.MatchDigest();
        }
        ulong expected = Run();
        saved.CopyTo(frame);
        Check(Run() == expected);
        Console.WriteLine($"Level {copy.ContentHash:x16} replay {expected:x16}.");

        Throws<InvalidDataException>(() => StaticLevel.Decode(file.AsSpan(1)));
        Throws<InvalidDataException>(() => StaticLevel.Decode("{}"u8));
        Throws<InvalidDataException>(() => new StaticLevel([ramp], [spawn with { Path = ramp.Path }]));
        Throws<InvalidDataException>(() => new StaticLevel([ramp with { Vertices = [.. ramp.Vertices[..3], Vector3.Zero] }], []));
        Throws<InvalidDataException>(() => new StaticLevel([floor with { Size = Vector3.Zero }], []));
        Throws<InvalidDataException>(() => new StaticLevel([floor with { Rotation = default }], []));
        Throws<InvalidDataException>(() => new StaticLevel([floor with { Position = new(float.NaN) }], []));
        Throws<InvalidDataException>(() => new StaticLevel([floor with { Friction = -1 }], []));
        Throws<InvalidDataException>(() => new StaticLevel([floor with { Shape = LevelShape.Sphere }], []));
        Throws<InvalidDataException>(() => new StaticLevel([ramp with { Shape = LevelShape.Triangles, Indices = [0, 1, 4] }], []));
    }
}
