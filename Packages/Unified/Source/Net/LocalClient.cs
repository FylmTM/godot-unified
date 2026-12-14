using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Unified.Net;

/// <summary>One local player. Retain the client and its session across a disconnect to resume the same member.</summary>
public sealed class LocalClient<TInput, TEvent> : IDisposable
    where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput>
    where TEvent : unmanaged, IEquatable<TEvent> {
    private readonly Guid _ticket = Guid.NewGuid();
    private readonly Session<TInput, TEvent> _session;
    private readonly Protocol<TInput> _protocol;
    private readonly Authority<TInput> _authority;
    private readonly TInput[] _local;
    private Channel? _link;
    private int _slot = -1;
    private int _sent;
    private bool _disposed;

    public bool Connected { get; private set; }
    public PlayerRef Player => _slot < 0 ? default : _session.Verified.PlayerAt(_slot);

    public LocalClient(Session<TInput, TEvent> session, Protocol<TInput> protocol) {
        protocol.ValidateRoom(session);
        _session = session;
        _protocol = protocol;
        _authority = new(protocol);
        _local = new TInput[session.PredictionWindow];
    }

    /// <summary>Open a loopback connection. Pump completes the handshake. Connect again after Disconnect to resume.</summary>
    public void Connect(int port) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_link != null) {
            throw new InvalidOperationException("Already connected or waiting for assignment.");
        }
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try {
            socket.Connect(IPAddress.Loopback, port);
            var channel = new Channel(socket, _protocol.RowSize);
            Span<byte> hello = stackalloc byte[Channel.HelloSize];
            _protocol.Header(hello);
            _ticket.TryWriteBytes(hello[24..40]);
            BinaryPrimitives.WriteInt32LittleEndian(hello[40..], _session.Verified.Tick);
            BinaryPrimitives.WriteInt32LittleEndian(hello[44..], _local.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(hello[48..], _protocol.Digest(_session.Verified));
            channel.Send(hello);
            _link = channel;
        } catch {
            socket.Dispose();
            throw;
        }
    }

    public void Disconnect() {
        _link?.Dispose();
        _link = null;
        Connected = false;
    }

    /// <summary>Apply final ticks and flush pending input. A refused or lost connection closes and throws.</summary>
    public void Pump() {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var link = _link ?? throw new InvalidOperationException("Connect before polling.");
        try {
            if (!link.Flush()) {
                return;
            }
            if (!Connected) {
                if (!link.Receive(Channel.WelcomeSize)) {
                    return;
                }
                var welcome = link.Message(Channel.WelcomeSize);
                _protocol.ValidateHeader(welcome[..24]);
                int slot = BinaryPrimitives.ReadInt32LittleEndian(welcome[24..]);
                int tick = BinaryPrimitives.ReadInt32LittleEndian(welcome[28..]);
                if ((uint)slot >= _protocol.Slots || (_slot >= 0 && slot != _slot) ||
                    tick < _session.Verified.Tick || tick > _session.Predicted.Tick) {
                    throw new InvalidDataException("Invalid room assignment.");
                }
                _slot = slot;
                _sent = tick;
                Connected = true;
            }
            SendInputs(link);
            int length = _protocol.RowSize;
            while (link.Receive(length)) {
                int next = _session.Verified.Tick + 1;
                if (next > _sent) {
                    throw new InvalidDataException("Server advanced without local controls.");
                }
                _authority.Apply(_session, link.Message(length), _slot, _local[next % _local.Length]);
            }
        } catch {
            Disconnect();
            throw;
        }
    }

    /// <summary>Predict one tick. False means waiting for a seat or a full prediction window. Retain one-shot actions until accepted.</summary>
    public bool Advance(TInput input) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int tick = checked(_session.Predicted.Tick + 1);
        if (!Connected || tick - _session.Verified.Tick > _local.Length) {
            return false;
        }
        Span<byte> buffer = stackalloc byte[TInput.Size];
        buffer.Clear();
        input.Encode(buffer);
        if (!Protocol<TInput>.Decode(buffer).Equals(input)) {
            throw new InvalidDataException("Input does not round-trip.");
        }
        _local[tick % _local.Length] = input;
        Authority<TInput>.Submit(_session, tick, _slot, Player, input);
        if (!_session.Advance()) {
            throw new InvalidOperationException("The client must be the only driver of its session.");
        }
        try {
            SendInputs(_link!);
        } catch {
            Disconnect();
            throw;
        }
        return true;
    }

    private void SendInputs(Channel link) {
        Span<byte> packet = stackalloc byte[sizeof(int) + TInput.Size];
        while (_sent < _session.Predicted.Tick) {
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
