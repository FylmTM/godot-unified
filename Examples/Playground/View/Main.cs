using Godot;
using Unified;
using Unified.Godot;

namespace Playground;

public partial class Main : Node3D {
    private const int Delay = 8;
    private readonly Dictionary<Entity, MeshInstance3D> _views = [];
    private GameHost<PlaygroundState, Shot, Hit> _game = null!;
    private Scene _scene;
    private bool _delay = true;
    private bool _paused;
    private bool _launch;
    private bool _return;
    private Label _title = null!;
    private Label _stats = null!;

    public override void _Ready() {
        try {
            _title = GetNode<Label>("HUD/Title");
            _stats = GetNode<Label>("HUD/Stats");
            var args = OS.GetCmdlineUserArgs();
            if (args is ["--bake", var output]) {
                var level = Bake();
                File.WriteAllBytes(output, level.Encode());
                GD.Print($"Baked {level.Colliders.Length} bumpers. Level {level.ContentHash:x16}.");
                SetPhysicsProcess(false);
                GetTree().Quit();
                return;
            }
            _level = Simulation.LoadLevel(ref args);
            if (_level != null) {
                foreach (var shape in _level.Colliders) {
                    AddChild(Bumper(shape));
                }
            }
            if (args.Contains("--check")) {
                Check();
                return;
            }
            Start(args.Contains("--course") ? Scene.Course : args.Contains("--gates") ? Scene.Gates : Scene.Stack);
        } catch (Exception error) {
            Fail(error);
        }
    }

    public override void _ExitTree() => _game?.Dispose();

    private void Start(Scene scene) {
        foreach (var view in _views.Values) {
            view.QueueFree();
        }
        _views.Clear();
        _game?.Dispose();
        _scene = scene;
        _game = Open(scene);
#if DEBUG
        _game.AttachDiagnostics(this, state => $"Hits {state.Hits}");
#endif
        _game.Accepted += () => _return = _launch = false;
        _game.Resynchronized += _ => ResetPhysicsInterpolation();
        if (_game.Mode == PlayMode.Listen) {
            GD.Print($"Playground listening on port {_game.ListeningPort}.");
        }
        string controls = scene == Scene.Course ? "WASD Move   SPACE Jump   Q Retry" : "SPACE  Launch";
        GetNode<Label>("HUD/Controls").Text = _game.Mode switch {
            PlayMode.Local => $"1  Stack     2  Gates     3  Course     {controls}     L  Delay     P  Pause     .  Step     R  Reset",
            PlayMode.Online => $"{controls}     /     R  Reconnect",
            PlayMode.Listen => $"{controls}     /     Port {_game.ListeningPort}",
            _ => "Following both players"
        };
        _return = _launch = false;
        _paused = false;
        var frame = _game.Frames(0).Predicted;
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
        if (key.Keycode == Key.Q && _scene == Scene.Course && _game.Mode is PlayMode.Local or PlayMode.Online or PlayMode.Listen) {
            _return = true;
            return;
        }
        if (_game.Mode != PlayMode.Local) {
            if (_game.Disconnected && key.Keycode == Key.R) {
                _game.Reconnect();
            } else if (key.Keycode == Key.Space && _game.Mode is PlayMode.Online or PlayMode.Listen) {
                _launch = true;
            }
            return;
        }
        switch (key.Keycode) {
            case Key.Key1:
                Start(Scene.Stack);
                return;
            case Key.Key2:
                Start(Scene.Gates);
                return;
            case Key.Key3:
                Start(Scene.Course);
                return;
            case Key.R:
                Start(_scene);
                return;
            case Key.Space:
                _launch = true;
                break;
            case Key.L:
                _delay = !_delay;
                if (!_delay) {
                    _game.Flush();
                }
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
        if (_paused) {
            return;
        }
        try {
            Step();
            Present();
            if (_game.Finished) {
                SetPhysicsProcess(false);
                var frame = _game.Frames(0).Verified;
                GD.Print($"{_scene} tick={frame.Tick} hits={_game.Verified.Hits} digest={StateHash.Match(frame):x16}");
                if (_bot) {
                    GetTree().Quit();
                }
            } else if (_game.Disconnected && _bot) {
                throw new IOException($"Bot lost connection to the playground. {_game.DisconnectReason}");
            }
        } catch (Exception error) {
            Fail(error);
        }
    }

    private void Step() => _game.Tick();

    private static MeshInstance3D CreateView(Piece piece) {
        // Leave a narrow seam between adjacent crates.
        var size = piece.Shape == Shape.Crate ? piece.Size * 0.97f : piece.Size;
        Mesh mesh = piece.Shape switch {
            Shape.Ball => new SphereMesh(),
            Shape.Runner or Shape.Partner => new CapsuleMesh { Radius = Course.Motor.Radius, Height = Course.Motor.Height },
            _ => new BoxMesh { Size = new(size.X, size.Y, size.Z) }
        };
        var material = new StandardMaterial3D {
            AlbedoColor = new Color(piece.Shape switch {
                Shape.Floor => "263452",
                Shape.Wall => "5c71ae",
                Shape.Gate => "38d9ef66",
                Shape.Crate => "46ceb6",
                Shape.Partner => "ec6c91",
                Shape.Shuttle => "3bc7dc",
                Shape.Landing => "43538e",
                Shape.Door => "e4754b",
                Shape.Finish => "71f398",
                _ => "ffb437"
            }),
            EmissionEnabled = true
        };
        if (piece.Shape == Shape.Gate) {
            material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
        }
        var view = new MeshInstance3D { Mesh = mesh, MaterialOverride = material };
        if (piece.Shape is Shape.Runner or Shape.Partner) {
            view.AddChild(new MeshInstance3D {
                Position = new Vector3(0, 0.39f, 0.23f),
                Mesh = new BoxMesh { Size = new Vector3(0.48f, 0.16f, 0.26f) },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("192449") }
            });
        }
        return view;
    }

    private void Present() {
        var frames = _game.Frames(0);
        var frame = frames.Predicted;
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

        string title = _scene switch {
            Scene.Stack => "Box stack",
            Scene.Gates => "Sensor gates",
            _ => "Jump to the green pad"
        };
        string delay = _delay ? $"{Delay} ticks" : "off";
        string mode = _game.Mode == PlayMode.Local ? $"Delay {delay}" : _game.Mode.ToString();
        string status = _paused ? "Paused" : _game.DisconnectReason ?? (_game.Finished ? "Finished" : "");
        _title.Text = $"{title}     /     {mode}     {status}";
        string result = $"Confirmed hits {_game.Verified.Hits}";
        if (_scene == Scene.Course) {
            result = $"Finishes {_game.Verified.Hits}";
            foreach (var entity in frame.Query().With<Runner>()) {
                var runner = frame.Read<Runner>(entity);
                string state = runner.Finished ? "finished" : runner.Motion.Grounded ? "grounded" : "airborne";
                result += $"     P{runner.Player.Id} {state}";
            }
        }
        _stats.Text = $"Predicted {frames.Predicted.Tick}     Verified {_game.VerifiedTick}     " +
            $"Replayed {_game.ReplayedTicks}     {result}";
    }
}
