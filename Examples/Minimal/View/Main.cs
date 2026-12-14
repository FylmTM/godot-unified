using Godot;
using Unified;

namespace Minimal;

public partial class Main : Node3D {
    [Export] public PilotView FirstPilot { get; set; } = null!;
    [Export] public PilotView SecondPilot { get; set; } = null!;

    private const int Delay = 6;
    private const int PredictionWindow = 12;
    private const float CrystalSpin = 2.4f;
    private const float ShardHeight = 0.8f;
    private const float PulseHeight = 0.06f;
    private const float PulseSeconds = 0.35f;

    private readonly Queue<Controls> _remote = new();
    private Session<Controls, Pickup> _session = null!;
    private PilotView[] _pilots = [];
    private Node3D _crystal = null!;
    private MeshInstance3D _pulse = null!;
    private Tween? _celebration;
    private Hud _hud = null!;
    private bool _finished;

    public override void _Ready() {
        try {
            BuildScene();
            StartRace();
            if (OS.GetCmdlineUserArgs().Contains("--check")) {
                CheckRace();
                GetTree().Quit();
            }
        } catch (Exception error) {
            GD.PushError(error.ToString());
            ProcessMode = ProcessModeEnum.Disabled;
            GetTree().Quit(1);
        }
    }

    private void BuildScene() {
        if (Engine.PhysicsTicksPerSecond != Game.TickRate) {
            throw new InvalidOperationException($"Set Physics Ticks per Second to {Game.TickRate} in Project Settings.");
        }
        if (FirstPilot == null || SecondPilot == null || FirstPilot == SecondPilot) {
            throw new InvalidOperationException("Assign different PilotView nodes to FirstPilot and SecondPilot on Main.");
        }
        Arena.Build(this);
        _pilots = [FirstPilot, SecondPilot];
        Arena.BuildPilot(FirstPilot, Arena.Mint);
        Arena.BuildPilot(SecondPilot, Arena.Coral);
        _crystal = Arena.Crystal(this);
        _pulse = Arena.Ring(this, Arena.Gold);
        _hud = new Hud(this, Delay);
    }

    private void StartRace() {
        _finished = false;
        _celebration?.Kill();
        _remote.Clear();
        _session?.Dispose();
        _session = new Session<Controls, Pickup>(_pilots.Length, Game.Initialize, Game.Update, PredictionWindow);
        _session.Confirmed += notice => Celebrate(notice.Value);
        _pulse.Hide();
        foreach (var pilot in _pilots) {
            pilot.Reset();
        }
        Present(0);
    }

    public override void _ExitTree() => _session?.Dispose();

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
    }

    public override void _Process(double delta) => Present(delta);

    private void Present(double delta) {
        var frames = new ViewFrames(_session.Predicted, _session.Verified, delta, Game.TickRate);
        var verified = frames.Verified;
        // Both pilots live for the entire race. Each scene node chooses which timeline to draw.
        foreach (var entity in verified.Query().With<Player>()) {
            var player = verified.Read<Player>(entity);
            int slot = verified.SlotOf(player.Owner);
            _pilots[slot].Present(frames, entity);
            _hud.Score(slot, player.Score);
        }
        _hud.ReplayCount(_session.ReplayedTicks);

        // Wait for confirmation to move the reward. A prediction can still change its owner.
        bool active = false;
        foreach (var entity in verified.Query().With<Shard>()) {
            active = true;
            var position = verified.Read<Position>(entity);
            _crystal.Position = Arena.World(position) + Vector3.Up * ShardHeight;
            _crystal.RotateY(CrystalSpin * (float)delta);
        }
        _crystal.Visible = active;
    }

    private void Celebrate(Pickup pickup) {
        _celebration?.Kill();
        _pulse.Position = Arena.World(pickup.Where) + Vector3.Up * PulseHeight;
        _pulse.Scale = Vector3.One;
        _pulse.Show();
        _celebration = CreateTween().SetProcessMode(Tween.TweenProcessMode.Physics);
        _celebration.TweenProperty(_pulse, "scale", new Vector3(3, 0.05f, 3), PulseSeconds);
        _celebration.TweenCallback(Callable.From(_pulse.Hide));
    }
}
