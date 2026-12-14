using Godot;
using Point = System.Numerics.Vector3;
using Rotation = System.Numerics.Quaternion;

namespace Unified.Godot;

/// <summary>Extract static shapes, markers and a saved walk mesh from an authored subtree without running the scene.</summary>
public static partial class LevelBaker {
    public static StaticLevel Bake(Node3D root) {
        ArgumentNullException.ThrowIfNull(root);
        List<LevelCollider> shapes = [];
        List<LevelMarker> markers = [];
        WalkMesh? mesh = null;
        Visit(root, Transform3D.Identity, ".");
        return new StaticLevel([.. shapes], [.. markers], mesh);

        void Visit(Node node, Transform3D parent, string path) {
            var transform = node is Node3D spatial
                ? spatial.TopLevel ? spatial.Transform : parent * spatial.Transform
                : Transform3D.Identity;
            switch (node) {
                case CollisionShape3D { Disabled: false } shape:
                    if (shape.GetParent() is not StaticBody3D body || body is AnimatableBody3D) {
                        throw new InvalidDataException($"{path} must be a direct child of a static body.");
                    }
                    shapes.Add(Collider(path, shape.Shape, body, transform));
                    break;
                case CollisionPolygon3D { Disabled: false }:
                    throw new InvalidDataException($"{path} needs a supported CollisionShape3D.");
                case Marker3D marker:
                    markers.Add(Marker(root, marker, path, transform));
                    break;
                case NavigationRegion3D { Enabled: true } region:
                    if (mesh != null) {
                        throw new InvalidDataException($"{path} is a second navigation region. Bake a single region for the level.");
                    }
                    mesh = Navigation(path, region.NavigationMesh, transform);
                    break;
            }
            foreach (var child in node.GetChildren()) {
                Visit(child, transform, node == root ? child.Name.ToString() : $"{path}/{child.Name}");
            }
        }
    }

    private static Point PointAt(Vector3 value) => new(value.X, value.Y, value.Z);

    private static Rotation Orientation(string path, Basis basis, out Vector3 scale) {
        scale = basis.Scale;
        if (!basis.IsFinite() || scale.X <= 0 || scale.Y <= 0 || scale.Z <= 0 || basis.Determinant() <= 0) {
            throw new InvalidDataException($"{path} requires a finite, non-mirrored transform with positive scale.");
        }
        var axes = new Basis(basis.X / scale.X, basis.Y / scale.Y, basis.Z / scale.Z);
        if (!axes.IsEqualApprox(axes.Orthonormalized())) {
            throw new InvalidDataException($"{path} has shear. Move nonuniform scale to the shape.");
        }
        var q = axes.GetRotationQuaternion().Normalized();
        return new Rotation(q.X, q.Y, q.Z, q.W);
    }

    private static LevelCollider Collider(string path, Shape3D shape, StaticBody3D body, Transform3D transform) {
        var rotation = Orientation(path, transform.Basis, out var scale);
        var position = PointAt(transform.Origin);
        var material = body.PhysicsMaterialOverride;
        if (material is { Rough: true } or { Absorbent: true } ||
            body.ConstantLinearVelocity != Vector3.Zero || body.ConstantAngularVelocity != Vector3.Zero) {
            throw new InvalidDataException($"{path} requires a stationary surface with simple friction and bounce.");
        }
        if (shape is SphereShape3D or CapsuleShape3D && !scale.IsEqualApprox(Vector3.One * scale.X)) {
            throw new InvalidDataException($"{path} requires uniform scale.");
        }
        var collider = shape switch {
            BoxShape3D box => new LevelCollider(path, LevelShape.Box, position, rotation) { Size = PointAt(box.Size * scale / 2) },
            SphereShape3D sphere => new LevelCollider(path, LevelShape.Sphere, position, rotation) {
                Size = new Point(sphere.Radius * scale.X, 0, 0)
            },
            CapsuleShape3D capsule => new LevelCollider(path, LevelShape.Capsule, position, rotation) {
                Size = new Point(capsule.Radius * scale.X, (capsule.Height / 2 - capsule.Radius) * scale.Y, 0)
            },
            CylinderShape3D cylinder => new LevelCollider(path, LevelShape.Convex, position, rotation) {
                Vertices = [.. Cylinder(cylinder, scale)]
            },
            ConvexPolygonShape3D hull => new LevelCollider(path, LevelShape.Convex, position, rotation) {
                Vertices = [.. hull.Points.Select(v => PointAt(v * scale))]
            },
            ConcavePolygonShape3D { BackfaceCollision: false } surface => Surface(path, position, rotation, scale, surface),
            HeightMapShape3D field => HeightMap(path, position, rotation, scale, field),
            _ => throw new InvalidDataException($"{path} has a missing, two-sided or unsupported shape ({shape?.GetClass()}).")
        };
        return collider with {
            Friction = material?.Friction ?? 0.6f,
            Restitution = material?.Bounce ?? 0,
            Category = body.CollisionLayer,
            Mask = body.CollisionMask
        };
    }

    private static IEnumerable<Point> Cylinder(CylinderShape3D cylinder, Vector3 scale) {
        const int sides = 16;
        for (int i = 0; i < sides; i++) {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / sides);
            float x = cylinder.Radius * scale.X * cos;
            float y = cylinder.Height * scale.Y * 0.5f;
            float z = cylinder.Radius * scale.Z * sin;
            yield return new Point(x, y, z);
            yield return new Point(x, -y, z);
        }
    }

    private static LevelCollider Surface(string path, Point position, Rotation rotation, Vector3 scale, ConcavePolygonShape3D surface) {
        var faces = surface.GetFaces();
        if (faces.Length % 3 != 0) {
            throw new InvalidDataException($"{path} needs complete triangles.");
        }
        Dictionary<Point, int> ids = [];
        List<Point> points = [];
        var indices = new int[faces.Length];
        for (int i = 0; i < faces.Length; i++) {
            var point = PointAt(faces[i] * scale);
            if (ids.TryAdd(point, points.Count)) {
                points.Add(point);
            }
            // Change clockwise front faces to counterclockwise.
            indices[i + 2 - 2 * (i % 3)] = ids[point];
        }
        return new LevelCollider(path, LevelShape.Triangles, position, rotation) { Vertices = [.. points], Indices = [.. indices] };
    }

    private static LevelCollider HeightMap(string path, Point position, Rotation rotation, Vector3 scale, HeightMapShape3D field) {
        int width = field.MapWidth;
        int depth = field.MapDepth;
        var heights = field.MapData;
        if (width < 2 || depth < 2 || (long)width * depth != heights.Length) {
            throw new InvalidDataException($"{path} needs a complete height field.");
        }
        var points = new Point[heights.Length];
        List<int> indices = [];
        for (int z = 0; z < depth; z++) {
            for (int x = 0; x < width; x++) {
                int i = z * width + x;
                var point = new Vector3(x - (width - 1) * 0.5f, heights[i], z - (depth - 1) * 0.5f);
                points[i] = PointAt(point * scale);
                if (x + 1 < width && z + 1 < depth) {
                    indices.AddRange([i, i + width, i + 1, i + 1, i + width, i + width + 1]);
                }
            }
        }
        return new LevelCollider(path, LevelShape.Triangles, position, rotation) { Vertices = [.. points], Indices = [.. indices] };
    }
}
