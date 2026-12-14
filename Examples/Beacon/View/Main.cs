using System.Net.Sockets;
using Godot;
using Unified;
using Unified.Net;

namespace Beacon.View;

public partial class Main : Node3D {
    [Export] public Encounter Encounter { get; set; } = null!;

    private const int CheckTicks = 256;
    private const int CheckDelay = 6;
    private Match<BattleState, Controls, Effect> _game = null!;
    private LocalClient<Controls, Effect>? _client;
    private Playback<Controls>? _playback;
    private FileStream? _file;
    private Court _court = null!;
    private Hud _hud = null!;
    private Rules _rules;
    private int _port;
    private bool _check;
    private bool _bot;
    private bool _drop;
    private bool _finished;
    private bool _disconnected;
    private int _resumeIn;
    private int _effects;
    private Buttons _pressed;

    public override void _Ready() {
        try {
            var args = OS.GetCmdlineUserArgs();
            _check = args.Contains("--check");
            _bot = _check || args.Contains("--bot");
            _drop = args.Contains("--drop");
            _rules = Encounter.Freeze();
            _game = Battle.Start(_rules);
            var protocol = Network.Protocol(_rules);
            int join = Array.IndexOf(args, "--join");
            int play = Array.IndexOf(args, "--replay");
            if (join >= 0) {
                _port = int.Parse(args[join + 1]);
                _client = new LocalClient<Controls, Effect>(_game.Session, protocol);
                _client.Connect(_port);
            } else if (play >= 0) {
                _file = File.OpenRead(args[play + 1]);
                _playback = new Playback<Controls>(_file, protocol);
            }

            _court = new Court(this);
            _hud = new Hud();
            AddChild(_hud);
            _game.Session.Emitted += _court.Emit;
            _game.Session.Retracted += _court.Retract;
            _game.Session.Confirmed += notice => {
                _court.Confirm(notice);
                _effects++;
            };
            Present(0);
        } catch (Exception ex) {
            Fail(ex);
        }
    }

    public override void _UnhandledKeyInput(InputEvent @event) {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key) {
            return;
        }
        if (_disconnected) {
            if (key.PhysicalKeycode == Key.R) {
                _disconnected = false;
                _resumeIn = 1;
            }
            return;
        }
        switch (key.PhysicalKeycode) {
            case Key.Space:
                _pressed |= Buttons.Dash;
                break;
            case Key.E:
                _pressed |= Buttons.Pulse;
                break;
            case Key.R when _client == null:
                GetTree().ReloadCurrentScene();
                break;
        }
    }

    private static sbyte Axis(Key positive, Key negative) =>
        (sbyte)((Input.IsPhysicalKeyPressed(positive) ? 1 : 0) - (Input.IsPhysicalKeyPressed(negative) ? 1 : 0));

    private Controls Sample(int tick, PlayerRef local) => _bot
        ? Controls.Companion(tick, local)
        : new Controls(Axis(Key.D, Key.A), Axis(Key.S, Key.W), _pressed);

    public override void _PhysicsProcess(double delta) {
        if (_finished || _disconnected) {
            return;
        }
        var session = _game.Session;
        int tick = session.Predicted.Tick + 1;
        try {
            if (_playback != null) {
                if (!_playback.Step(session)) {
                    Finish();
                }
                return;
            }
            if (_client != null) {
                if (_drop && tick > Battle.Hz * 2) {
                    _drop = false;
                    _client.Disconnect();
                    _resumeIn = Battle.Hz / 4;
                }
                if (_resumeIn > 0) {
                    if (--_resumeIn == 0) {
                        _client.Connect(_port);
                    }
                    return;
                }
                try {
                    _client.Pump();
                } catch (EndOfStreamException) when (_game.Verified.FinishedAt != 0) {
                    Finish();
                    return;
                }
                if (_game.Verified.FinishedAt != 0) {
                    Finish();
                    return;
                }
                if (_client.Connected && _client.Advance(Sample(tick, _client.Player))) {
                    _pressed = Buttons.None;
                }
                return;
            }

            var left = session.Predicted.PlayerAt(0);
            var right = session.Predicted.PlayerAt(1);
            session.Submit(tick, 0, Sample(tick, left));
            _pressed = Buttons.None;
            int otherTick = _check ? tick - CheckDelay : tick;
            if (otherTick > 0) {
                session.Submit(otherTick, 1, Controls.Companion(otherTick, right));
            }
            if (!session.Advance()) {
                throw new InvalidOperationException("Local input stalled.");
            }
            if (_check && tick == CheckTicks) {
                if (session.ReplayedTicks == 0 || _effects == 0 || session.Verified.Tick != CheckTicks - CheckDelay) {
                    throw new InvalidOperationException("Missing correction, event or verification.");
                }
                Finish();
            } else if (!_check && _game.Verified.FinishedAt != 0) {
                Finish();
            }
        } catch (Exception ex) when (!_bot && _client != null && ex is SocketException or EndOfStreamException) {
            if (session.Predicted.Tick >= tick) {
                _pressed = Buttons.None;
            }
            _client.Disconnect();
            _disconnected = true;
        } catch (Exception ex) {
            Fail(ex);
        }
    }

    public override void _Process(double delta) {
        if (!_finished) {
            try {
                Present(delta);
            } catch (Exception ex) {
                Fail(ex);
            }
        }
    }

    private void Present(double delta) {
        var session = _game.Session;
        var views = new ViewFrames(session.Predicted, session.Verified, delta, Battle.Hz);
        var local = _client?.Player ?? views.Predicted.PlayerAt(0);
        _court.Present(views, local);
        _hud.Present(views, local, _rules, _client != null, _playback != null, _disconnected);
    }

    private void Finish() {
        _finished = true;
        Present(0);
        var frame = _game.Session.Verified;
        GD.Print($"Beacon tick={frame.Tick} events={_effects} replayed={_game.Session.ReplayedTicks} digest={StateHash.Match(frame):x16}");
        if (_bot) {
            GetTree().Quit();
        }
    }

    private void Fail(Exception ex) {
        _finished = true;
        GD.PushError(ex.ToString());
        GetTree().Quit(1);
    }

    public override void _ExitTree() {
        _client?.Dispose();
        _file?.Dispose();
        _game?.Dispose();
    }
}
