using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Unified.Net;

/// <summary>One trusted player, local party or spectator. Persist the ticket privately to reclaim this member after a restart.</summary>
public sealed class LocalClient<TInput, TEvent> : IDisposable
    where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput>
    where TEvent : unmanaged, IEquatable<TEvent> {
    private readonly Session<TInput, TEvent> _session;
    private readonly Protocol<TInput> _protocol;
    private readonly Authority<TInput> _authority;
    private readonly RoomTransport _transport;
    private readonly TInput[] _local;
    private Channel? _link;
    private Socket? _connecting;
    private Task? _connect;
    private readonly int[] _slots;
    private readonly PlayerRef[] _players;
    private readonly int _capacity;
    private int PacketSize => sizeof(int) + TInput.Size * _slots.Length;

    private Span<TInput> Samples(int tick) => _local.AsSpan(tick % _capacity * _slots.Length, _slots.Length);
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
    private Session<TInput, TEvent>? _joining;

    private int _lastProgress;
    private int _holdUntil;
    private int _nextFeedback;
    internal const int BufferLimit = 16;

    /// <summary>Last accepted local input. May run ahead of prediction on a slow connection.</summary>
    public int InputTick { get; private set; }
    public bool CanAdvance => Connected && !_watch && _session.Verified.Tick >= _holdUntil &&
        InputTick - _session.Verified.Tick < _capacity && InputTick - _lastProgress < _session.PredictionWindow;
    public Guid Ticket { get; }
    public bool Connected { get; private set; }
    public bool Spectating => _watch;
    public PlayerRef Player => _players[0];
    /// <summary>Members sharing this connection in controller order. Empty until assigned or while watching.</summary>
    public ReadOnlySpan<PlayerRef> LocalPlayers => Player == default ? [] : _players;
    public int Lead => _session.Predicted.Tick - _session.Verified.Tick;
    public string? LastMismatch { get; private set; }
    public int Repairs { get; private set; }
    public event Action<int>? Resynchronized;

    public LocalClient(
        Session<TInput, TEvent> session,
        Protocol<TInput> protocol,
        Guid ticket = default,
        RoomTransport transport = RoomTransport.Tcp,
        int inputBuffer = 0,
        int localPlayers = 1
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
        if (localPlayers < 1 || localPlayers > protocol.Slots) {
            throw new ArgumentOutOfRangeException(nameof(localPlayers));
        }
        _capacity = session.PredictionWindow + inputBuffer;
        _players = new PlayerRef[localPlayers];
        _slots = new int[localPlayers];
        _local = new TInput[_capacity * localPlayers];
    }

    public void Connect(int port) => Connect(IPAddress.Loopback.ToString(), port);
    public void Connect(string host, int port) => Open(host, port, false);
    public void Watch(string host, int port) => Open(host, port, true);

    private void Open(string host, int port, bool watch) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_link != null || _connecting != null || (Player != default && watch) || (_watch && !watch)) {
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
            ? new Channel(_connecting!, _protocol.RowSize)
            : new Channel(DatagramSocket.Connect(_connecting!), _protocol.RowSize);
        _connecting = null;
        _connect = null;
        _link = channel;
        Span<byte> hello = stackalloc byte[Channel.HelloSize];
        _protocol.Header(hello, live: true);
        Ticket.TryWriteBytes(hello[24..40]);
        BinaryPrimitives.WriteInt32LittleEndian(hello[40..], _session.Verified.Tick);
        BinaryPrimitives.WriteInt32LittleEndian(hello[44..], _session.PredictionWindow);
        BinaryPrimitives.WriteUInt64LittleEndian(hello[48..], _protocol.Digest(_session.Verified));
        BinaryPrimitives.WriteInt32LittleEndian(hello[56..], _watch ? _session.Predicted.Tick : InputTick);
        BinaryPrimitives.WriteInt32LittleEndian(hello[60..], _watch ? 1 : _recovering ? 2 : Player != default ? 3 : 0);
        BinaryPrimitives.WriteInt64LittleEndian(hello[64..], _attempt);
        BinaryPrimitives.WriteInt32LittleEndian(hello[72..], _watch ? 0 : _slots.Length);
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
            int ahead = -1;
            int available = Math.Min(_sent, _session.Predicted.Tick);
            while (_session.Verified.Tick + _authority.Pending < available && link.Receive(length)) {
                int next = _session.Verified.Tick + _authority.Pending + 1;
                var row = link.Message(length);
                ahead = row[^1];
                _authority.Queue(_session, row[..^1], _slots, _players, Samples(next));
            }
            Commit();
            if (!Connected) {
                return;
            }
            Predict();
            // Reduce input lag after a stall. Wait for one more final tick before sampling again,
            // then wait for the effect of this change to reach the referee before acting on feedback.
            int verified = _session.Verified.Tick;
            if (ahead >= 0) {
                _lastProgress = InputTick;
            }
            if (_capacity > _session.PredictionWindow && ahead > 2 && verified >= _nextFeedback) {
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
            int count = BinaryPrimitives.ReadInt32LittleEndian(welcome[24..]);
            _joinTick = BinaryPrimitives.ReadInt32LittleEndian(welcome[28..]);
            int bytes = BinaryPrimitives.ReadInt32LittleEndian(welcome[32..]);
            _joinDigest = BinaryPrimitives.ReadUInt64LittleEndian(welcome[40..]);
            if ((_recovering && bytes == 0) || count != (_watch ? 0 : _slots.Length) || _joinTick < _session.Verified.Tick ||
                bytes is < Channel.History or > Channel.MaxImage || (bytes == 0 && _joinTick > (_watch ? _session.Predicted.Tick : InputTick))) {
                throw new InvalidDataException("Invalid room assignment.");
            }
            int index = 0;
            bool returning = Player != default;
            Span<int> slots = stackalloc int[count];
            Span<PlayerRef> players = stackalloc PlayerRef[count];
            for (int slot = 0; slot < _protocol.Slots; slot++) {
                int id = BinaryPrimitives.ReadInt32LittleEndian(welcome[(48 + slot * 4)..]);
                if (id == 0) {
                    continue;
                }
                if (id < 0 || index >= count || players[..index].Contains(new PlayerRef(id)) ||
                    (returning && (slot != _slots[index] || id != _players[index].Id))) {
                    throw new InvalidDataException("Invalid party assignment.");
                }
                slots[index] = slot;
                players[index++] = new PlayerRef(id);
            }
            if (index != count) {
                throw new InvalidDataException("Incomplete party assignment.");
            }
            slots.CopyTo(_slots);
            players.CopyTo(_players);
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
    public bool Advance(TInput input) => AdvanceParty(new ReadOnlySpan<TInput>(in input));

    /// <summary>Accept every controller for one tick together, in LocalPlayers order.</summary>
    public bool AdvanceParty(ReadOnlySpan<TInput> inputs) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!CanAdvance) {
            return false;
        }
        int tick = checked(InputTick + 1);
        Span<byte> buffer = stackalloc byte[TInput.Size];
        if (inputs.Length != _players.Length) {
            throw new ArgumentException("Supply exactly one sample per local player.", nameof(inputs));
        }
        foreach (var input in inputs) {
            buffer.Clear();
            input.Encode(buffer);
            if (!Protocol<TInput>.Decode(buffer).Equals(input)) {
                throw new InvalidDataException("Input does not round-trip.");
            }
        }
        inputs.CopyTo(Samples(tick));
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
            Span<byte> receipt = stackalloc byte[PacketSize];
            receipt.Clear();
            BinaryPrimitives.WriteInt32LittleEndian(receipt, -completed);
            link.Send(receipt);
        }
    }

    private void Predict() {
        while (_session.Predicted.Tick < InputTick && Lead < _session.PredictionWindow) {
            int tick = _session.Predicted.Tick + 1;
            var samples = Samples(tick);
            for (int i = 0; i < _slots.Length; i++) {
                Authority<TInput>.Submit(_session, tick, _slots[i], _players[i], samples[i]);
            }
            if (!_session.Run(true, confirmedThrough: _session.Verified.Tick)) {
                throw new InvalidOperationException("The client must be the only driver of its session.");
            }
        }
    }

    private void SendInputs(Channel link) {
        Span<byte> packet = stackalloc byte[PacketSize];
        while (_sent < InputTick) {
            int tick = _sent + 1;
            BinaryPrimitives.WriteInt32LittleEndian(packet, tick);
            packet[4..].Clear();
            var samples = Samples(tick);
            for (int i = 0; i < samples.Length; i++) {
                samples[i].Encode(packet.Slice(4 + i * TInput.Size, TInput.Size));
            }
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
