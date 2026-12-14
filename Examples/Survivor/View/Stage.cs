using Godot;
using Unified;
using Unified.Godot;

namespace Survivor.View;

/// <summary>
/// The world as players see it. Characters and items follow prediction, so a push or a dash answers at once. A
/// returning barrel waits for confirmation so it never flashes in. Crowds share one mesh per kind.
/// </summary>
internal sealed partial class Stage {
    private const float SmoothTicks = 1;
    private static readonly Color[] SlotColors = [new("ffb437"), new("57f4ce"), new("ec6c91"), new("a6a0ff")];
    private readonly Node3D _root;
    private readonly Camera3D _camera;
    private readonly TableViews<Item, MeshInstance3D> _items;
    private readonly Dictionary<PlayerRef, Hero> _heroes = [];
    private readonly Crowd _grunts, _runners, _brutes, _shots, _gems;
    private readonly Mesh _crate = new BoxMesh { Size = Vector3.One * 0.98f, Material = Material("b07a44") };
    private readonly Mesh _barrel = new CapsuleMesh { Radius = 0.4f, Height = 1.4f, Material = Material("d0453a", emit: 0.2f) };
    private Vector3 _focus;

    private sealed class Hero(Node3D node, MeshInstance3D body) {
        public readonly Node3D Node = node;
        public readonly MeshInstance3D Body = body;
        public readonly ViewTrack<Entity> Track = new();
    }

    public Stage(Node3D root, Camera3D camera) {
        _root = root;
        _camera = camera;
        _items = new TableViews<Item, MeshInstance3D>(root, () => new MeshInstance3D(), DrawItem);
        _grunts = new Crowd(root, new BoxMesh { Size = new Vector3(0.8f, 0.9f, 0.8f) }, "7fbf5a", Tuning.MaxEnemies);
        _runners = new Crowd(root, new PrismMesh { Size = new Vector3(0.7f, 0.7f, 0.9f) }, "e8d35a", Tuning.MaxEnemies);
        _brutes = new Crowd(root, new BoxMesh { Size = new Vector3(1.4f, 1.6f, 1.4f) }, "9b5ac8", Tuning.MaxEnemies);
        _shots = new Crowd(root, new SphereMesh { Radius = 0.15f, Height = 0.3f }, "fff2a8", Tuning.MaxProjectiles, emit: 2);
        _gems = new Crowd(root, new PrismMesh { Size = new Vector3(0.35f, 0.5f, 0.35f) }, "5ad8ff", Tuning.MaxGems, emit: 1);
        CreateEffects();
    }

    private static StandardMaterial3D Material(string color, float emit = 0) => new() {
        AlbedoColor = new Color(color),
        EmissionEnabled = emit > 0,
        Emission = new Color(color),
        EmissionEnergyMultiplier = emit,
        VertexColorUseAsAlbedo = true
    };

    public void Bind(GameHost<ArenaState, Controls> game) => BindEffects(game);

    /// <summary>Forget every binding after a restart or a replaced world, even when the next match reuses keys.</summary>
    public void Reset(int tick) {
        _items.Reset();
        foreach (var hero in _heroes.Values) {
            hero.Node.QueueFree();
        }
        _heroes.Clear();
        ClearEffects();
    }

    public void Present(in ViewFrames frames, PlayerRef follow) {
        var predicted = frames.Predicted;
        ref readonly var arena = ref predicted.State<ArenaState>();
        // A crate or barrel appears once confirmed, but a barrel goes with its predicted blast, which plays at once.
        var confirmed = frames.Verified.Read(frames.Verified.State<ArenaState>().Items);
        _items.Present(predicted.Read(arena.Items), confirmed, holdRemovals: false);
        PresentHeroes(frames, follow);
        int tick = predicted.Tick;
        var enemies = predicted.Read(arena.Enemies);
        _grunts.Begin();
        _runners.Begin();
        _brutes.Begin();
        foreach (var id in enemies) {
            ref readonly var enemy = ref enemies.Read(id);
            var crowd = enemy.Kind switch { EnemyKind.Grunt => _grunts, EnemyKind.Runner => _runners, _ => _brutes };
            float height = enemy.Kind == EnemyKind.Brute ? 0.8f : 0.45f;
            var position = new Vector3(enemy.Position.X.ToSingle(), height, enemy.Position.Y.ToSingle());
            float yaw = Mathf.Atan2(enemy.Velocity.X.ToSingle(), enemy.Velocity.Y.ToSingle());
            float flash = Math.Max(0, 1 - (tick - enemy.HitAt) / 8f);
            crowd.Add(position, yaw, enemy.Climbing ? 0.5f : 0, flash);
        }
        _grunts.End();
        _runners.End();
        _brutes.End();
        var shots = predicted.Read(arena.Projectiles);
        _shots.Begin();
        foreach (var id in shots) {
            var position = shots.Read(id).Position;
            _shots.Add(new Vector3(position.X.ToSingle(), position.Y.ToSingle(), position.Z.ToSingle()), 0, 0, 0);
        }
        _shots.End();
        var gems = predicted.Read(arena.Gems);
        _gems.Begin();
        foreach (var id in gems) {
            ref readonly var gem = ref gems.Read(id);
            float age = (tick - gem.Born) / (float)Game.Hz;
            _gems.Add(new Vector3(gem.Position.X.ToSingle(), 0.4f + 0.1f * Mathf.Sin(age * 4), gem.Position.Y.ToSingle()), age * 2, 0, 0);
        }
        _gems.End();
        AgeEffects(frames);
    }

    private void DrawItem(MeshInstance3D node, Handle<Item> id, in Item item, bool spawned) {
        if (spawned) {
            node.Mesh = item.Kind == ItemKind.Barrel ? _barrel : _crate;
            node.Scale = Vector3.One * 0.2f;
        }
        var p = item.Pose.Position;
        var q = item.Pose.Rotation;
        node.Position = new Vector3(p.X, p.Y, p.Z);
        node.Quaternion = new Quaternion(q.X, q.Y, q.Z, q.W).Normalized();
        node.Scale = node.Scale.Lerp(Vector3.One, 0.25f);
    }

    private void PresentHeroes(in ViewFrames frames, PlayerRef follow) {
        var frame = frames.Predicted;
        ref readonly var arena = ref frame.State<ArenaState>();
        var characters = frame.Read(arena.Characters);
        foreach (var player in _heroes.Keys.Where(player => frame.SlotOf(player) < 0).ToArray()) {
            _heroes[player].Node.QueueFree();
            _heroes.Remove(player);
        }
        for (int slot = 0; slot < frame.SlotCount; slot++) {
            var player = frame.PlayerAt(slot);
            if (player == default || !characters.Contains(player)) {
                continue;
            }
            ref readonly var character = ref characters.Read(player);
            if (!_heroes.TryGetValue(player, out var hero)) {
                hero = CreateHero(slot);
                _heroes.Add(player, hero);
            }
            var p = character.Pose.Position;
            var target = new Vector3(p.X, p.Y, p.Z);
            float weight = hero.Track.BlendWeight(frames, character.Body, SmoothTicks, character.Pose.Warp);
            hero.Node.Position = weight == 1 ? target : hero.Node.Position.Lerp(target, weight);
            hero.Body.Visible = character.Alive;
            if (player == follow) {
                _focus = hero.Node.Position;
            }
        }
        var eye = _focus + new Vector3(0, 22, 15);
        _camera.Position = _camera.Position.Lerp(eye, 0.1f);
        _camera.LookAt(_camera.Position + new Vector3(0, -22, -15));
    }

    private Hero CreateHero(int slot) {
        var node = new Node3D();
        var body = new MeshInstance3D {
            Mesh = new CapsuleMesh { Radius = 0.45f, Height = 1.8f },
            MaterialOverride = Material(SlotColors[slot].ToHtml(false), emit: 0.3f)
        };
        node.AddChild(body);
        body.AddChild(new MeshInstance3D {
            Position = new Vector3(0, 0.45f, -0.3f),
            Mesh = new BoxMesh { Size = new Vector3(0.5f, 0.16f, 0.2f) },
            MaterialOverride = Material("192449")
        });
        _root.AddChild(node);
        return new Hero(node, body);
    }

    /// <summary>One MultiMesh per kind of crowd member, refilled each render from the predicted frame.</summary>
    private sealed class Crowd {
        private readonly MultiMesh _mesh;
        private readonly float[] _buffer;
        private int _count;

        public Crowd(Node3D root, PrimitiveMesh mesh, string color, int capacity, float emit = 0) {
            mesh.Material = Material(color, emit);
            _mesh = new MultiMesh {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseColors = true,
                Mesh = mesh,
                InstanceCount = capacity,
                VisibleInstanceCount = 0
            };
            _buffer = new float[capacity * 16];
            root.AddChild(new MultiMeshInstance3D { Multimesh = _mesh });
        }

        public void Begin() => _count = 0;

        /// <summary>A yaw about the vertical axis, a lift for climbers and a white flash for a recent hit.</summary>
        public void Add(Vector3 position, float yaw, float lift, float flash) {
            int offset = _count++ * 16;
            float cos = Mathf.Cos(yaw), sin = Mathf.Sin(yaw);
            Span<float> row = [cos, 0, sin, position.X, 0, 1, 0, position.Y + lift, -sin, 0, cos, position.Z, 1, 1, 1, 1];
            row[12] = row[13] = row[14] = 1 + flash * 2;
            row.CopyTo(_buffer.AsSpan(offset, 16));
        }

        public void End() {
            _mesh.Buffer = _buffer;
            _mesh.VisibleInstanceCount = _count;
        }
    }
}
