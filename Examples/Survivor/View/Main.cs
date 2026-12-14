using System.Net;
using Godot;
using Unified;
using Unified.Godot;
using Unified.Net;

namespace Survivor.View;

/// <summary>The host: one match at a time, the local players' controls and the scene's views.</summary>
public partial class Main : Node3D {
    public const int Port = 32719;
    private const string RecordPath = "user://survivor.cfg";

    private readonly Dictionary<PlayerRef, Pad> _locals = [];
    private readonly Pressed[] _pressed = new Pressed[2];
    private ArenaLevel _level = null!;
    private Protocol<Controls> _protocol = null!;
    private GameHost<ArenaState, Controls> _game = null!;
    private Stage _stage = null!;
    private Hud _hud = null!;
    private DevPanel _dev = null!;
    private Feedback _feedback = null!;
    private Menu _menu = null!;
    private Record _record = new(RecordPath);
    private Setup _setup;
    private Role _role;
    private bool _bot;
    private string _caption = "";

    /// <summary>The two keyboard layouts for couch play: WASD and the arrows.</summary>
    /// <summary>The first local player uses WASD or joypad 0, a couch player the arrows or joypad 1.</summary>
    private enum Pad { Keys, Arrows }

    private const float StickDeadzone = 0.4f;

    /// <summary>One-shot presses held until the host accepts the input that carries them.</summary>
    // Fields, not a positional record: TryAdd on a record's Orders property would change a copy and lose the order.
    private struct Pressed {
        public bool Dash;
        public CommandBatch<Order> Orders;
    }

    public override void _Ready() {
        try {
            var arena = GetNode<Node3D>("Arena");
            _level = new ArenaLevel(LevelBaker.Bake(arena));
            _protocol = Game.Protocol(_level);
            _stage = new Stage(this, GetNode<Camera3D>("Camera"));
            _hud = new Hud();
            AddChild(_hud);
            _menu = new Menu();
            AddChild(_menu);
            _hud.Picked += card => Pick(Pad.Keys, card);
            _feedback = new Feedback(_stage);
            AddChild(_feedback);
            _dev = new DevPanel();
            AddChild(_dev);
            _dev.Ordered += order => Send(Pad.Keys, order);
            _menu.Requested += Request;
            var args = OS.GetCmdlineUserArgs();
            if (args.Contains("--check") || args.Contains("--bench")) {
                SetPhysicsProcess(false);
                SetProcess(false);
            }
            if (args.Contains("--check")) {
                Check();
                return;
            }
            if (args.Contains("--bench")) {
                Bench();
                return;
            }
            _bot = args.Contains("--bot");
            _role = Enum.TryParse<Role>(Value(args, "--role"), true, out var role) ? role : Role.Gunner;
            var difficulty = args.Contains("--hard") ? Difficulty.Hard : Difficulty.Normal;
            int best = Value(args, "--best") is { } text ? int.Parse(text) : _record.Best(difficulty);
            var play = new GameLaunch(PlayMode.Local, "127.0.0.1", Port).WithArguments(args);
            _menu.Show(_role, difficulty, play);
            Launch(play, new Setup(difficulty, best), _role, seated: play.Mode != PlayMode.Local || _bot);
            if (play.Mode == PlayMode.Local && !_bot) {
                _menu.Toggle();
            }
        } catch (Exception error) {
            Fail(error);
        }
    }

    private static string? Value(string[] args, string flag) {
        int index = Array.IndexOf(args, flag);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    /// <summary>Start a match. A local game seats its first player from the menu, so their role is their entry.</summary>
    private void Launch(GameLaunch play, Setup setup, Role role, bool seated) {
        // A guest takes the host's Setup from the room. Whoever hosts allows dev orders only in a debug build.
        // A recording plays with the Setup it is given, so a replay keeps it as passed.
        if (play.Mode is PlayMode.Local or PlayMode.Listen) {
            setup = setup with { DevOrders = OS.IsDebugBuild() };
        }
        var match = Game.Start(_level, setup);
        var entry = new Controls(Role: role);
        var options = new RoomOptions { MinimumPlayers = 1, OnDisconnect = Disconnected.Leave, Transport = play.Transport };
        // Hosting again may reuse the old room's port, so the old game closes first. If the new one cannot start, a
        // local match stays behind the menu.
        _game?.Dispose();
        _game = null!;
        GameHost<ArenaState, Controls> game;
        try {
            game = Open(match, play, entry, options);
        } catch {
            Host(Game.Start(_level, setup).Local(Game.Hz, Sample), setup);
            throw;
        }
        _role = role;
        Host(game, setup);
        if (_game.Mode == PlayMode.Local && seated) {
            _locals[_game.AddPlayer(entry)] = Pad.Keys;
        }
        string difficulty = setup.Difficulty == Difficulty.Hard ? "Hard" : "Normal";
        _caption = _game.Mode switch {
            PlayMode.Listen => $"Hosting on port {_game.ListeningPort}  ·  {difficulty}, record {setup.BestWave}",
            PlayMode.Online => $"Joined port {play.Port}",
            PlayMode.Watch => $"Watching port {play.Port}",
            PlayMode.Replay => "Replay",
            _ => $"Local  ·  {difficulty}"
        };
    }

    private GameHost<ArenaState, Controls> Open(Match<ArenaState, Controls> match, GameLaunch play, Controls entry, RoomOptions options) =>
        play.Mode switch {
            PlayMode.Listen => match.Listen(
                _protocol,
                Sample,
                new IPEndPoint(IPAddress.Parse(play.Host), play.Port),
                options: options,
                entry: entry
            ),
            PlayMode.Online => match.Join(_protocol, Sample, play.Host, play.Port, play.Ticket, transport: play.Transport, entry: entry),
            PlayMode.Watch => match.Watch(_protocol, play.Host, play.Port, transport: play.Transport),
            // A recording holds inputs, not the Setup or tuning its match began with, and Survivor records no matches.
            PlayMode.Replay => throw new ArgumentException("Survivor records no matches to replay. Its checks replay theirs."),
            _ => match.Local(Game.Hz, Sample)
        };

    /// <summary>Replace the running game and bind the views to it.</summary>
    private void Host(GameHost<ArenaState, Controls> game, Setup setup) {
        _game?.Dispose();
        _game = game;
        _setup = setup;
        _locals.Clear();
        Array.Clear(_pressed);
        _caption = "";
#if DEBUG
        _game.AttachDiagnostics(this, state => $"{state.Phase} wave {state.Wave + 1}, best {state.BestWave}");
#endif
        _game.Accepted += () => Array.Clear(_pressed);
        _game.Resynchronized += _stage.Reset;
        _stage.Bind(_game);
        _hud.Bind(_game);
        _feedback.Bind(
            _game,
            player => player != default && PadOf(player) is not null,
            player => PadOf(player) is { } pad ? Device(pad) : -1,
            () => new[] { Pad.Keys, Pad.Arrows }.Where(pad => Seated(pad) != default).Select(Device).Where(device => device >= 0)
        );
        _game.Events<MatchOver>().Confirmed += over => Save(over.Value);
        _stage.Reset(0);
    }

    /// <summary>A verified match that raised the record becomes the save, whoever hosts.</summary>
    private void Save(MatchOver over) {
        if (_game.Mode is PlayMode.Local or PlayMode.Listen && over.BestWave > _record.Best(_setup.Difficulty)) {
            _record.Save(_setup.Difficulty, over.BestWave);
        }
    }

    private void Request(Menu.Choice choice) {
        try {
            if (choice.Mode == PlayMode.Local && _game.Mode == PlayMode.Local && _locals.Count == 0) {
                // The backdrop is already a fresh local match. Seat the player in it.
                _role = choice.Role;
                if (_setup.Difficulty == choice.Difficulty) {
                    _locals[_game.AddPlayer(new Controls(Role: choice.Role))] = Pad.Keys;
                    return;
                }
            }
            // A guest starts from the defaults and takes the host's setup with the room's state.
            var setup = choice.Mode == PlayMode.Online ? default : new Setup(choice.Difficulty, _record.Best(choice.Difficulty));
            Launch(new GameLaunch(choice.Mode, choice.Host, choice.Port, choice.Transport), setup, choice.Role, seated: true);
        } catch (Exception error) when (error is System.Net.Sockets.SocketException or ArgumentException or FormatException) {
            _menu.Error(error.Message);
            _menu.Toggle();
        }
    }

    public override void _UnhandledKeyInput(InputEvent input) {
        if (input is not InputEventKey { Pressed: true, Echo: false } key) {
            return;
        }
        switch (key.PhysicalKeycode) {
            case Key.Escape:
                _menu.Toggle();
                break;
            case Key.F2:
                _dev.Toggle();
                break;
            case Key.Space:
                _pressed[(int)Pad.Keys].Dash = true;
                break;
            case Key.Ctrl when key.Location == KeyLocation.Right:
                _pressed[(int)Pad.Arrows].Dash = true;
                break;
            case Key.Key1 or Key.Key2:
                Pick(Pad.Keys, (int)(key.PhysicalKeycode - Key.Key1));
                break;
            case Key.Key9 or Key.Key0:
                Pick(Pad.Arrows, key.PhysicalKeycode == Key.Key9 ? 0 : 1);
                break;
            case Key.F3 when _game.Mode == PlayMode.Local && !_locals.ContainsValue(Pad.Arrows):
                _locals[_game.AddPlayer(new Controls(Role: Role.Runner))] = Pad.Arrows;
                break;
            case Key.F4 when _game.Mode == PlayMode.Local:
                foreach (var (player, pad) in _locals) {
                    if (pad == Pad.Arrows) {
                        _game.RemovePlayer(player);
                        _locals.Remove(player);
                    }
                }
                break;
            case Key.R when _game.Disconnected:
                _game.Reconnect();
                break;
        }
    }

    /// <summary>Pick one of the two cards shown for the oldest pending level-up, naming that level.</summary>
    private void Pick(Pad pad, int card) {
        var player = Seated(pad);
        if (player == default || _hud.Offer(_game, player) is not { } offer) {
            return;
        }
        Send(pad, Order.Choose(card == 0 ? offer.First : offer.Second, offer.Level));
    }

    /// <summary>Queue an order for the pad's next input. Past four in one tick, the extra press is dropped.</summary>
    private void Send(Pad pad, Order order) => _pressed[(int)pad].Orders.TryAdd(order);

    private Pad? PadOf(PlayerRef player) =>
        Seated(Pad.Keys) == player ? Pad.Keys : Seated(Pad.Arrows) == player ? Pad.Arrows : null;

    /// <summary>
    /// The joypad that drives a pad, or -1. In a local match the first connected joypad drives the WASD seat and the
    /// second the arrows seat. Online any joypad drives the local player, whatever device number it has.
    /// </summary>
    private int Device(Pad pad) {
        var joypads = Input.GetConnectedJoypads();
        int index = _game.Mode == PlayMode.Local ? (int)pad : pad == Pad.Keys ? 0 : -1;
        return index >= 0 && index < joypads.Count ? joypads[index] : -1;
    }

    private Pad? PadOfDevice(int device) {
        int index = Input.GetConnectedJoypads().IndexOf(device);
        return _game.Mode != PlayMode.Local ? index >= 0 ? Pad.Keys : null : index is 0 or 1 ? (Pad)index : null;
    }

    /// <summary>Joypad buttons: A dashes, X and Y pick the first or second card, Start opens the menu.</summary>
    public override void _UnhandledInput(InputEvent input) {
        if (input is not InputEventJoypadButton { Pressed: true } button || PadOfDevice(button.Device) is not { } pad) {
            return;
        }
        switch (button.ButtonIndex) {
            case JoyButton.A:
                _pressed[(int)pad].Dash = true;
                break;
            case JoyButton.X:
                Pick(pad, 0);
                break;
            case JoyButton.Y:
                Pick(pad, 1);
                break;
            case JoyButton.Start:
                _menu.Toggle();
                break;
        }
    }

    private PlayerRef Seated(Pad pad) {
        if (_game.Mode != PlayMode.Local) {
            return pad == Pad.Keys && _game.Mode is PlayMode.Online or PlayMode.Listen ? _game.LocalPlayer : default;
        }
        foreach (var (player, device) in _locals) {
            if (device == pad) {
                return player;
            }
        }
        return default;
    }

    private Controls Sample(int tick, PlayerRef player) {
        if (_bot) {
            return Game.Bot(tick, player) with { Role = _role };
        }
        var pad = _game.Mode == PlayMode.Local ? _locals.GetValueOrDefault(player, Pad.Keys) : Pad.Keys;
        if (_menu.Open) {
            return new Controls(Role: _role);
        }
        var (negativeX, positiveX, negativeZ, positiveZ) = pad == Pad.Keys
            ? (Key.A, Key.D, Key.W, Key.S)
            : (Key.Left, Key.Right, Key.Up, Key.Down);
        var pressed = _pressed[(int)pad];
        int device = Device(pad);
        return new Controls(
            Steer(Axis(negativeX, positiveX), device < 0 ? 0 : Input.GetJoyAxis(device, JoyAxis.LeftX)),
            Steer(Axis(negativeZ, positiveZ), device < 0 ? 0 : Input.GetJoyAxis(device, JoyAxis.LeftY)),
            pressed.Dash,
            pressed.Orders,
            _role
        );
    }

    /// <summary>Keys win; otherwise a stick past the deadzone steers in its direction.</summary>
    private static sbyte Steer(sbyte keys, float stick) =>
        keys != 0 ? keys : Math.Abs(stick) < StickDeadzone ? (sbyte)0 : (sbyte)Math.Sign(stick);

    private static sbyte Axis(Key negative, Key positive) =>
        (sbyte)((Input.IsPhysicalKeyPressed(positive) ? 1 : 0) - (Input.IsPhysicalKeyPressed(negative) ? 1 : 0));

    public override void _PhysicsProcess(double delta) {
        try {
            _game.Tick();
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
        var frames = _game.Frames(delta);
        var follow = _game.Mode == PlayMode.Local ? _locals.Keys.FirstOrDefault() : _game.LocalPlayer;
        _stage.Present(frames, follow);
        string status = _game.DisconnectReason is { } reason ? $"{reason}  ·  R to retry" : _caption;
        _hud.Present(frames, _game.Mode == PlayMode.Watch ? default : follow, status, _locals.Count == 0 && _game.Mode == PlayMode.Local, delta);
        _dev.Present(frames.Verified.State<ArenaState>());
        _menu.Status(status);
    }

    public override void _ExitTree() => _game?.Dispose();

    private void Fail(Exception error) {
        ProcessMode = ProcessModeEnum.Disabled;
        GD.PushError(error.ToString());
        GetTree().Quit(1);
    }
}
