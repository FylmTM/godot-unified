using Godot;

namespace Unified.Godot;

/// <summary>
/// One scene-owned node per entity with a component, such as an enemy or a crate. Rebind pooled nodes on spawn,
/// despawn or prediction changes. Entities without the component are not shown.
/// </summary>
public sealed class EntityViews<T, TNode> where T : unmanaged where TNode : Node {
    public delegate void Draw(TNode node, Entity entity, in T component, bool spawned);

    private readonly NodePool<TNode> _pool;
    private readonly Draw _draw;
    private readonly Dictionary<Entity, TNode> _active = [];

    public EntityViews(Node parent, Func<TNode> create, Draw draw) {
        _pool = new(parent, create);
        _draw = draw;
    }

    public int Count => _active.Count;
    public event Action<TNode, Entity>? Released;

    /// <summary>Call once each render with the frame from the chosen timeline.</summary>
    public void Present(ReadOnlyFrame frame) => Present(frame, frame, holdRemovals: false);

    /// <summary>
    /// Show predicted entities, but only once each has been confirmed, and keep each until it is confirmed gone. An
    /// enemy that prediction spawns and a correction removes never appears, and one that prediction destroys and a
    /// correction restores never vanishes. Without <paramref name="holdRemovals"/>, an entity goes with the
    /// prediction, for one whose removal plays a predicted effect.
    /// </summary>
    public void Present(ReadOnlyFrame frame, ReadOnlyFrame confirmed, bool holdRemovals = true) {
        foreach (var (entity, node) in _active) {
            // A held removal waits for the verified frame and the node keeps its last drawn state meanwhile.
            if (!frame.Has<T>(entity) && !(holdRemovals && confirmed.Has<T>(entity))) {
                Release(entity, node);
            }
        }
        foreach (var entity in frame.Query().With<T>()) {
            bool spawned = !_active.TryGetValue(entity, out var node);
            if (spawned && !confirmed.Has<T>(entity)) {
                continue;
            }
            if (spawned) {
                node = _pool.Acquire();
                _active.Add(entity, node);
            }
            _draw(node!, entity, frame.Read<T>(entity), spawned);
            if (spawned) {
                node!.ResetPhysicsInterpolation();
            }
        }
    }

    /// <summary>Forget identities on restart or snapshot recovery, even when the new match reuses entities.</summary>
    public void Reset() {
        foreach (var (entity, node) in _active) {
            Release(entity, node);
        }
    }

    private void Release(Entity entity, TNode node) {
        _active.Remove(entity);
        Released?.Invoke(node, entity);
        _pool.Release(node);
    }
}
