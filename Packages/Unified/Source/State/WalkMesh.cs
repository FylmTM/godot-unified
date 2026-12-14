namespace Unified;

/// <summary>A point on one floor. Store the result of a mesh lookup or route step in the walker.</summary>
public readonly record struct MeshLocation(int Triangle, Fix3 Position);

/// <summary>Immutable walkable triangles in XZ with Y as height. Adjacent triangles must share vertex IDs.</summary>
public sealed partial class WalkMesh {
    internal readonly record struct Link(int To, Fix3 Portal, long Cost, int Edge);
    private readonly Fix3[] _vertices;
    private readonly int[] _triangles;
    private readonly Link[] _links;
    private readonly int[] _island;
    private readonly int[] _order;
    private readonly Bounds[] _bounds;

    public int TriangleCount => _triangles.Length / 3;
    public ReadOnlySpan<Fix3> Vertices => _vertices;
    public ReadOnlySpan<int> Triangles => _triangles;
    public ulong ContentHash { get; }

    public WalkMesh(ReadOnlySpan<Fix3> vertices, ReadOnlySpan<int> triangles) {
        if (triangles.IsEmpty || triangles.Length % 3 != 0) {
            throw new ArgumentException("Supply at least one complete triangle.", nameof(triangles));
        }
        _vertices = vertices.ToArray();
        _triangles = triangles.ToArray();
        StateHash key = default;
        key.Add(vertices.Length);
        for (int i = 0; i < vertices.Length; i++) {
            if (!InRange(vertices[i])) {
                throw new ArgumentException($"Vertex {i} is outside ±32767 units.", nameof(vertices));
            }
            key.AddValue(vertices[i]);
        }

        // Canonical winding allows each shared edge to be checked in both directions.
        var centers = new Fix3[TriangleCount];
        key.Add(TriangleCount);
        for (int i = 0; i < TriangleCount; i++) {
            var face = _triangles.AsSpan(3 * i, 3);
            foreach (int index in face) {
                if ((uint)index >= vertices.Length) {
                    throw new ArgumentException($"Triangle {i} references missing vertex {index}.", nameof(triangles));
                }
            }
            var a = vertices[face[0]];
            var b = vertices[face[1]];
            var c = vertices[face[2]];
            Int128 area = Orient(a, b, c);
            if (area == 0) {
                throw new ArgumentException($"Triangle {i} has no floor area in XZ.", nameof(triangles));
            }
            if (area < 0) {
                (face[1], face[2]) = (face[2], face[1]);
            }
            foreach (int index in face) {
                key.Add(index);
            }
            centers[i] = (a + b + c) / 3;
        }
        ContentHash = key.Value;

        _links = new Link[triangles.Length];
        Array.Fill(_links, new Link(-1, default, 0, -1));
        var edges = new Dictionary<(int, int), int>();
        for (int edge = 0; edge < _triangles.Length; edge++) {
            int a = _triangles[edge];
            int b = _triangles[edge % 3 == 2 ? edge - 2 : edge + 1];
            var pair = a < b ? (a, b) : (b, a);
            if (edges.TryAdd(pair, edge)) {
                continue;
            }
            int other = edges[pair];
            if (_links[other].To >= 0 || _triangles[other] == a) {
                throw new ArgumentException($"Edge {a}–{b} has overlapping faces or more than two neighbors.", nameof(triangles));
            }
            var portal = (vertices[a] + vertices[b]) / 2;
            int from = edge / 3;
            int to = other / 3;
            long cost = (portal - centers[from]).Length().Raw + (portal - centers[to]).Length().Raw;
            _links[edge] = new Link(to, portal, Math.Max(1, cost), edge);
            _links[other] = new Link(from, portal, Math.Max(1, cost), other);
        }
        _island = Islands();
        _order = Enumerable.Range(0, TriangleCount).ToArray();
        _bounds = BuildBounds(centers);
    }

    internal ReadOnlySpan<Link> Neighbors(int triangle) => _links.AsSpan(3 * triangle, 3);

    private int[] Islands() {
        var labels = new int[TriangleCount];
        Array.Fill(labels, -1);
        var pending = new Stack<int>();
        for (int i = 0; i < labels.Length; i++) {
            if (labels[i] != -1) {
                continue;
            }
            labels[i] = i;
            pending.Push(i);
            while (pending.TryPop(out int current)) {
                foreach (var link in Neighbors(current)) {
                    if (link.To >= 0 && labels[link.To] == -1) {
                        labels[link.To] = i;
                        pending.Push(link.To);
                    }
                }
            }
        }
        return labels;
    }

    public bool Connected(int from, int to) =>
        (uint)from < (uint)TriangleCount && (uint)to < (uint)TriangleCount && _island[from] == _island[to];

    // Keep coordinate differences within 32 unsigned bits. Cross products and weighted sums fit in Int128.
    private const long Limit = 32767 * Fix.Scale;
    private static bool InRange(Fix3 point) =>
        point.X.Raw is >= -Limit and <= Limit && point.Y.Raw is >= -Limit and <= Limit && point.Z.Raw is >= -Limit and <= Limit;

    private static Int128 Orient(Fix3 a, Fix3 b, Fix3 c) =>
        (Int128)(b.X.Raw - a.X.Raw) * (c.Z.Raw - a.Z.Raw) - (Int128)(b.Z.Raw - a.Z.Raw) * (c.X.Raw - a.X.Raw);

    private readonly record struct Bounds(long MinX, long MaxX, long MinZ, long MaxZ, int First, int Count, int End);

    // Flat bounding tree. Skipping a whole branch is one jump, without a stack or a per-query allocation.
    private Bounds[] BuildBounds(Fix3[] centers) {
        const int leafSize = 8;
        var nodes = new List<Bounds>();
        var byX = Comparer<int>.Create((a, b) => (centers[a].X, a).CompareTo((centers[b].X, b)));
        var byZ = Comparer<int>.Create((a, b) => (centers[a].Z, a).CompareTo((centers[b].Z, b)));
        Split(0, TriangleCount);
        return nodes.ToArray();

        void Split(int first, int count) {
            long minX = Limit, minZ = Limit, maxX = -Limit, maxZ = -Limit;
            for (int i = first; i < first + count; i++) {
                foreach (int index in _triangles.AsSpan(_order[i] * 3, 3)) {
                    var point = _vertices[index];
                    minX = Math.Min(minX, point.X.Raw);
                    maxX = Math.Max(maxX, point.X.Raw);
                    minZ = Math.Min(minZ, point.Z.Raw);
                    maxZ = Math.Max(maxZ, point.Z.Raw);
                }
            }
            int node = nodes.Count;
            nodes.Add(default);
            if (count > leafSize) {
                Array.Sort(_order, first, count, maxX - minX >= maxZ - minZ ? byX : byZ);
                Split(first, count / 2);
                Split(first + count / 2, count - count / 2);
                count = 0;
            }
            nodes[node] = new Bounds(minX, maxX, minZ, maxZ, first, count, nodes.Count);
        }
    }

    /// <summary>Choose the closest floor directly above or below the point, breaking ties by triangle index.</summary>
    public bool TryLocate(Fix3 point, Fix maxHeight, out MeshLocation result) => Find(point, maxHeight, false, out result);

    /// <summary>Project onto each floor in XZ, then choose the closest projected point within a 3D radius.</summary>
    public bool TryNearest(Fix3 point, Fix radius, out MeshLocation result) => Find(point, radius, true, out result);

    private bool Find(Fix3 point, Fix range, bool snap, out MeshLocation result) {
        ArgumentOutOfRangeException.ThrowIfNegative(range.Raw, nameof(range));
        result = new MeshLocation(-1, point);
        if (!InRange(point)) {
            return false;
        }
        Int128 best = (Int128)range.Raw * range.Raw;
        long radius = snap ? range.Raw : 0;
        for (int i = 0; i < _bounds.Length;) {
            ref readonly var box = ref _bounds[i++];
            if (box.MinX - point.X.Raw > radius || point.X.Raw - box.MaxX > radius ||
                box.MinZ - point.Z.Raw > radius || point.Z.Raw - box.MaxZ > radius) {
                i = box.End;
                continue;
            }
            for (int j = box.First; j < box.First + box.Count; j++) {
                int triangle = _order[j];
                if (!Project(triangle, point, snap, out var candidate)) {
                    continue;
                }
                Int128 distance = Square(candidate, point);
                if (distance < best || distance == best && (result.Triangle < 0 || triangle < result.Triangle)) {
                    best = distance;
                    result = new MeshLocation(triangle, candidate);
                }
            }
        }
        return result.Triangle >= 0;
    }

    private static Int128 Square(Fix3 a, Fix3 b) {
        Int128 dx = a.X.Raw - b.X.Raw, dy = a.Y.Raw - b.Y.Raw, dz = a.Z.Raw - b.Z.Raw;
        return dx * dx + dy * dy + dz * dz;
    }

    private bool Project(int triangle, Fix3 p, bool snap, out Fix3 result) {
        var a = _vertices[_triangles[3 * triangle]];
        var b = _vertices[_triangles[3 * triangle + 1]];
        var c = _vertices[_triangles[3 * triangle + 2]];
        Int128 u = Orient(b, c, p), v = Orient(c, a, p), w = Orient(a, b, p);
        if (u >= 0 && v >= 0 && w >= 0) {
            var height = Fix.Divide(u * a.Y.Raw + v * b.Y.Raw + w * c.Y.Raw, u + v + w);
            result = p with { Y = height };
            return true;
        }

        result = default;
        if (!snap) {
            return false;
        }
        Int128 best = Int128.MaxValue;
        if (u < 0) {
            Consider(b, c, p, ref best, ref result);
        }
        if (v < 0) {
            Consider(c, a, p, ref best, ref result);
        }
        if (w < 0) {
            Consider(a, b, p, ref best, ref result);
        }
        if (TryRound(triangle, result, p, out result)) {
            return true;
        }
        // An extremely narrow triangle may have no interior point at this precision.
        best = Int128.MaxValue;
        Choose(a, p, ref best, ref result);
        Choose(b, p, ref best, ref result);
        Choose(c, p, ref best, ref result);
        return true;
    }

    // A rounded point on a diagonal can land just outside, or at the wrong
    // height on a ramp. Use only points that an exact floor query accepts.
    private bool TryRound(int triangle, Fix3 rounded, Fix3 target, out Fix3 result) {
        if (Project(triangle, rounded, false, out result)) {
            return true;
        }
        Int128 best = Int128.MaxValue;
        for (long x = -1; x <= 1; x++) {
            for (long z = -1; z <= 1; z++) {
                var test = new Fix3(Fix.FromRaw(rounded.X.Raw + x), default, Fix.FromRaw(rounded.Z.Raw + z));
                if (Project(triangle, test, false, out var floor)) {
                    Choose(floor, target, ref best, ref result);
                }
            }
        }
        return best != Int128.MaxValue;
    }

    private static void Consider(Fix3 a, Fix3 b, Fix3 p, ref Int128 best, ref Fix3 result) {
        Int128 dx = b.X.Raw - a.X.Raw, dz = b.Z.Raw - a.Z.Raw;
        Int128 length = dx * dx + dz * dz;
        Int128 dot = (p.X.Raw - a.X.Raw) * dx + (p.Z.Raw - a.Z.Raw) * dz;
        Choose(Blend(a, b, Int128.Clamp(dot, 0, length), length), p, ref best, ref result);
    }

    private static void Choose(Fix3 candidate, Fix3 p, ref Int128 best, ref Fix3 result) {
        Int128 square = Square(candidate, p with { Y = candidate.Y });
        if (square < best) {
            best = square;
            result = candidate;
        }
    }

    // Round only the final coordinates. A 16-bit intermediate fraction loses small steps on long edges.
    internal static Fix3 Blend(Fix3 a, Fix3 b, Int128 part, Int128 total) => new(
        Fix.Divide(a.X.Raw * (total - part) + b.X.Raw * part, total),
        Fix.Divide(a.Y.Raw * (total - part) + b.Y.Raw * part, total),
        Fix.Divide(a.Z.Raw * (total - part) + b.Z.Raw * part, total)
    );

    // The link points out of the triangle nearer the goal. Approach it from the other side.
    internal Fix3 Crossing(int edge, Fix3 midpoint, Fix3 from, Fix3 goal) {
        var a = _vertices[_triangles[edge]];
        var b = _vertices[_triangles[edge % 3 == 2 ? edge - 2 : edge + 1]];
        if (Orient(a, b, from) == 0) {
            return from;
        }
        if (Orient(a, b, goal) >= 0) {
            Int128 left = Orient(from, goal, a), right = Orient(from, goal, b);
            if (left != right && Int128.Sign(left) != Int128.Sign(right)) {
                return Blend(a, b, Int128.Abs(left), Int128.Abs(left) + Int128.Abs(right));
            }
        }
        return midpoint;
    }

    internal bool Valid(MeshLocation at) =>
        (uint)at.Triangle < (uint)TriangleCount && InRange(at.Position) &&
        Project(at.Triangle, at.Position, false, out var floor) && floor == at.Position;

    internal bool TrySnap(int triangle, Fix3 point, out MeshLocation result) {
        bool found = TryRound(triangle, point, point, out var floor);
        result = new MeshLocation(triangle, floor);
        return found;
    }
}
