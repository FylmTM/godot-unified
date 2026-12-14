using Godot;

namespace Unified.Godot;

public static partial class LevelBaker {
    private static WalkMesh Navigation(string path, NavigationMesh? mesh, Transform3D transform) {
        if (mesh == null || mesh.GetPolygonCount() == 0) {
            throw new InvalidDataException($"{path} needs a saved navigation mesh.");
        }

        Fix Coordinate(float value) {
            if (!(MathF.Abs(value) <= 32767)) {
                throw new InvalidDataException($"{path} has a vertex outside navigation bounds.");
            }
            return Fix.FromRaw((long)Math.Round((double)value * Fix.Scale, MidpointRounding.AwayFromZero));
        }

        var source = mesh.GetVertices();
        Dictionary<Fix3, int> ids = [];
        List<Fix3> points = [];
        var remap = new int[source.Length];
        for (int i = 0; i < source.Length; i++) {
            var v = transform * source[i];
            var point = new Fix3(Coordinate(v.X), Coordinate(v.Y), Coordinate(v.Z));
            if (ids.TryAdd(point, points.Count)) {
                points.Add(point);
            }
            remap[i] = ids[point];
        }

        List<int> triangles = [];
        for (int i = 0; i < mesh.GetPolygonCount(); i++) {
            int[] face = mesh.GetPolygon(i);
            for (int j = 0; j < face.Length; j++) {
                if ((uint)face[j] >= remap.Length) {
                    throw new InvalidDataException($"{path} polygon {i} refers to missing vertex {face[j]}.");
                }
                face[j] = remap[face[j]];
            }
            if (!Convex(points, face)) {
                throw new InvalidDataException($"{path} polygon {i} requires a strictly convex floor in XZ.");
            }
            for (int j = 2; j < face.Length; j++) {
                triangles.AddRange([face[0], face[j - 1], face[j]]);
            }
        }
        try {
            return new WalkMesh([.. points], [.. triangles]);
        } catch (ArgumentException error) {
            throw new InvalidDataException($"{path} has invalid navigation. {error.Message}", error);
        }
    }

    private static bool Convex(List<Fix3> points, int[] face) {
        if (face.Length < 3) {
            return false;
        }
        // Every other vertex must be strictly on the same side of each oriented edge.
        int winding = 0;
        for (int i = 0; i < face.Length; i++) {
            int next = (i + 1) % face.Length;
            var a = points[face[i]];
            var edge = points[face[next]] - a;
            for (int j = 0; j < face.Length; j++) {
                if (j == i || j == next) {
                    continue;
                }
                var v = points[face[j]] - a;
                int side = Int128.Sign((Int128)edge.X.Raw * v.Z.Raw - (Int128)edge.Z.Raw * v.X.Raw);
                if (side == 0 || winding != 0 && winding != side) {
                    return false;
                }
                winding = side;
            }
        }
        return true;
    }
}
