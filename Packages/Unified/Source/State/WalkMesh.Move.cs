namespace Unified;

public sealed partial class WalkMesh {
    /// <summary>Move by an XZ offset, following the floor and sliding along outer edges. Invalid locations stay put.</summary>
    public MeshLocation Move(MeshLocation current, Fix2 offset) {
        if (offset.X.Raw is < -2 * Limit or > 2 * Limit || offset.Y.Raw is < -2 * Limit or > 2 * Limit) {
            throw new ArgumentOutOfRangeException(nameof(offset), "A step cannot exceed 65534 units per axis.");
        }
        if (offset == default || !Valid(current)) {
            return current;
        }

        // Keep the original segment through every portal. Rounding each intersection
        // changes its heading and can choose the wrong side of a shared vertex.
        var from = current.Position;
        var target = from + new Fix3(offset.X, 0, offset.Y);
        int triangle = current.Triangle;
        int slides = 0;
        for (long hops = 0; hops <= 3L * TriangleCount; hops++) {
            if (Project(triangle, target, false, out var floor)) {
                return new MeshLocation(triangle, floor);
            }
            int edge = Exit(triangle, from, target);
            if (edge < 0) {
                break;
            }
            int next = _links[edge].To;
            if (next >= 0) {
                triangle = next;
                continue;
            }

            var a = _vertices[_triangles[edge]];
            var b = _vertices[_triangles[edge % 3 == 2 ? edge - 2 : edge + 1]];
            Int128 dx = b.X.Raw - a.X.Raw, dz = b.Z.Raw - a.Z.Raw;
            Int128 length = dx * dx + dz * dz;
            Int128 dot = (target.X.Raw - a.X.Raw) * dx + (target.Z.Raw - a.Z.Raw) * dz;
            // Keep the tangential remainder even when a straight wall spans several faces.
            if (dot >= 0 && dot <= length) {
                var point = Blend(a, b, dot, length);
                return TryRound(triangle, point, target, out var snapped) ? new MeshLocation(triangle, snapped) : current;
            }
            from = dot < 0 ? a : b;
            current = new MeshLocation(triangle, from);
            // Extrapolate in XZ only. The next floor determines the height.
            var tangent = Blend(a, b with { Y = a.Y }, dot, length);
            // A rounded tangent just outside a split wall would hit that same
            // line at every seam. One unit in the dominant normal suffices.
            if (Orient(a, b, tangent) < 0) {
                tangent = Int128.Abs(dx) >= Int128.Abs(dz)
                    ? tangent with { Z = Fix.FromRaw(tangent.Z.Raw + Int128.Sign(dx)) }
                    : tangent with { X = Fix.FromRaw(tangent.X.Raw - Int128.Sign(dz)) };
            }
            if (tangent.X == target.X && tangent.Z == target.Z || ++slides > 2) {
                break;
            }
            target = tangent;
        }
        return current;
    }

    private int Exit(int triangle, Fix3 from, Fix3 target) {
        int wall = -1;
        for (int edge = 3 * triangle; edge < 3 * triangle + 3; edge++) {
            var a = _vertices[_triangles[edge]];
            var b = _vertices[_triangles[edge % 3 == 2 ? edge - 2 : edge + 1]];
            if (Orient(a, b, target) >= 0 || Orient(from, target, a) > 0 || Orient(from, target, b) < 0) {
                continue;
            }
            // A segment through a corner can leave by either edge. Prefer a portal.
            if (_links[edge].To >= 0) {
                return edge;
            }
            wall = edge;
        }
        return wall;
    }
}
