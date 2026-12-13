using Godot;
using Unified;

namespace Minimal;

public partial class Main : Node3D {
    private const int Delay = 6;

    private readonly Queue<Controls> _remote = new();
    private Session<Controls, Pickup> _session = null!;
    private Node3D[] _pilots = [];
    private Node3D _crystal = null!;
    private MeshInstance3D _pulse = null!;
    private Tween? _celebration;
    private Hud _hud = null!;
    private bool _finished;

    public override void _Ready() {
        Arena.Build(this);
        _pilots = [Arena.Pilot(this, Arena.Mint), Arena.Pilot(this, Arena.Coral)];
        _crystal = Arena.Crystal(this);
        _pulse = Arena.Ring(this, Arena.Gold);
        _hud = new Hud(this, Delay);
        StartRace();
        if (OS.GetCmdlineUserArgs().Contains("--check")) {
            CheckRace();
        }
    }

    private void StartRace() {
        _finished = false;
        _celebration?.Kill();
        _remote.Clear();
        _session?.Dispose();
        _session = new Session<Controls, Pickup>(2, Game.Initialize, Game.Update, predictionWindow: 12);
        _session.Confirmed += notice => Celebrate(notice.Value);
        _pulse.Hide();
        Present();
        ResetPhysicsInterpolation();
    }

    public override void _ExitTree() => _session.Dispose();

    public override void _UnhandledKeyInput(InputEvent input) {
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.R }) {
            StartRace();
        }
    }

    private static int Axis(Key negative, Key positive) =>
        (Input.IsPhysicalKeyPressed(positive) ? 1 : 0) - (Input.IsPhysicalKeyPressed(negative) ? 1 : 0);

    public override void _PhysicsProcess(double delta) {
        var first = new Controls(Axis(Key.A, Key.D), Axis(Key.W, Key.S));
        var second = new Controls(Axis(Key.Left, Key.Right), Axis(Key.Up, Key.Down));
        Step(first, second);
    }

    private void Step(Controls first, Controls second) {
        if (_finished) {
            return;
        }
        int tick = _session.Predicted.Tick + 1;
        _session.Submit(tick, 0, first);
        // Only player two travels over the simulated connection. The session predicts missing inputs.
        _remote.Enqueue(second);
        if (_remote.Count > Delay) {
            _session.Submit(tick - Delay, 1, _remote.Dequeue());
        }
        _session.Advance();
        // A predicted win can still be reversed by a late input.
        if (Game.Finished(_session.Verified)) {
            _finished = true;
            _remote.Clear();
        }
        Present();
    }

    private static Vector3 World(Position position) => new(position.X / 100f, 0, position.Z / 100f);

    private void Present() {
        var predicted = _session.Predicted;
        var verified = _session.Verified;
        foreach (var entity in predicted.Query().With<Player>()) {
            var owner = predicted.Read<Player>(entity).Owner;
            var position = predicted.Read<Position>(entity);
            _pilots[predicted.SlotOf(owner)].Position = World(position);
        }
        foreach (var entity in verified.Query().With<Player>()) {
            var player = verified.Read<Player>(entity);
            _hud.Score(verified.SlotOf(player.Owner), player.Score);
        }
        _hud.ReplayCount(_session.ReplayedTicks);

        // Wait for confirmation to move the reward. A prediction can still change its owner.
        bool active = false;
        foreach (var entity in verified.Query().With<Shard>()) {
            active = true;
            var target = World(verified.Read<Position>(entity)) + Vector3.Up * 0.8f;
            if (_crystal.Position != target) {
                _crystal.Position = target;
                _crystal.ResetPhysicsInterpolation();
            }
            _crystal.RotateY(0.04f);
        }
        _crystal.Visible = active;
    }

    private void Celebrate(Pickup pickup) {
        _celebration?.Kill();
        _pulse.Position = World(pickup.Where) + Vector3.Up * 0.06f;
        _pulse.Scale = Vector3.One;
        _pulse.Show();
        _pulse.ResetPhysicsInterpolation();
        _celebration = CreateTween().SetProcessMode(Tween.TweenProcessMode.Physics);
        _celebration.TweenProperty(_pulse, "scale", new Vector3(3, 0.05f, 3), 0.35);
        _celebration.TweenCallback(Callable.From(_pulse.Hide));
    }
}
