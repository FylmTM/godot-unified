using Godot;
using Unified;
using Unified.Godot;

namespace Minimal;

public partial class Main : Node3D {
    [Export] public PilotView FirstPilot { get; set; } = null!;
    [Export] public PilotView SecondPilot { get; set; } = null!;

    private const int Delay = 6;
    private const float CrystalSpin = 2.4f;
    private const float ShardHeight = 0.8f;
    private const float PulseHeight = 0.06f;
    private const float PulseSeconds = 0.35f;

    private GameHost<Race, Controls> _game = null!;
    private (Controls First, Controls Second) _controls;
    private PilotView[] _pilots = [];
    private Node3D _crystal = null!;
    private MeshInstance3D _pulse = null!;
    private Tween? _celebration;
    private Hud _hud = null!;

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
        _celebration?.Kill();
        _game?.Dispose();
        _game = Game.Start().Local(Game.TickRate, Sample, Delay, delayedSlot: 1, finished: race => race.Winner != default);
        _game.Events<Pickup>().Confirmed += notice => Celebrate(notice.Value);
        _pulse.Hide();
        foreach (var pilot in _pilots) {
            pilot.Reset();
        }
        Present(0);
    }

    public override void _ExitTree() => _game?.Dispose();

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

    private Controls Sample(int tick, PlayerRef player) => player == _game.LocalPlayer ? _controls.First : _controls.Second;

    private void Step(Controls first, Controls second) {
        _controls = (first, second);
        _game.Tick();
    }

    public override void _Process(double delta) => Present(delta);

    private void Present(double delta) {
        var frames = _game.Frames(delta);
        ref readonly var race = ref _game.Verified;
        var players = frames.Verified.Read(race.Players);
        foreach (var id in players) {
            ref readonly var player = ref players.Read(id);
            int slot = frames.Verified.SlotOf(player.Owner);
            _pilots[slot].Present(frames, id);
            _hud.Score(slot, player.Score);
        }
        _hud.ReplayCount(_game.ReplayedTicks);

        // A prediction can still change the owner. Move the reward on verification.
        _crystal.Visible = race.Winner == default;
        _crystal.Position = Arena.World(race.Shard) + Vector3.Up * ShardHeight;
        _crystal.RotateY(CrystalSpin * (float)delta);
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
