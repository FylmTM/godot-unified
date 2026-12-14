using System.Net;
using System.Net.Sockets;
using Unified.Net;

namespace Unified.Godot;

internal sealed class ReplayHost<TState, TInput, TEvent> : GameHost<TState, TInput, TEvent>
    where TState : unmanaged
    where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput>
    where TEvent : unmanaged, IEquatable<TEvent> {
    private readonly Stream _stream;
    private readonly Playback<TInput> _playback;

    internal ReplayHost(
        Match<TState, TInput, TEvent> match,
        Protocol<TInput> protocol,
        string path
    ) : base(match, protocol.TickRate, PlayMode.Replay) {
        _stream = File.OpenRead(path);
        try {
            _playback = new Playback<TInput>(_stream, protocol);
        } catch {
            _stream.Dispose();
            throw;
        }
    }

    private protected override bool Advance() {
        Finished = !_playback.Step(Session);
        return !Finished;
    }

    public override void Seek(int tick) {
        _playback.Seek(Session, tick);
        Finished = false;
        ResetViews(tick);
    }

    private protected override void Close() => _stream.Dispose();
}

internal sealed class OnlineHost<TState, TInput, TEvent> : GameHost<TState, TInput, TEvent>
    where TState : unmanaged
    where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput>
    where TEvent : unmanaged, IEquatable<TEvent> {
    private const int InputBuffer = 16;
    private readonly LocalClient<TInput, TEvent> _client;
    private readonly TInput[] _samples;
    private readonly Func<int, PlayerRef, TInput>? _sample;
    private readonly Predicate<TState>? _finished;
    private readonly Session<TInput, TEvent>? _referee;
    private readonly LocalServer<TInput, TEvent>? _room;
    private readonly string _host;
    private readonly int _port;
    private long? _finishing;

    internal OnlineHost(
        Match<TState, TInput, TEvent> match,
        Protocol<TInput> protocol,
        Func<int, PlayerRef, TInput>? sample,
        string host,
        int port,
        Guid ticket,
        Predicate<TState>? finished,
        RoomTransport transport,
        IPEndPoint? bind = null,
        RoomOptions? options = null,
        int localPlayers = 1
    ) : base(match, protocol.TickRate, bind != null ? PlayMode.Listen : sample == null ? PlayMode.Watch : PlayMode.Online) {
        _sample = sample;
        _host = host;
        _port = port;
        _finished = finished;
        _client = new(Session, protocol, ticket, transport, inputBuffer: InputBuffer, localPlayers: localPlayers);
        _samples = new TInput[localPlayers];
        _client.Resynchronized += ResetViews;
        try {
            if (bind != null) {
                _referee = Session.Replica();
                _room = new(_referee, protocol, bind, options);
                _port = _room.Port;
            }
            Reconnect();
        } catch {
            Close();
            throw;
        }
    }

    public override PlayerRef LocalPlayer => _client.Player;
    public override ReadOnlySpan<PlayerRef> LocalPlayers => _client.LocalPlayers;
    public override IDisposable RecordRoom(Stream output) => _room?.Record(output) ?? base.RecordRoom(output);
    public override int ListeningPort => _room?.Port ?? 0;
    public override string? LastMismatch => _client.LastMismatch;
    public override Guid Ticket => _client.Ticket;
    public override int PendingInputs => Finished || _sample == null ? 0 : _client.InputTick - PredictedTick;

    public override void Disconnect() {
        _client.Disconnect();
        DisconnectReason = "Disconnected";
    }

    public override void Reconnect() {
        try {
            if (Mode == PlayMode.Watch) {
                _client.Watch(_host, _port);
            } else {
                _client.Connect(_host, _port);
            }
            DisconnectReason = null;
        } catch (SocketException) {
            DisconnectReason = $"Cannot connect to {_host} on port {_port}";
        }
    }

    private protected override bool Advance() {
        int previous = PredictedTick;
        if (_room != null) {
            _room.Pump();
            if (_finishing is { } start) {
                Finished = _room.Drained || Environment.TickCount64 - start >= 1000;
                if (Finished) {
                    _room.Dispose();
                }
                return false;
            }
            if (_finished?.Invoke(_referee!.Verified.State<TState>()) != true && _room.Step()) {
                _room.Pump();
            }
        }
        try {
            _client.Pump();
        } catch (RoomRejectedException error) {
            DisconnectReason = error.Reason;
            return false;
        } catch (Exception error) when (error is SocketException or EndOfStreamException) {
            DisconnectReason = "Connection lost";
        }
        Finished = _finished?.Invoke(Verified) == true;
        if (Finished) {
            DisconnectReason = null;
            if (_room?.Drained == true) {
                _room.Dispose();
            } else if (_room != null) {
                _room.Open = false;
                _finishing = Environment.TickCount64;
                Finished = false;
                return PredictedTick > previous;
            }
        }
        if (Finished || _sample == null || !_client.CanAdvance) {
            return PredictedTick > previous;
        }
        int tick = checked(_client.InputTick + 1);
        var players = LocalPlayers;
        for (int i = 0; i < players.Length; i++) {
            _samples[i] = _sample(tick, players[i]);
        }
        try {
            if (!_client.AdvanceParty(_samples)) {
                return PredictedTick > previous;
            }
        } catch (Exception error) when (error is SocketException or EndOfStreamException) {
            Disconnect();
            // A send can fail after accepting an input. The client will resend it after reconnecting.
            if (_client.InputTick != tick) {
                return PredictedTick > previous;
            }
        }
        Accept();
        return PredictedTick > previous;
    }

    private protected override void Close() {
        _client.Dispose();
        _room?.Dispose();
        _referee?.Dispose();
    }
}
