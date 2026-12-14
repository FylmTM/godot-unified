using System.Net;
using Godot;
using Unified;
using Unified.Godot;
using Unified.Net;
using Host = Unified.Godot.GameHost<Drift.RaceState, Drift.Drive, Drift.Crossing>;

namespace Drift;

public partial class Main : Node2D {
    private GameLaunch _play;
    private Host _game = null!;
    private int _drivers;
    private bool _lobby;
    private bool _bot;
    private int[] _pads = [];
    private double _waiting;
    private readonly AudioStreamPlayer _horn = new() { VolumeDb = -15 };
    private IDisposable? _recording;
    private Stream? _output;

    public override void _Ready() {
        AddChild(_horn);
        Input.JoyConnectionChanged += PadsChanged;
        try {
            var args = OS.GetCmdlineUserArgs();
            _play = new GameLaunch(PlayMode.Local, "127.0.0.1", 32718).WithArguments(args);
            _bot = args.Contains("--bot");
            _drivers = _play.Mode == PlayMode.Listen ? 2 : 1;
            int option = Array.IndexOf(args, "--drivers");
            if (option >= 0 && (option + 1 == args.Length || !int.TryParse(args[option + 1], out _drivers) || _drivers is < 1 or > 2)) {
                throw new ArgumentException("Choose --drivers 1 or --drivers 2.");
            }
            PadsChanged(0, true);
            int record = Array.IndexOf(args, "--record");
            _lobby = _play.Mode == PlayMode.Local && !_bot && option < 0 && record < 0;
            Restart();
            if (args.Contains("--check")) {
                SetPhysicsProcess(false);
                Check();
                GetTree().Quit();
                return;
            }
            if (record >= 0) {
                if (record + 1 == args.Length || _play.Mode is not (PlayMode.Listen or PlayMode.Local)) {
                    throw new ArgumentException("Use --record <new-file> in local or listen mode.");
                }
                _output = File.Open(args[record + 1], FileMode.CreateNew, System.IO.FileAccess.Write);
                _recording = _play.Mode == PlayMode.Listen
                    ? _game.RecordRoom(_output)
                    : _game.RecordLocal(_output, Race.Protocol());
            }
        } catch (Exception error) {
            Fail(error);
        }
    }

    private void Restart() {
        _game?.Dispose();
        _waiting = 0;
        _game = Open(_play, _drivers, _bot ? Demo : Read);
#if DEBUG
        _game.AttachDiagnostics(this, state => $"Winner  P{state.Winner.Id}    Finish  {state.FinishTick}");
#endif
        _game.Confirmed += notice => {
            int seat = _game.LocalPlayers.IndexOf(notice.Value.Driver);
            if (notice.Value.Lap == Race.Laps || (uint)seat < _drivers) {
                Chime(notice.Value.Lap == Race.Laps ? 1046 : 784);
            }
        };
        ClearTrails();
        _game.Resynchronized += _ => ClearTrails();
        SetPhysicsProcess(true);
        QueueRedraw();
    }

    private static Host Open(GameLaunch play, int drivers, Func<int, int, Drive> wheel) {
        Host game = null!;
        Drive Sample(int tick, PlayerRef player) {
            int controller = game.LocalPlayers.IndexOf(player);
            if ((uint)controller < drivers) {
                return wheel(tick, controller);
            }
            var cars = game.Frames(0).Predicted.Read(game.Predicted.Cars);
            foreach (var id in cars) {
                ref readonly var car = ref cars.Read(id);
                if (car.Driver == player) {
                    return Rival(car);
                }
            }
            throw new InvalidOperationException("Driver has no car.");
        }

        var protocol = Race.Protocol();
        var endpoint = play.Mode == PlayMode.Listen ? new IPEndPoint(IPAddress.Parse(play.Host), play.Port) : null;
        var match = Race.Start();
        game = play.Mode switch {
            PlayMode.Listen => match.Listen(
                protocol,
                Sample,
                endpoint!,
                Race.Finished,
                new RoomOptions { Transport = play.Transport },
                localPlayers: drivers
            ),
            PlayMode.Online => match.Join(
                protocol,
                Sample,
                play.Host,
                play.Port,
                play.Ticket,
                Race.Finished,
                play.Transport,
                localPlayers: drivers
            ),
            PlayMode.Watch => match.Watch(protocol, play.Host, play.Port, Race.Finished, play.Transport),
            PlayMode.Replay => match.Replay(protocol, play.ReplayPath),
            _ => match.Local(Race.Hz, Sample, finished: Race.Finished)
        };
        return game;
    }

    private void PadsChanged(long device, bool connected) {
        _pads = Input.GetConnectedJoypads().ToArray();
        QueueRedraw();
    }

    private int PadIndex(int controller) => _drivers == 2 && _pads.Length == 1 ? controller - 1 : controller;

    private Drive Demo(int tick, int controller) => Script(tick, _game.LocalPlayers[controller].Id - 1);

    private Drive Read(int tick, int controller) {
        bool first = controller == 0;
        bool left = Input.IsPhysicalKeyPressed(first ? Key.A : Key.Left);
        bool right = Input.IsPhysicalKeyPressed(first ? Key.D : Key.Right);
        bool drift = Input.IsKeyPressed(first ? Key.Space : Key.Shift);
        // A single pad pairs with the keyboard. With two pads, each controls its own driver.
        int index = PadIndex(controller);
        if ((uint)index < _pads.Length) {
            int pad = _pads[index];
            float axis = Input.GetJoyAxis(pad, JoyAxis.LeftX);
            left |= axis < -0.3f || Input.IsJoyButtonPressed(pad, JoyButton.DpadLeft);
            right |= axis > 0.3f || Input.IsJoyButtonPressed(pad, JoyButton.DpadRight);
            drift |= Input.IsJoyButtonPressed(pad, JoyButton.A);
        }
        return new((right ? 1 : 0) - (left ? 1 : 0), drift);
    }

    private static Drive Rival(in Car car) {
        int position = car.Distance.ToInt32() % Race.Half;
        int target = car.Driver.Id == 2 ? 10 : -24;
        int error = target - car.Lane.ToInt32();
        bool drift = position is > 490 and < 545;
        return new(Math.Abs(error) <= 5 ? 0 : Math.Sign(error), drift);
    }

    public override void _UnhandledInput(InputEvent input) {
        bool start = input is InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.Start };
        var key = input is InputEventKey { Pressed: true, Echo: false } pressed ? pressed.Keycode : Key.None;
        if (_lobby && (start || key is Key.Enter or Key.Tab)) {
            _lobby = false;
            _drivers = key == Key.Tab || start && _pads.Length >= 2 ? 2 : 1;
            if (_drivers == 2) {
                Restart();
            }
        } else if (start || key == Key.R) {
            if (_game.Disconnected) {
                _game.Reconnect();
            } else if (_game.Finished || _play.Mode == PlayMode.Local) {
                StopRecording();
                Restart();
            }
        } else if (key == Key.Escape && _play.Mode == PlayMode.Local) {
            _lobby = true;
            _drivers = 1;
            StopRecording();
            Restart();
        }
    }

    public override void _PhysicsProcess(double delta) {
        if (_lobby) {
            return;
        }
        try {
            int before = _game.VerifiedTick;
            _game.Tick();
            if (before < Race.Countdown && _game.VerifiedTick / Race.Hz > before / Race.Hz) {
                Chime(_game.VerifiedTick >= Race.Countdown ? 880 : 440);
            }
            _waiting = before == _game.VerifiedTick ? _waiting + delta : 0;
            if (_bot && _game.Disconnected) {
                throw new IOException(_game.DisconnectReason);
            }
            RememberTrails();
            QueueRedraw();
            if (_game.Finished) {
                SetPhysicsProcess(false);
                StopRecording();
                GD.Print($"Drift finish tick={_game.VerifiedTick} winner=P{_game.Verified.Winner.Id} digest={Digest(_game):x16}");
                if (_bot) {
                    GetTree().Quit();
                }
            }
        } catch (Exception error) {
            Fail(error);
        }
    }

    private void Chime(int frequency) {
        if (AudioServer.GetDriverName() == "Dummy") {
            return;
        }
        const int rate = 22050;
        int samples = rate / 5;
        var data = new byte[samples * 2];
        for (int i = 0; i < samples; i++) {
            double phase = Math.Tau * frequency * i / rate;
            double envelope = 1 - i / (double)samples;
            short sample = (short)(Math.Sin(phase) * envelope * envelope * short.MaxValue);
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2), sample);
        }
        _horn.Stop();
        _horn.Stream?.Dispose();
        _horn.Stream = new AudioStreamWav { MixRate = rate, Format = AudioStreamWav.FormatEnum.Format16Bits, Data = data };
        _horn.Play();
    }

    private void StopRecording() {
        _recording?.Dispose();
        _recording = null;
        _output?.Dispose();
        _output = null;
    }

    private void Fail(Exception error) {
        ProcessMode = ProcessModeEnum.Disabled;
        GD.PushError(error.ToString());
        GetTree().Quit(1);
    }

    public override void _ExitTree() {
        Input.JoyConnectionChanged -= PadsChanged;
        _horn.Stop();
        _horn.Stream?.Dispose();
        StopRecording();
        _game?.Dispose();
    }
}
