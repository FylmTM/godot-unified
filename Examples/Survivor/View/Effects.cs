using Godot;
using Unified;
using Unified.Godot;

namespace Survivor.View;

/// <summary>
/// Effects play on emitted events, predictions included, and a retracted one disappears at once. Each is keyed by
/// its event type, tick and index, so a correction that adds a kill never restarts an explosion on the same tick.
/// </summary>
internal sealed partial class Stage {
    private readonly Dictionary<(Type Type, int Tick, int Index), (MeshInstance3D Node, float Life)> _effects = [];
    private readonly SphereMesh _burst = new() { Radius = 0.5f, Height = 1 };
    private readonly TorusMesh _ring = new() { InnerRadius = 0.9f, OuterRadius = 1 };
    private StandardMaterial3D _fire = null!, _spark = null!, _gold = null!;

    private void CreateEffects() {
        _fire = Effect("ff8a3a");
        _spark = Effect("c8ffd8");
        _gold = Effect("ffe066");
    }

    private static StandardMaterial3D Effect(string color) => new() {
        AlbedoColor = new Color(color),
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha
    };

    private void BindEffects(GameHost<ArenaState, Controls> game) {
        Bind(game.Events<BarrelExploded>(), e => (At(e.Position), _burst, _fire, Tuning.BlastRadius, 0.6f));
        Bind(game.Events<EnemyDied>(), e => (At(e.Position, 0.5f), _burst, _spark, 1, 0.3f));
        Bind(game.Events<PlayerDied>(), e => (At(e.Position), _ring, _fire, 2, 0.8f));
        Bind(game.Events<PlayerRespawned>(), e => (At(e.Position), _ring, _spark, 1.5f, 0.5f));
        Bind(game.Events<LeveledUp>(), e => (At(e.Position), _ring, _gold, 2.5f, 0.7f));
        Bind(game.Events<GemCollected>(), e => (At(e.Position, 0.4f), _burst, _gold, 0.4f, 0.25f));
    }

    private static Vector3 At(Fix3 position) => new(position.X.ToSingle(), position.Y.ToSingle(), position.Z.ToSingle());
    private static Vector3 At(Fix2 ground, float height) => new(ground.X.ToSingle(), height, ground.Y.ToSingle());

    private void Bind<T>(EventChannel<T> channel, Func<T, (Vector3 At, Mesh Mesh, StandardMaterial3D Look, float Size, float Life)> shape)
        where T : unmanaged, IEquatable<T> {
        channel.Emitted += notice => {
            var (at, mesh, look, size, life) = shape(notice.Value);
            var node = new MeshInstance3D { Mesh = mesh, MaterialOverride = (Material)look.Duplicate(), Position = at };
            node.SetMeta("size", size);
            _root.AddChild(node);
            Remove((typeof(T), notice.Tick, notice.Index));
            _effects[(typeof(T), notice.Tick, notice.Index)] = (node, life);
        };
        channel.Retracted += notice => Remove((typeof(T), notice.Tick, notice.Index));
    }

    private void Remove((Type, int, int) key) {
        if (_effects.Remove(key, out var effect)) {
            effect.Node.QueueFree();
        }
    }

    private void ClearEffects() {
        foreach (var key in _effects.Keys.ToArray()) {
            Remove(key);
        }
    }

    /// <summary>Grow and fade each effect over its life, measured in simulation ticks so it pauses with playback.</summary>
    private void AgeEffects(in ViewFrames frames) {
        int now = frames.Predicted.Tick;
        foreach (var (key, effect) in _effects.ToArray()) {
            float age = (now - key.Tick) / (float)Game.Hz / effect.Life;
            if (age >= 1) {
                Remove(key);
                continue;
            }
            float size = (float)effect.Node.GetMeta("size");
            effect.Node.Scale = Vector3.One * Mathf.Max(0.05f, size * (0.3f + 0.7f * age));
            var look = (StandardMaterial3D)effect.Node.MaterialOverride;
            look.AlbedoColor = look.AlbedoColor with { A = 0.8f * (1 - age) };
        }
    }
}
