using Godot;
using Unified;
using Unified.Godot;

namespace Playground;

public partial class Main {
    private StaticLevel? _level;

    private static StaticLevel Bake() {
        var scene = GD.Load<PackedScene>("res://View/Bumpers.tscn").Instantiate<Node3D>();
        try {
            return LevelBaker.Bake(scene);
        } finally {
            scene.Free();
        }
    }

    private static MeshInstance3D Bumper(LevelCollider shape) {
        static Vector3 Point(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
        var size = shape.Size;
        var q = shape.Rotation;
        Mesh mesh = shape.Shape switch {
            LevelShape.Box => new BoxMesh { Size = 2 * Point(size) },
            LevelShape.Sphere => new SphereMesh { Radius = size.X, Height = 2 * size.X },
            LevelShape.Capsule => new CapsuleMesh { Radius = size.X, Height = 2 * (size.X + size.Y) },
            _ => Outline(shape)
        };
        return new MeshInstance3D {
            Mesh = mesh,
            Position = Point(shape.Position),
            Quaternion = new Quaternion(q.X, q.Y, q.Z, q.W),
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("dd729b") }
        };

        static Mesh Outline(LevelCollider shape) {
            using Shape3D surface = shape.Shape == LevelShape.Convex
                ? new ConvexPolygonShape3D { Points = shape.Vertices.Select(Point).ToArray() }
                : new ConcavePolygonShape3D { Data = shape.Indices.Select(i => Point(shape.Vertices[i])).ToArray() };
            return surface.GetDebugMesh();
        }
    }
}
