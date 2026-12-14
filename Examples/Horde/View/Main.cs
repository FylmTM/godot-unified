using Godot;
using Unified.Godot;

namespace Horde;

public partial class Main : Node2D {
    [Export] public SwarmSettings Settings { get; set; } = null!;

    private const int Delay = 6;
    private Rules _rules;
    private GameHost<SwarmState, Move> _game = null!;
    private Volley _last;
    private Move _pulse;
    private Move _cross;
    private bool _started;
#if DEBUG
    private CanvasLayer _diagnostics = null!;
#endif

    public override void _Ready() {
        try {
            _rules = Settings.Freeze(chase: false);
            CreateCrowd();
            Restart();
            var args = OS.GetCmdlineUserArgs();
            if (args.Contains("--check") || args.Contains("--bench")) {
                Check(args.Contains("--bench"));
                GetTree().Quit();
            }
        } catch (Exception error) {
            GD.PushError(error.ToString());
            ProcessMode = ProcessModeEnum.Disabled;
            GetTree().Quit(1);
        }
    }

    public override void _ExitTree() => _game?.Dispose();

    private void Restart() {
        _game?.Dispose();
        _game = Swarm.Start(_rules).Local(
            Swarm.TicksPerSecond,
            (_, player) => player.Id == 1 ? _pulse : _cross,
            delayTicks: Delay,
            delayedSlot: 1
        );
        _game.Events<Volley>().Confirmed += notice => _last = notice.Value;
#if DEBUG
        _diagnostics = _game.AttachDiagnostics(this, state => $"Hits {state.Total} / {_rules.Goal}    Drones {_rules.Count}");
#endif
        _last = default;
        _started = false;
        Present();
    }

    public override void _UnhandledKeyInput(InputEvent input) {
        if (input is InputEventKey { Pressed: true, Echo: false } key) {
            if (key.Keycode == Key.R) {
                Restart();
            } else if (key.Keycode == Key.Tab) {
                _rules = Settings.Freeze(chase: _rules.Maze == null);
                Restart();
            }
        }
    }

    private static int Axis(Key negative, Key positive) =>
        (Input.IsPhysicalKeyPressed(positive) ? 1 : 0) - (Input.IsPhysicalKeyPressed(negative) ? 1 : 0);

    public override void _PhysicsProcess(double delta) {
        if (_game.VerifiedTick >= _rules.Ticks) {
            return;
        }
        var pulse = new Move(Axis(Key.A, Key.D), Axis(Key.W, Key.S));
        var cross = new Move(Axis(Key.Left, Key.Right), Axis(Key.Up, Key.Down));
        if (!_started && pulse == default && cross == default) {
            return;
        }
        _started = true;
        Step(pulse, cross);
        Present();
    }

    private void Step(Move pulse, Move cross) {
        if (_game.PredictedTick == _rules.Ticks) {
            // Deliver the final delayed inputs without predicting another tick.
            _game.Drain();
            return;
        }

        _pulse = pulse;
        _cross = cross;
        _game.Tick();
    }
}
