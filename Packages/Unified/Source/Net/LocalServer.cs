using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Unified.Net;

/// <summary>A loopback referee. Drive Pump regularly and call Step once per game tick. The caller owns the session.</summary>
public sealed class LocalServer<TInput, TEvent> : IDisposable
    where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput>
    where TEvent : unmanaged, IEquatable<TEvent> {
    private sealed class Seat(int window) {
        internal readonly TInput[] Inputs = new TInput[window];
        internal Guid Ticket;
        internal Channel? Link;
        internal int Received;
        internal int Sent;
    }

    private const int PendingLimit = 8;
    private const int HandshakeTimeoutMs = 5000;
    private readonly List<(Channel Link, long Started)> _waiting = [];
    private readonly TcpListener _listener;
    private readonly Seat[] _seats;
    private readonly Session<TInput, TEvent> _session;
    private readonly Protocol<TInput> _protocol;
    private readonly byte[][] _rows;
    private readonly ulong _initial;
    private bool _disposed;

    public int Port { get; }
    public int Connected { get; private set; }
    public int Rejected { get; private set; }
    public int Tick => _session.Verified.Tick;

    public LocalServer(Session<TInput, TEvent> session, Protocol<TInput> protocol, int port = 0) {
        protocol.ValidateRoom(session);
        _protocol = protocol;
        _session = session;
        _initial = protocol.Digest(session.Verified);
        _seats = new Seat[protocol.Slots];
        for (int i = 0; i < _seats.Length; i++) {
            _seats[i] = new Seat(session.PredictionWindow);
        }
        _rows = new byte[session.PredictionWindow + 1][];
        for (int i = 0; i < _rows.Length; i++) {
            _rows[i] = new byte[protocol.RowSize];
        }
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start(PendingLimit);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        session.Finalized += Remember;
    }

    private void Remember(ReadOnlyFrame frame, ReadOnlySpan<TInput> inputs) =>
        _protocol.EncodeRow(_rows[frame.Tick % _rows.Length], frame, inputs);

    /// <summary>One step consumes exactly one input from every assigned connection. Missing members pause the room.</summary>
    public bool Step() {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int tick = checked(Tick + 1);
        foreach (var seat in _seats) {
            if (seat.Link == null || seat.Received < tick || tick - seat.Sent > _session.PredictionWindow) {
                return false;
            }
        }
        for (int slot = 0; slot < _seats.Length; slot++) {
            var inputs = _seats[slot].Inputs;
            Authority<TInput>.Submit(_session, tick, slot, _session.Verified.PlayerAt(slot), inputs[tick % inputs.Length]);
        }
        if (!_session.Advance() || Tick != tick) {
            throw new InvalidOperationException("The server must be the only driver of its session.");
        }
        return true;
    }

    /// <summary>Nonblocking. A partial packet or a disconnected client cannot stall the host thread.</summary>
    public void Pump() {
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (var seat in _seats) {
            if (seat.Link is not { } link) {
                continue;
            }
            try {
                link.Flush();
                while (seat.Sent < Tick && link.Send(_rows[(seat.Sent + 1) % _rows.Length])) {
                    seat.Sent++;
                }
                int length = sizeof(int) + TInput.Size;
                while (link.Receive(length)) {
                    var packet = link.Message(length);
                    int tick = BinaryPrimitives.ReadInt32LittleEndian(packet);
                    if (tick != seat.Received + 1 || tick - Tick > seat.Inputs.Length || tick <= Tick) {
                        throw new InvalidDataException("Input outside the negotiated window.");
                    }
                    seat.Inputs[tick % seat.Inputs.Length] = Protocol<TInput>.Decode(packet[4..]);
                    seat.Received = tick;
                }
            } catch (Exception ex) when (ex is SocketException or EndOfStreamException or InvalidDataException) {
                if (ex is InvalidDataException) {
                    Rejected++;
                }
                link.Dispose();
                seat.Link = null;
                Connected--;
            }
        }

        long now = Environment.TickCount64;
        while (_waiting.Count < PendingLimit && _listener.Pending()) {
            var socket = _listener.AcceptSocket();
            _waiting.Add((new Channel(socket, _protocol.RowSize), now));
        }
        for (int i = 0; i < _waiting.Count;) {
            var (link, started) = _waiting[i];
            try {
                if (now - started > HandshakeTimeoutMs) {
                    throw new InvalidDataException("Expired handshake.");
                }
                if (!link.Receive(Channel.HelloSize)) {
                    i++;
                    continue;
                }
                Join(link);
            } catch (Exception ex) when (ex is SocketException or EndOfStreamException or InvalidDataException) {
                Rejected++;
                link.Dispose();
            }
            _waiting.RemoveAt(i);
        }
    }

    private void Join(Channel link) {
        var hello = link.Message(Channel.HelloSize);
        _protocol.ValidateHeader(hello[..24]);
        var ticket = new Guid(hello[24..40]);
        int tick = BinaryPrimitives.ReadInt32LittleEndian(hello[40..]);
        int window = BinaryPrimitives.ReadInt32LittleEndian(hello[44..]);
        ulong digest = BinaryPrimitives.ReadUInt64LittleEndian(hello[48..]);
        if (ticket == Guid.Empty || window != _session.PredictionWindow || tick < 0 || tick > Tick || Tick - tick > window) {
            throw new InvalidDataException("Incompatible history.");
        }
        ulong expected = tick == 0 ? _initial : BinaryPrimitives.ReadUInt64LittleEndian(_rows[tick % _rows.Length].AsSpan(^8));
        if (expected != digest) {
            throw new InvalidDataException("Different initial or resumed state.");
        }
        int slot = Array.FindIndex(_seats, seat => seat.Ticket == ticket);
        if (slot < 0 && tick == 0 && Tick == 0) {
            slot = Array.FindIndex(_seats, static seat => seat.Ticket == Guid.Empty);
        }
        if (slot < 0 || _seats[slot].Link != null) {
            throw new InvalidDataException("No seat available.");
        }
        Span<byte> welcome = stackalloc byte[Channel.WelcomeSize];
        _protocol.Header(welcome);
        BinaryPrimitives.WriteInt32LittleEndian(welcome[24..], slot);
        BinaryPrimitives.WriteInt32LittleEndian(welcome[28..], Tick);
        link.Send(welcome);

        var assigned = _seats[slot];
        assigned.Link = link;
        assigned.Ticket = ticket;
        assigned.Sent = tick;
        // The last accepted bundle is authoritative. Both ends discard and resend any partial tail.
        assigned.Received = Tick;
        Connected++;
    }

    public void Dispose() {
        if (_disposed) {
            return;
        }
        _disposed = true;
        _session.Finalized -= Remember;
        _listener.Stop();
        foreach (var seat in _seats) {
            seat.Link?.Dispose();
        }
        foreach (var (link, _) in _waiting) {
            link.Dispose();
        }
    }
}
