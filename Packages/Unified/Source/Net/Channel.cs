using System.Net.Sockets;

namespace Unified.Net;

// A message can span several socket reads or writes. Keep one of each in flight.
// The handshake and each direction's tick messages have fixed, known lengths.
internal sealed class Channel : IDisposable {
    internal const int HelloSize = 72;
    internal const int WelcomeSize = 48;
    // Checks lower it to exercise the journal fallback.
    internal static int MaxImage { get; set; } = 32 * 1024 * 1024;
    internal const int History = -1;
    private readonly Socket? _socket;
    private readonly Datagram? _datagram;
    private readonly byte[] _incoming;
    private readonly byte[] _outgoing;
    private int _received;
    private int _sent;
    private int _length;
    internal int ReceivedBytes => _received;
    internal long LastReceive { get; private set; } = Environment.TickCount64;

    internal Channel(Socket socket, int messageSize) : this(messageSize) {
        _socket = socket;
        _socket.Blocking = false;
        _socket.NoDelay = true;
    }

    internal Channel(Datagram datagram, int messageSize) : this(messageSize) => _datagram = datagram;

    private Channel(int messageSize) {
        _incoming = new byte[Math.Max(HelloSize, messageSize)];
        _outgoing = new byte[_incoming.Length];
    }

    internal ReadOnlySpan<byte> Message(int length) => _incoming.AsSpan(0, length);
    internal bool Drained => _sent == _length && (_datagram?.Drained ?? true);
    internal void Acknowledge() => _datagram?.Acknowledge();
    internal double RoundTripMs => _datagram?.RoundTripMs ?? -1;
    internal int RetryMs => _datagram?.RetryMs ?? -1;
    internal void Poll() {
        if (_socket != null && _socket.Poll(0, SelectMode.SelectRead) && _socket.Available == 0) {
            throw new EndOfStreamException("The other end of the room disconnected.");
        }
        _datagram?.Poll();
    }

    internal bool Receive(int length) {
        return Receive(_incoming.AsSpan(0, length));
    }

    internal bool Receive(Span<byte> buffer) {
        int length = buffer.Length;
        var error = SocketError.Success;
        int count = _datagram?.Read(buffer[_received..]) ?? _socket!.Receive(buffer[_received..], SocketFlags.None, out error);
        if (_datagram == null ? !Progress(count, error) : count == 0) {
            return false;
        }
        LastReceive = Environment.TickCount64;
        _received += count;
        if (_received < length) {
            return false;
        }
        _received = 0;
        return true;
    }

    internal int Transfer(ReadOnlySpan<byte> bytes) {
        if (!Flush()) {
            return 0;
        }
        return Write(bytes);
    }

    private int Write(ReadOnlySpan<byte> bytes) {
        if (_datagram != null) {
            return _datagram.Write(bytes);
        }
        int count = _socket!.Send(bytes, SocketFlags.None, out var error);
        return Progress(count, error) ? count : 0;
    }

    internal bool Send(ReadOnlySpan<byte> message, int? ahead = null) {
        if (!Flush()) {
            return false;
        }
        message.CopyTo(_outgoing);
        _length = message.Length;
        if (ahead.HasValue) {
            // Signed: a negative depth tells a player their inputs arrive after the room finalized the tick.
            _outgoing[_length++] = (byte)(sbyte)Math.Clamp(ahead.Value, sbyte.MinValue, sbyte.MaxValue);
        }
        _sent = 0;
        Flush();
        return true;
    }

    internal bool Flush() {
        if (_sent < _length) {
            _sent += Write(_outgoing.AsSpan(_sent, _length - _sent));
        }
        return _sent == _length;
    }

    private static bool Progress(int count, SocketError error) {
        if (error == SocketError.WouldBlock) {
            return false;
        }
        if (error != SocketError.Success) {
            throw new SocketException((int)error);
        }
        if (count == 0) {
            throw new EndOfStreamException("The other end of the room disconnected.");
        }
        return true;
    }

    public void Dispose() {
        _socket?.Dispose();
        _datagram?.Dispose();
    }
}
