using System.Net;
using Godot;
using Unified;
using Unified.Godot;
using Unified.Net;

namespace Beacon.View;

public partial class Main {
    [ExportGroup("Play")]
    [Export] public PlayMode Mode { get; set; }
    [Export] public string Address { get; set; } = "127.0.0.1";
    [Export(PropertyHint.Range, "1,65535,1")] public int Port { get; set; } = Network.Port;
    [Export] public RoomTransport Transport { get; set; }
    [Export(PropertyHint.GlobalFile, "*.uni")] public string ReplayFile { get; set; } = "";

    private FileStream? _recording;
    private IDisposable? _capture;
    private double _waiting;
    private string _caption = "";

    private bool Start(string[] args) {
        string? Value(string flag) {
            int index = Array.IndexOf(args, flag);
            return index < 0 ? null : index + 1 < args.Length ? args[index + 1] : throw new ArgumentException($"Missing value for {flag}.");
        }

        _rules = Value("--rules") is { } path ? Rules.Load(path) : Encounter.Freeze();
        if (Value("--save-rules") is { } output) {
            _rules.Save(output);
            GD.Print($"Saved Beacon rules to {output}.");
            ProcessMode = ProcessModeEnum.Disabled;
            GetTree().Quit();
            return false;
        }

        bool check = args.Contains("--check");
        _bot = check || args.Contains("--bot");
        _drop = args.Contains("--drop");
        var settings = check ? new GameLaunch(PlayMode.Local, "127.0.0.1", Network.Port)
            : new GameLaunch(Mode, Address, Port, Transport, ReplayFile);
        var play = settings.WithArguments(args);
        var recording = Value("--record");
        if (recording != null && (check || play.Mode is not (PlayMode.Listen or PlayMode.Local))) {
            throw new ArgumentException("--record requires solo play or --listen.");
        }
        _game = Create(play, check);
        _room = new RoomPanel();
        _room.SetEndpoint(play);
        if (recording != null) {
            _recording = File.Open(recording, FileMode.CreateNew, System.IO.FileAccess.Write);
            _capture = play.Mode == PlayMode.Listen
                ? _game.RecordRoom(_recording)
                : _game.RecordLocal(_recording, Network.Protocol(_rules));
        }
        if (_game.Mode == PlayMode.Listen) {
            GD.Print($"Beacon listening on {play.Host}:{_game.ListeningPort} ({play.Transport}).");
        }
        if (_drop && _game.Mode != PlayMode.Online) {
            throw new ArgumentException("--drop requires --join.");
        }
        return true;
    }

    private GameHost<BattleState, Controls, Effect> Create(GameLaunch play, bool check = false) {
        var protocol = Network.Protocol(_rules);
        static bool Finished(BattleState state) => state.FinishedAt > 0;
        var bind = play.Mode == PlayMode.Listen ? new IPEndPoint(IPAddress.Parse(play.Host), play.Port) : null;
        var match = Battle.Start(_rules);
        var game = play.Mode switch {
            PlayMode.Listen => match.Listen(protocol, Sample, bind!, Finished, new RoomOptions { Transport = play.Transport }),
            PlayMode.Online => match.Join(protocol, Sample, play.Host, play.Port, play.Ticket, Finished, play.Transport),
            PlayMode.Watch => match.Watch(protocol, play.Host, play.Port, Finished, play.Transport),
            PlayMode.Replay => match.Replay(protocol, play.ReplayPath),
            _ => match.Local(Battle.Hz, Sample, check ? CheckDelay : 0, delayedSlot: 1, finished: Finished)
        };
        string transport = play.Transport == RoomTransport.Tcp ? "TCP" : "UDP";
        _caption = play.Mode switch {
            PlayMode.Local => "Solo   ·   Local companion",
            PlayMode.Replay => "Replay",
            PlayMode.Listen => $"Hosting   ·   {play.Host}:{game.ListeningPort}   ·   {transport}",
            PlayMode.Watch => $"Watching   ·   Port {play.Port}   ·   {transport}",
            _ => $"Co-op   ·   Port {play.Port}   ·   {transport}"
        };
        return game;
    }

    private string? ConnectionStatus() {
        if (_paused) {
            return $"Paused at tick {_game.VerifiedTick}";
        }
        if (_game.Disconnected) {
            return $"{_game.DisconnectReason}   ·   R to retry";
        }
        if (_game.Mode is PlayMode.Local or PlayMode.Replay || _game.Finished) {
            return null;
        }
        if (_game.VerifiedTick == 0) {
            return _game.Mode == PlayMode.Listen ? $"{_caption}\nWaiting for a teammate" : "Waiting for the room";
        }
        return _waiting >= 1 ? "Waiting for the room to resume   ·   F2 for options" : null;
    }

    private void Bind() {
#if DEBUG
        BeginCapture();
        _diagnostics = _game.AttachDiagnostics(this, state => $"Integrity {state.Integrity} · Wisps defeated {state.Defeated}");
#endif
        _game.Accepted += () => _pressed = Buttons.None;
        _game.Resynchronized += _court.Reset;
        _paused = false;
        _game.Emitted += _court.Emit;
        _game.Retracted += _court.Retract;
        _game.Confirmed += _ => _effects++;
        _pressed = Buttons.None;
        _waiting = 0;
        _effects = 0;
        _court.Reset(0);
        _hud.Reset();
        SetPhysicsProcess(true);
        Present(0);
    }

    private void Switch(PlayMode mode) {
        if (!_game.Finished && _game.Mode is PlayMode.Listen or PlayMode.Online && mode != PlayMode.Local) {
            _room.Error(_game.Disconnected ? "Reconnect to keep your seat, or start solo to leave." : "Start solo to leave this match first.");
            return;
        }
        GameHost<BattleState, Controls, Effect> next;
        try {
            next = Create(_room.Read(mode));
        } catch (System.Net.Sockets.SocketException) {
            _room.Error("Cannot host here. Check the local address and port.");
            return;
        } catch (ArgumentException error) {
            _room.Error(error.Message);
            return;
        }
        Activate(next);
    }

    private void Activate(GameHost<BattleState, Controls, Effect> next) {
        StopRecording();
        _game.Dispose();
        _game = next;
        _drop = false;
        if (_room.Open) {
            _room.Toggle();
        }
        Bind();
    }

    private void Retry() {
        if (_game.Disconnected) {
            _game.Reconnect();
            if (_room.Open) {
                _room.Toggle();
            }
        }
    }

    private void StopRecording() {
        _capture?.Dispose();
        _capture = null;
        _recording?.Dispose();
        _recording = null;
    }

    private void Report() {
        StopRecording();
        var frame = _game.Frames(0).Verified;
        GD.Print($"Beacon tick={frame.Tick} events={_effects} replayed={_game.ReplayedTicks} digest={StateHash.Match(frame):x16}");
        if (_bot) {
            GetTree().Quit();
        }
    }

    private void Fail(Exception error) {
        ProcessMode = ProcessModeEnum.Disabled;
        GD.PushError(error.ToString());
        GetTree().Quit(1);
    }
}
