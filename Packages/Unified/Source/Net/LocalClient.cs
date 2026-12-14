using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Unified.Net;

/// <summary>One trusted player or spectator. Persist the ticket privately to reclaim this member after a restart.</summary>
public sealed class LocalClient<TInput> : IDisposable
    where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> {
    private readonly Session<TInput> _session;
    private readonly Protocol<TInput> _protocol;
    private readonly Authority<TInput> _authority;
    private readonly RoomTransport _transport;
    private readonly TInput[] _local;
    private Channel? _link;
    private Socket? _connecting;
    private Task? _connect;
    private int _slot = -1;
    private int _sent;
    private bool _disposed;
    private long _attempt;
    private long _started;
    private string _host = "";
    private int _port;
    private bool _recovering;
    private bool _rebased;
    private bool _welcome;
    private bool _watch;
    private int _joinTick;
    private ulong _joinDigest;
    private byte[]? _image;
    private Session<TInput>? _joining;

    private int _lastProgress;
    private int _holdUntil;
    private int _nextFeedback;
    internal const int BufferLimit = 16;

    /// <summary>Last accepted local input. May run ahead of prediction on a slow connection.</summary>
    public int InputTick { get; private set; }
    // The datagram link's smoothed round trip and current retry wait, for checks. Negative over TCP.
    internal double RoundTripMs => _link?.RoundTripMs ?? -1;
    internal int RetryMs => _link?.RetryMs ?? -1;
    public bool CanAdvance => Connected && !_watch && _session.Verified.Tick >= _holdUntil &&
        InputTick - _session.Verified.Tick < _local.Length && InputTick - _lastProgress < _session.PredictionWindow;
    public Guid Ticket { get; }
    public bool Connected { get; private set; }
    public bool Spectating => _watch;
    public PlayerRef Player { get; private set; }
    public int Lead => _session.Predicted.Tick - _session.Verified.Tick;
    public string? LastMismatch { get; private set; }
    public int Repairs { get; private set; }
    /// <summary>Own inputs the room finalized without, because they arrived after RoomOptions.LateInput.</summary>
    public int Replaced => _authority.Replaced;
    public event Action<int>? Resynchronized;

    /// <summary>
    /// What this player chose before joining, such as a role. In a match with a changing roster the room finalizes it as their input on the
    /// tick they join, so the update reads it with <c>game.Input(player)</c> in its Joined loop. Set before connecting.
    /// </summary>
    public TInput Entry { get; set; }

    public LocalClient(
        Session<TInput> session,
        Protocol<TInput> protocol,
        Guid ticket = default,
        RoomTransport transport = RoomTransport.Tcp,
        int inputBuffer = BufferLimit
    ) {
        protocol.ValidateRoom(session);
        if (!Enum.IsDefined(transport)) {
            throw new ArgumentOutOfRangeException(nameof(transport));
        }
        _transport = transport;
        Ticket = ticket == Guid.Empty ? Guid.NewGuid() : ticket;
        _session = session;
        _protocol = protocol;
        _authority = new(protocol);
        if ((uint)inputBuffer > BufferLimit) {
            throw new ArgumentOutOfRangeException(nameof(inputBuffer));
        }
        _local = new TInput[session.PredictionWindow + inputBuffer];
    }

    public void Connect(int port) => Connect(IPAddress.Loopback.ToString(), port);
    public void Connect(string host, int port) => Open(host, port, false);
    public void Watch(string host, int port) => Open(host, port, true);

    private void Open(string host, int port, bool watch) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!watch && !_session.TracksMembers && !Entry.Equals(default)) {
            throw new InvalidOperationException(
                "A fixed roster has no join tick to carry an entry. Pass the choice to the initializer or send it as input."
            );
        }
        if (_link != null || _connecting != null || (_slot >= 0 && watch) || (_watch && !watch)) {
            throw new InvalidOperationException("Disconnect before reconnecting in the same role.");
        }
        // Different tries from this machine can arrive in reverse order.
        _attempt = Math.Max(System.Diagnostics.Stopwatch.GetTimestamp(), _attempt + 1);
        _started = Environment.TickCount64;
        _host = host;
        _port = port;
        _watch = watch;
        _connecting = _transport == RoomTransport.Tcp
            ? new Socket(SocketType.Stream, ProtocolType.Tcp)
            : new Socket(SocketType.Dgram, ProtocolType.Udp);
        try {
            if (_transport == RoomTransport.Datagram && IPAddress.TryParse(host, out var address)) {
                _connecting.Connect(address, port);
                Hello();
            } else {
                _connect = _connecting.ConnectAsync(host, port);
            }
        } catch {
            Disconnect();
            throw;
        }
    }

    private void Hello() {
        var channel = _transport == RoomTransport.Tcp
            ? new Channel(_connecting!, _protocol.MessageSize)
            : new Channel(DatagramSocket.Connect(_connecting!), _protocol.MessageSize);
        _connecting = null;
        _connect = null;
        _link = channel;
        Span<byte> hello = stackalloc byte[Channel.HelloSize + TInput.Size];
        hello.Clear();
        _protocol.Header(hello, live: true);
        Ticket.TryWriteBytes(hello[24..40]);
        BinaryPrimitives.WriteInt32LittleEndian(hello[40..], _session.Verified.Tick);
        BinaryPrimitives.WriteInt32LittleEndian(hello[44..], _session.PredictionWindow);
        BinaryPrimitives.WriteUInt64LittleEndian(hello[48..], _protocol.Digest(_session.Verified));
        BinaryPrimitives.WriteInt32LittleEndian(hello[56..], _watch ? _session.Predicted.Tick : InputTick);
        BinaryPrimitives.WriteInt32LittleEndian(hello[60..], _watch ? 1 : _recovering ? 2 : _slot >= 0 ? 3 : 0);
        BinaryPrimitives.WriteInt64LittleEndian(hello[64..], _attempt);
        Entry.Encode(hello[Channel.HelloSize..]);
        channel.Send(hello);
    }

    public void Disconnect() {
        _link?.Dispose();
        _link = null;
        _connecting?.Dispose();
        _connecting = null;
        _connect = null;
        _joining?.Dispose();
        _joining = null;
        _image = null;
        _welcome = Connected = false;
    }

    /// <summary>Apply all available final inputs in one correction. Pump while connecting, playing and waiting for peers.</summary>
    public void Pump() {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try {
            const int handshakeTimeoutMs = 15000;
            if (!Connected && (_link != null || _connect != null) && Environment.TickCount64 - (_link?.LastReceive ?? _started) > handshakeTimeoutMs) {
                throw new SocketException((int)SocketError.TimedOut);
            }
            if (_connect != null) {
                if (!_connect.IsCompleted) {
                    return;
                }
                _connect.GetAwaiter().GetResult();
                Hello();
            }
            var link = _link ?? throw new InvalidOperationException("Connect before polling.");
            link.Poll();
            link.Flush();
            if (!Connected && !Join(link)) {
                return;
            }
            int length = _protocol.RowSize;
            if (_watch) {
                for (int i = 0; i < 256 && link.Receive(length); i++) {
                    _authority.Apply(_session, link.Message(length));
                }
                return;
            }
            SendInputs(link);
            length++; // Live players receive one extra byte with their queue depth at the server.
            int? ahead = null;
            int available = Math.Min(_sent, _session.Predicted.Tick);
            while (_session.Verified.Tick + _authority.Pending < available && link.Receive(length)) {
                int next = _session.Verified.Tick + _authority.Pending + 1;
                var row = link.Message(length);
                int member = BinaryPrimitives.ReadInt32LittleEndian(row[(4 + _slot * (4 + TInput.Size))..]);
                if (member != Player.Id) {
                    throw new InvalidDataException("Local member replaced without a new assignment.");
                }
                ahead = (sbyte)row[^1];
                // The join tick carries the entry, not a sample, so it is never a replaced input. A member who
                // reconnects to the seat they still hold has no join tick.
                bool joined = _session.TracksMembers && next == _joinTick + 1 &&
                    !(_session.Verified.Tick == _joinTick && _session.Verified.PlayerAt(_slot) == Player);
                _authority.Queue(_session, row[..^1], joined ? -1 : _slot, _local[next % _local.Length]);
            }
            Commit();
            if (!Connected) {
                return;
            }
            Predict();
            // Reduce input lag after a stall. Wait for one more final tick before sampling again,
            // then wait for the effect of this change to reach the referee before acting on feedback.
            int verified = _session.Verified.Tick;
            if (ahead.HasValue) {
                _lastProgress = InputTick;
            }
            if (ahead < 0 && verified >= _nextFeedback) {
                CatchUp(-ahead.Value);
                _nextFeedback = checked(InputTick + 1);
            } else if (_local.Length > _session.PredictionWindow && ahead > 2 && verified >= _nextFeedback) {
                _holdUntil = checked(verified + 1);
                _nextFeedback = checked(InputTick + 1);
            }
        } catch (Exception ex) when (ex is EndOfStreamException or SocketException) {
            Disconnect();
            Commit();
            throw;
        } catch {
            Disconnect();
            throw;
        } finally {
            _link?.Acknowledge();
        }
    }

    private void Commit() {
        try {
            if (!_authority.Commit(_session)) {
                return;
            }
        } catch (InvalidDataException) when (_authority.Mismatch != 0 && !_rebased && Connected) {
            // Even replay from our verified checkpoint failed. Ask the referee for a clean base once.
            // A second persistent divergence is a broken game or build and must stop play.
            LastMismatch = _authority.Report;
            _recovering = true;
            Disconnect();
            Connect(_host, _port);
            return;
        }
        LastMismatch = _authority.Report;
        Repairs++;
        Resynchronized?.Invoke(_session.Verified.Tick);
    }

    private bool Join(Channel link) {
        if (!_welcome) {
            if (!link.Receive(Channel.WelcomeSize)) {
                return false;
            }
            var welcome = link.Message(Channel.WelcomeSize);
            if (welcome.StartsWith("DENY"u8)) {
                throw new RoomRejectedException(System.Text.Encoding.UTF8.GetString(welcome[4..].TrimEnd((byte)0)));
            }
            _protocol.ValidateHeader(welcome[..24], live: true);
            int slot = BinaryPrimitives.ReadInt32LittleEndian(welcome[24..]);
            _joinTick = BinaryPrimitives.ReadInt32LittleEndian(welcome[28..]);
            int bytes = BinaryPrimitives.ReadInt32LittleEndian(welcome[32..]);
            int member = BinaryPrimitives.ReadInt32LittleEndian(welcome[36..]);
            _joinDigest = BinaryPrimitives.ReadUInt64LittleEndian(welcome[40..]);
            bool invalidSeat = _watch ? slot != -1 || member != 0 : (uint)slot >= _protocol.Slots || member <= 0;
            if ((_recovering && bytes == 0) || invalidSeat || (_slot >= 0 && (slot != _slot || member != Player.Id)) || _joinTick < _session.Verified.Tick ||
                bytes < Channel.History || bytes > Channel.MaxImage || (bytes == 0 && _joinTick > (_watch ? _session.Predicted.Tick : InputTick))) {
                throw new InvalidDataException("Invalid room assignment.");
            }
            _slot = slot;
            Player = _watch ? default : new PlayerRef(member);
            _sent = _joinTick;
            _welcome = true;
            if (bytes != 0) {
                _joining = _session.Replica();
                if (bytes > 0) {
                    _image = new byte[bytes];
                }
            }
        }
        if (_joining != null) {
            if (_image != null) {
                int before = link.ReceivedBytes;
                if (!link.Receive(_image)) {
                    if (link.ReceivedBytes > before) {
                        ReportProgress(link, link.ReceivedBytes);
                    }
                    return false;
                }
                using var buffer = new MemoryStream(_image, writable: false);
                Snapshot.Load(buffer, _joining, _protocol);
                _image = null;
            } else {
                int length = _protocol.RowSize;
                int before = _joining.Verified.Tick;
                for (int i = 0; i < 256 && _joining.Verified.Tick < _joinTick && link.Receive(length); i++) {
                    _authority.Apply(_joining, link.Message(length));
                }
                if (_joining.Verified.Tick < _joinTick) {
                    if (_joining.Verified.Tick > before) {
                        ReportProgress(link, _joining.Verified.Tick);
                    }
                    return false;
                }
            }
            if (_joining.Verified.Tick != _joinTick || _protocol.Digest(_joining.Verified) != _joinDigest) {
                throw new InvalidDataException("Invalid state transfer.");
            }
            if (_recovering && _authority.Mismatch == _joinTick) {
                var failed = _session.CheckpointView(_joinTick);
                if (_joining.Verified.Difference(failed) is { } field) {
                    LastMismatch += $" {field}";
                }
            }
            _session.Restore(_joining, _recovering);
            if (_recovering) {
                _rebased = true;
                _recovering = false;
                Repairs++;
            }
            InputTick = Math.Max(InputTick, _joinTick);
            _lastProgress = InputTick;
            _holdUntil = _nextFeedback = 0;
            _joining.Dispose();
            _joining = null;
            Resynchronized?.Invoke(_joinTick);
        }
        Connected = true;
        return true;
    }

    /// <summary>Accept exactly one sample. Keep one-shot actions until accepted. Prediction can catch up during Pump.</summary>
    public bool Advance(TInput input) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!CanAdvance) {
            return false;
        }
        int tick = checked(InputTick + 1);
        Span<byte> buffer = stackalloc byte[TInput.Size];
        buffer.Clear();
        input.Encode(buffer);
        if (!Protocol<TInput>.Decode(buffer).Equals(input)) {
            throw new InvalidDataException("Input does not round-trip.");
        }
        _local[tick % _local.Length] = input;
        InputTick = tick;
        Predict();
        try {
            SendInputs(_link!);
        } catch {
            Disconnect();
            throw;
        }
        return true;
    }

    private void ReportProgress(Channel link, int completed) {
        if (!_watch) {
            Span<byte> receipt = stackalloc byte[sizeof(int) + TInput.Size];
            receipt.Clear();
            BinaryPrimitives.WriteInt32LittleEndian(receipt, -completed);
            link.Send(receipt);
        }
    }

    // The room finalized our recent ticks without our inputs, after a hitch or a late join.
    // Skip ahead with predicted inputs so the next sample reaches the room in time.
    private void CatchUp(int behind) {
        int target = Math.Min(checked(InputTick + behind), _session.Verified.Tick + _local.Length - 1);
        while (InputTick < target) {
            int tick = InputTick + 1;
            _local[tick % _local.Length] = _session.Repeat(_local[InputTick % _local.Length]);
            InputTick = tick;
        }
        _lastProgress = InputTick;
        Predict();
    }

    private void Predict() {
        while (_session.Predicted.Tick < InputTick && Lead < _session.PredictionWindow) {
            int tick = _session.Predicted.Tick + 1;
            _session.Guess(tick, _slot, _local[tick % _local.Length]);
            if (!_session.Advance()) {
                throw new InvalidOperationException("The client must be the only driver of its session.");
            }
        }
    }

    private void SendInputs(Channel link) {
        Span<byte> packet = stackalloc byte[sizeof(int) + TInput.Size];
        while (_sent < InputTick) {
            int tick = _sent + 1;
            BinaryPrimitives.WriteInt32LittleEndian(packet, tick);
            packet[4..].Clear();
            _local[tick % _local.Length].Encode(packet[4..]);
            if (!link.Send(packet)) {
                return;
            }
            _sent = tick;
        }
    }

    public void Dispose() {
        Disconnect();
        _disposed = true;
    }
}
