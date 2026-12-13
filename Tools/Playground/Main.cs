using Godot;
using Unified;

namespace Playground;

public partial class Main : Node3D {
    private const int Delay = 8;
    private readonly Queue<int> _lateShots = new();
    private readonly Dictionary<Entity, MeshInstance3D> _views = [];
    private Session<Shot, Hit> _session = null!;
    private Scene _scene;
    private bool _delay = true;
    private bool _paused;
    private bool _launch;
    private int _hits;
    private Label _title = null!;
    private Label _stats = null!;

    public override void _Ready() {
        _title = GetNode<Label>("HUD/Title");
        _stats = GetNode<Label>("HUD/Stats");
        if (OS.GetCmdlineUserArgs().Contains("--check")) {
            Check();
            return;
        }
        Start(Scene.Stack);
    }

    public override void _ExitTree() => _session?.Dispose();

    private void Start(Scene scene) {
        foreach (var view in _views.Values) {
            view.QueueFree();
        }
        _views.Clear();
        _lateShots.Clear();
        _session?.Dispose();
        _scene = scene;
        _session = Simulation.Create(scene);
        _session.Confirmed += _ => _hits++;
        _hits = 0;
        _launch = false;
        _paused = false;
        var frame = _session.Predicted;
        foreach (var entity in frame.Query().With<Piece>()) {
            var view = CreateView(frame.Read<Piece>(entity));
            AddChild(view);
            _views.Add(entity, view);
        }
        Present();
        ResetPhysicsInterpolation();
    }

    public override void _UnhandledKeyInput(InputEvent input) {
        if (input is not InputEventKey { Pressed: true, Echo: false } key) {
            return;
        }
        switch (key.Keycode) {
            case Key.Key1:
                Start(Scene.Stack);
                return;
            case Key.Key2:
                Start(Scene.Gates);
                return;
            case Key.R:
                Start(_scene);
                return;
            case Key.Space:
                _launch = true;
                break;
            case Key.L:
                _delay = !_delay;
                break;
            case Key.P:
                _paused = !_paused;
                break;
            case Key.Period:
                _paused = true;
                Step();
                break;
        }
        Present();
    }

    public override void _PhysicsProcess(double delta) {
        if (!_paused) {
            Step();
            Present();
        }
    }

    private void Step() {
        int tick = _session.Predicted.Tick + 1;
        // Delay only the launch. The session predicts no action and corrects once the shot arrives.
        while (_lateShots.TryPeek(out int sent) && (!_delay || tick - sent >= Delay)) {
            _session.Submit(_lateShots.Dequeue(), 0, new Shot(true));
        }
        if (_delay && _launch) {
            _lateShots.Enqueue(tick);
        } else {
            _session.Submit(tick, 0, new Shot(_launch));
        }
        _launch = false;
        _session.Advance();
    }

    private static MeshInstance3D CreateView(Piece piece) {
        // Leave a narrow seam between adjacent crates.
        var size = piece.Shape == Shape.Crate ? piece.Size * 0.97f : piece.Size;
        Mesh mesh = piece.Shape == Shape.Ball ? new SphereMesh() : new BoxMesh { Size = new(size.X, size.Y, size.Z) };
        var material = new StandardMaterial3D {
            AlbedoColor = new Color(piece.Shape switch {
                Shape.Floor => "263452",
                Shape.Wall => "5c71ae",
                Shape.Gate => "38d9ef66",
                Shape.Crate => "46ceb6",
                _ => "ffb437"
            }),
            EmissionEnabled = true
        };
        if (piece.Shape == Shape.Gate) {
            material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
        }
        return new MeshInstance3D { Mesh = mesh, MaterialOverride = material };
    }

    private void Present() {
        var frame = _session.Predicted;
        foreach (var (entity, view) in _views) {
            var pose = frame.Read<BodyState>(entity);
            var p = pose.Position;
            var q = pose.Rotation;
            var previous = view.Position;
            view.Position = new Vector3(p.X, p.Y, p.Z);
            view.Quaternion = new Quaternion(q.X, q.Y, q.Z, q.W).Normalized();
            if (previous.DistanceSquaredTo(view.Position) > 4) {
                view.ResetPhysicsInterpolation();
            }

            var material = (StandardMaterial3D)view.MaterialOverride;
            float flash = Math.Max(0, 1 - (frame.Tick - frame.Read<Piece>(entity).LastHit) / 18f);
            material.Emission = new Color(flash, flash * 0.6f, flash * 0.25f);
        }

        string title = _scene == Scene.Stack ? "Box stack" : "Sensor gates";
        string delay = _delay ? $"{Delay} ticks" : "off";
        _title.Text = $"{title}     /     Delay {delay}" + (_paused ? "     /     Paused" : "");
        _stats.Text = $"Predicted {frame.Tick}     Verified {_session.Verified.Tick}     " +
            $"Replayed {_session.ReplayedTicks}     Confirmed hits {_hits}";
    }
}
