using Godot;
using Unified;
using Unified.Godot;

namespace Beacon.View;

public partial class Main : Node3D {
    [Export] public Encounter Encounter { get; set; } = null!;
    [Export] public PackedScene Wisp { get; set; } = null!;

    private GameHost<BattleState, Controls, Effect> _game = null!;
    private Court _court = null!;
    private Hud _hud = null!;
    private RoomPanel _room = null!;
    private Rules _rules;
    private Buttons _pressed;
    private bool _bot;
    private bool _paused;
    private int _effects;

    public override void _Ready() {
        try {
            var args = OS.GetCmdlineUserArgs();
            if (Encounter == null || Wisp == null) {
                throw new InvalidOperationException("Assign the Encounter resource and the Wisp scene on Beacon.");
            }
            if (!Start(args)) {
                return;
            }
            _court = new Court(this, Wisp);
            _hud = new Hud();
            AddChild(_hud);
            AddChild(_room);
            _room.Requested += Switch;
            _room.Retry += Retry;
            _room.Toggled += () => _pressed = Buttons.None;
            Bind();
            if (args.Contains("--check") && _game.Mode == PlayMode.Local) {
                Check();
            }
        } catch (Exception error) {
            Fail(error);
        }
    }

    private Controls Sample(int tick, PlayerRef player) {
        if (player != _game.LocalPlayer) {
            return Controls.Companion(tick, player);
        }
        if (_room.Open) {
            return default;
        }
        return _bot ? Controls.Companion(tick, player) : new Controls(Axis(Key.D, Key.A), Axis(Key.S, Key.W), _pressed);
    }

    private static sbyte Axis(Key positive, Key negative) =>
        (sbyte)((Input.IsPhysicalKeyPressed(positive) ? 1 : 0) - (Input.IsPhysicalKeyPressed(negative) ? 1 : 0));

    public override void _Input(InputEvent input) {
        if (input is InputEventKey { Pressed: true, Echo: false } key &&
            (key.Keycode == Key.F2 || _room.Open && key.Keycode == Key.Escape)) {
            _room.Toggle();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _UnhandledKeyInput(InputEvent input) {
        if (!_room.Open && input is InputEventKey { Pressed: true, Echo: false } key) {
            switch (key.PhysicalKeycode) {
                case Key.Space: _pressed |= Buttons.Dash; break;
                case Key.E: _pressed |= Buttons.Pulse; break;
                case Key.R when _game.Disconnected: Retry(); break;
                case Key.R when _game.Mode == PlayMode.Local: Switch(PlayMode.Local); break;
                case Key.R when _game.Mode == PlayMode.Replay: Seek(0, false); break;
                case Key.Comma when _game.Mode == PlayMode.Replay: Seek(Math.Max(0, _game.VerifiedTick - 1), true); break;
                case Key.Left when _game.Mode == PlayMode.Replay: Seek(Math.Max(0, _game.VerifiedTick - Battle.Hz), true); break;
                case Key.P when !_game.Finished && _game.Mode is PlayMode.Local or PlayMode.Replay: _paused = !_paused; break;
                case Key.Period when _paused: Step(0); break;
#if DEBUG
                case Key.F3 when _game.Mode == PlayMode.Local: SaveReport(); break;
                case Key.F4 when _game.Mode == PlayMode.Local: ReviewReport(); break;
#endif
            }
        }
    }

    private void Seek(int tick, bool pause) {
        try {
            _game.Seek(tick);
            _effects = 0;
            _paused = pause;
            SetPhysicsProcess(true);
        } catch (Exception error) {
            Fail(error);
        }
    }

    public override void _PhysicsProcess(double delta) {
        if (!_paused) {
            Step(delta);
        }
    }

    private void Step(double delta) {
        try {
            if (_drop) {
                SimulateDisconnect();
            }
            int previous = _game.VerifiedTick;
            _game.Tick();
#if DEBUG
            if (_reviewTick == _game.VerifiedTick) {
                _paused = true;
                _reviewTick = null;
            }
#endif
            _waiting = previous == _game.VerifiedTick ? _waiting + delta : 0;
            if (_game.Finished) {
                _paused = false;
                SetPhysicsProcess(false);
                if (_bot || _game.Mode != PlayMode.Replay) {
                    Report();
                }
            } else if (_bot && _game.Disconnected && _resumeIn == 0) {
                throw new IOException(_game.DisconnectReason);
            }
        } catch (Exception error) {
            Fail(error);
        }
    }

    public override void _Process(double delta) {
        try {
            Present(delta);
        } catch (Exception error) {
            Fail(error);
        }
    }

    private void Present(double delta) {
        var views = _game.Frames(delta);
        _court.Present(views, _game.LocalPlayer);
        string? status = ConnectionStatus();
        _hud.Present(views, _game.LocalPlayer, _rules, _game.Mode, status);
        if (_room.Open) {
            _room.Status(status ?? _caption, _game.Disconnected, _game.Mode == PlayMode.Listen && _game.Finished);
        }
    }

    public override void _ExitTree() {
        try {
            StopRecording();
#if DEBUG
            EndCapture();
#endif
        } finally {
            _game?.Dispose();
        }
    }
}
