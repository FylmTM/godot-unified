namespace Unified;

/// <summary>One reusable reverse search for a crowd pursuing a common target on a walk mesh.</summary>
public sealed class MeshRoutes {
    private readonly WalkMesh _mesh;
    private readonly long[] _cost;
    private readonly WalkMesh.Link[] _next;
    private readonly PriorityQueue<int, (long Cost, int Triangle)> _pending;
    private MeshLocation _goal = new(-1, default);

    public MeshRoutes(WalkMesh mesh) {
        ArgumentNullException.ThrowIfNull(mesh);
        _mesh = mesh;
        _cost = new long[mesh.TriangleCount];
        _next = new WalkMesh.Link[mesh.TriangleCount];
        // At most one successful relaxation per directed edge, plus the initial goal.
        _pending = new(3 * mesh.TriangleCount + 1);
    }

    public bool Reachable(int triangle) => _mesh.Connected(triangle, _goal.Triangle);

    /// <summary>Approximate travel cost between triangle centers. A disconnected triangle has no cost.</summary>
    public Fix? Cost(int triangle) => Reachable(triangle) ? Fix.FromRaw(_cost[triangle]) : null;

    /// <summary>Set on every update from current gameplay state. Invalid locations disable the field.</summary>
    public void SetGoal(MeshLocation goal) {
        if (!_mesh.Valid(goal)) {
            _goal = new MeshLocation(-1, default);
            return;
        }
        bool rebuild = _goal.Triangle != goal.Triangle;
        _goal = goal;
        if (!rebuild) {
            return;
        }

        Array.Fill(_cost, long.MaxValue);
        _cost[goal.Triangle] = 0;
        _pending.Enqueue(goal.Triangle, (0, goal.Triangle));
        while (_pending.TryDequeue(out int current, out var priority)) {
            if (_cost[current] != priority.Cost) {
                continue;
            }
            foreach (var link in _mesh.Neighbors(current)) {
                if (link.To < 0) {
                    continue;
                }
                long cost = checked(priority.Cost + link.Cost);
                if (cost < _cost[link.To]) {
                    _cost[link.To] = cost;
                    _next[link.To] = link with { To = current };
                    _pending.Enqueue(link.To, (cost, link.To));
                }
            }
        }
    }

    /// <summary>Walk across connected floor triangles up to the supplied distance. Stay put for stale or unreachable locations.</summary>
    public MeshLocation Advance(MeshLocation current, Fix distance) {
        ArgumentOutOfRangeException.ThrowIfNegative(distance.Raw, nameof(distance));
        if (distance == 0 || !Reachable(current.Triangle) || !_mesh.Valid(current)) {
            return current;
        }

        // Every crossing strictly decreases the route cost, including a step that starts on the shared edge.
        while (distance > 0) {
            bool final = current.Triangle == _goal.Triangle;
            ref readonly var link = ref _next[current.Triangle];
            var end = final ? _goal.Position : _mesh.Crossing(link.Edge, link.Portal, current.Position, _goal.Position);
            var length = (end - current.Position).Length();
            if (length > distance) {
                var point = WalkMesh.Blend(current.Position, end, distance.Raw, length.Raw);
                return _mesh.TrySnap(current.Triangle, point, out var partial) ? partial : current;
            }
            if (final) {
                return _goal;
            }
            if (!_mesh.TrySnap(link.To, end, out var next)) {
                return current;
            }
            current = next;
            distance -= length;
        }
        return current;
    }
}
