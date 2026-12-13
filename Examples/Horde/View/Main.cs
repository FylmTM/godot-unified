using Godot;
using Unified;

namespace Horde;

public partial class Main : Node2D {
    [Export] public SwarmSettings Settings { get; set; } = null!;

    private const int Delay = 6;
    private readonly Queue<Move> _remote = new();
    private Rules _rules;
    private Session<Move, Volley> _session = null!;
    private Volley _last;
    private bool _started;

    public override void _Ready() {
        _rules = Settings.Freeze();
        CreateCrowd();
        Restart();
        var args = OS.GetCmdlineUserArgs();
        if (args.Contains("--check") || args.Contains("--bench")) {
            Check(args.Contains("--bench"));
        }
    }

    public override void _ExitTree() => _session?.Dispose();

    private void Restart() {
        _session?.Dispose();
        _session = Swarm.Start(_rules);
        _session.Confirmed += notice => _last = notice.Value;
        _remote.Clear();
        _last = default;
        _started = false;
        Present();
    }

    public override void _UnhandledKeyInput(InputEvent input) {
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.R }) {
            Restart();
        }
    }

    private static int Axis(Key negative, Key positive) =>
        (Input.IsPhysicalKeyPressed(positive) ? 1 : 0) - (Input.IsPhysicalKeyPressed(negative) ? 1 : 0);

    public override void _PhysicsProcess(double delta) {
        if (_session.Verified.Tick >= _rules.Ticks) {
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
        if (_session.Predicted.Tick == _rules.Ticks) {
            // The clock has stopped. Deliver the remaining inputs without predicting another tick.
            if (_remote.TryDequeue(out var pending)) {
                _session.Submit(_session.Verified.Tick + 1, 1, pending);
                _session.Reconcile();
            }
            return;
        }

        int tick = _session.Predicted.Tick + 1;
        _session.Submit(tick, 0, pulse);
        _remote.Enqueue(cross);
        if (_remote.Count > Delay) {
            _session.Submit(tick - Delay, 1, _remote.Dequeue());
        }
        _session.Advance();
    }
}
