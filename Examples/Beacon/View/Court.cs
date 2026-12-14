using Godot;
using Unified;

namespace Beacon.View;

internal sealed class Court {
    private readonly Adventurer[] _party;
    private readonly Node3D _root;
    private readonly MeshInstance3D _crystal;
    private readonly List<MeshInstance3D> _wisps = [];
    private readonly List<MeshInstance3D> _shots = [];
    private readonly StandardMaterial3D _violet = Material(new Color("CA7BFA"), true);
    private readonly StandardMaterial3D _fire = Material(new Color("FF8140"), true);
    private readonly StandardMaterial3D _bolt = Material(new Color("A6F8ED"), true);
    private readonly Dictionary<(int Tick, int Index), MeshInstance3D> _rings = [];
    private static readonly Color Mint = new("6DF5CE");
    private static readonly Color Gold = new("FFC471");

    public Court(Node3D root) {
        _root = root;
        var camera = new Camera3D {
            Projection = Camera3D.ProjectionType.Orthogonal,
            Size = 13.3f,
            Position = new Vector3(0, 17, 12),
            Current = true
        };
        root.AddChild(camera);
        camera.LookAt(Vector3.Zero);
        root.AddChild(new DirectionalLight3D {
            RotationDegrees = new Vector3(-58, -35, 0),
            LightColor = new Color("FFE5C2"),
            LightEnergy = 1.6f,
            ShadowEnabled = true
        });
        root.AddChild(new WorldEnvironment {
            Environment = new Godot.Environment {
                BackgroundMode = Godot.Environment.BGMode.Color,
                BackgroundColor = new Color("0A1525"),
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color("B4D3FF"),
                AmbientLightEnergy = 0.56f
            }
        });
        BuildFloor(root);
        _crystal = Gem(root, 0.38f, _bolt);
        _crystal.Scale = new Vector3(1, 1.8f, 1);
        Ring(root, 0.84f, Mint);
        root.AddChild(new OmniLight3D { LightColor = Mint, LightEnergy = 2, Position = Vector3.Up, OmniRange = 4 });
        var idle = Adventurer.Clip("General", "Idle_A");
        var run = Adventurer.Clip("MovementBasic", "Running_A");
        _party = [new Adventurer(root, "Mage", idle, run, Mint), new Adventurer(root, "Rogue_Hooded", idle, run, Gold)];
    }

    public static Vector3 Position(Fix2 point) => new(point.X.ToSingle(), 0, point.Y.ToSingle());

    public void Present(in ViewFrames views, PlayerRef local) {
        ref readonly var state = ref views.Predicted.State<BattleState>();
        var players = views.Predicted.Read(state.Heroes);
        var verified = views.Verified.Read(views.Verified.State<BattleState>().Heroes);
        foreach (var id in players) {
            ref readonly var predicted = ref players.Read(id);
            // Heroes have stable lifetimes. Remote actors are displayed at the last confirmed tick.
            ref readonly var hero = ref (predicted.Player == local ? ref predicted : ref verified.Read(id));
            _party[id.Index].Present(views, hero);
        }

        float time = (float)views.Predicted.Tick / Battle.Hz;
        _crystal.Position = Vector3.Up * (1.1f + 0.12f * Mathf.Sin(time * 3));
        _crystal.Rotation = new Vector3(0, time, 0);
        var enemies = views.Predicted.Read(state.Wisps);
        int count = 0;
        foreach (var id in enemies) {
            ref readonly var enemy = ref enemies.Read(id);
            var view = Rent(_wisps, count++, 0.29f, enemy.Burning > 0 ? _fire : _violet);
            view.Position = Position(enemy.Position) + Vector3.Up * (0.53f + 0.1f * Mathf.Sin(time * 5 + id.Index));
        }
        HideTail(_wisps, count);
        count = 0;
        var bolts = views.Predicted.Read(state.Bolts);
        foreach (var id in bolts) {
            var view = Rent(_shots, count++, 0.12f, _bolt);
            view.Position = Position(bolts.Read(id).Position) + Vector3.Up;
        }
        HideTail(_shots, count);
        foreach (var (key, ring) in _rings) {
            float age = (views.Predicted.Tick - key.Tick) / 18f;
            ring.Visible = age < 1;
            ring.Scale = Vector3.One * Mathf.Clamp(age, 0.05f, 1);
        }
    }

    public void Emit(TickEvent<Effect> notice) {
        if (notice.Value.Kind == EffectKind.Pulse) {
            var color = notice.Value.Player.Id == 1 ? Mint : Gold;
            var ring = Ring(_root, Battle.PulseRadius, color);
            ring.Scale = Vector3.One * 0.05f;
            ring.Position += Position(notice.Value.Position);
            _rings.Add((notice.Tick, notice.Index), ring);
        }
    }

    public void Retract(TickEvent<Effect> notice) {
        if (_rings.Remove((notice.Tick, notice.Index), out var ring)) {
            ring.Visible = false;
            ring.QueueFree();
        }
    }

    public void Confirm(TickEvent<Effect> notice) {
        if (_rings.Remove((notice.Tick, notice.Index), out var ring)) {
            var tween = ring.CreateTween();
            tween.TweenProperty(ring, "scale", Vector3.One, 0.18);
            tween.TweenCallback(Callable.From(ring.QueueFree));
        }
    }

    private MeshInstance3D Rent(List<MeshInstance3D> pool, int index, float radius, Material material) {
        if (pool.Count == index) {
            pool.Add(Gem(_root, radius, material));
        }
        var view = pool[index];
        view.MaterialOverride = material;
        view.Visible = true;
        return view;
    }

    private static void HideTail(List<MeshInstance3D> pool, int count) {
        for (int i = count; i < pool.Count; i++) {
            pool[i].Visible = false;
        }
    }

    private static StandardMaterial3D Material(Color color, bool glow) => new() {
        AlbedoColor = color,
        EmissionEnabled = glow,
        Emission = color,
        EmissionEnergyMultiplier = 0.8f,
        Roughness = 0.85f
    };

    private static MeshInstance3D Gem(Node3D root, float radius, Material material) {
        var node = new MeshInstance3D {
            Mesh = new SphereMesh { Radius = radius, Height = radius * 2, RadialSegments = 6, Rings = 2 },
            MaterialOverride = material
        };
        root.AddChild(node);
        return node;
    }

    public static MeshInstance3D Ring(Node3D root, float radius, Color color) {
        var node = new MeshInstance3D {
            Mesh = new TorusMesh { InnerRadius = radius - 0.05f, OuterRadius = radius, Rings = 48, RingSegments = 6 },
            MaterialOverride = Material(color, true),
            Position = Vector3.Up * 0.05f
        };
        root.AddChild(node);
        return node;
    }

    private static void BuildFloor(Node3D root) {
        var foundation = Material(new Color("1F3045"), false);
        var tile = new BoxMesh { Size = new Vector3(1.98f, 0.18f, 1.98f) };
        var pale = Material(new Color("405669"), false);
        var dark = Material(new Color("394E62"), false);
        root.AddChild(new MeshInstance3D {
            Mesh = new BoxMesh { Size = new Vector3(20.3f, 0.65f, 12.3f) },
            Position = Vector3.Down * 0.51f,
            MaterialOverride = foundation
        });
        for (int x = -9; x <= 9; x += 2) {
            for (int z = -5; z <= 5; z += 2) {
                root.AddChild(new MeshInstance3D {
                    Mesh = tile,
                    Position = new Vector3(x, -0.09f, z),
                    MaterialOverride = (x + z) % 4 == 0 ? pale : dark
                });
            }
        }
        foreach (int side in new[] { -1, 1 }) {
            for (int i = -8; i <= 8; i += 4) {
                var lamp = Gem(root, 0.14f, Material(Gold, true));
                lamp.Position = new Vector3(i, 0.2f, side * 5.85f);
            }
        }
    }
}
