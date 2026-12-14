using Godot;

namespace Unified.Godot;

/// <summary>One scene-owned node per live handle. Rebind pooled nodes on spawn, despawn or prediction changes.</summary>
public sealed class TableViews<T, TNode> where T : unmanaged where TNode : Node {
    public delegate void Draw(TNode node, Handle<T> id, in T row, bool spawned);

    private readonly NodePool<TNode> _pool;
    private readonly Draw _draw;
    private readonly Dictionary<Handle<T>, TNode> _active = [];

    public TableViews(Node parent, Func<TNode> create, Draw draw) {
        _pool = new(parent, create);
        _draw = draw;
    }

    public int Count => _active.Count;
    public event Action<TNode, Handle<T>>? Released;

    /// <summary>Call once each render with the latest rows from the chosen timeline. Keep no borrowed rows.</summary>
    public void Present(TableReader<T> rows) => Present(rows, rows, holdRemovals: false);

    /// <summary>
    /// Show predicted rows, but only once each has been confirmed, and keep each until it is confirmed gone. A boss
    /// that prediction spawns and a correction removes never appears, and one that prediction removes and a
    /// correction restores never vanishes. Pass the same table from the predicted and verified frames. Without
    /// <paramref name="holdRemovals"/>, a row goes with the prediction, for one whose removal plays a predicted effect.
    /// </summary>
    public void Present(TableReader<T> rows, TableReader<T> confirmed, bool holdRemovals = true) {
        foreach (var (id, node) in _active) {
            // A held removal waits for the verified frame and the node keeps its last drawn state meanwhile.
            if (!rows.Contains(id) && !(holdRemovals && confirmed.Contains(id))) {
                Release(id, node);
            }
        }
        foreach (var id in rows) {
            bool spawned = !_active.TryGetValue(id, out var node);
            if (spawned && !confirmed.Contains(id)) {
                continue;
            }
            if (spawned) {
                node = _pool.Acquire();
                _active.Add(id, node);
            }
            _draw(node!, id, rows.Read(id), spawned);
            if (spawned) {
                node!.ResetPhysicsInterpolation();
            }
        }
    }

    /// <summary>Forget identities on restart or snapshot recovery, even when the new match reuses handles.</summary>
    public void Reset() {
        foreach (var (id, node) in _active) {
            Release(id, node);
        }
    }

    private void Release(Handle<T> id, TNode node) {
        _active.Remove(id);
        Released?.Invoke(node, id);
        _pool.Release(node);
    }
}

// Pooled view nodes: a released node is hidden and stops processing until a later spawn reuses it.
internal sealed class NodePool<TNode>(Node parent, Func<TNode> create) where TNode : Node {
    private readonly Stack<(TNode Node, Node.ProcessModeEnum Mode)> _pool = [];

    internal TNode Acquire() {
        if (_pool.TryPop(out var entry)) {
            entry.Node.ProcessMode = entry.Mode;
            SetVisible(entry.Node, true);
            return entry.Node;
        }
        var node = create();
        parent.AddChild(node);
        SetVisible(node, true);
        return node;
    }

    internal void Release(TNode node) {
        _pool.Push((node, node.ProcessMode));
        node.ProcessMode = Node.ProcessModeEnum.Disabled;
        SetVisible(node, false);
    }

    private static void SetVisible(TNode node, bool visible) {
        switch (node) {
            case Node3D model:
                model.Visible = visible;
                break;
            case CanvasItem sprite:
                sprite.Visible = visible;
                break;
            default:
                throw new InvalidOperationException("Use a Node3D or CanvasItem as the view root.");
        }
    }
}
