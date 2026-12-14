using System.Net.Sockets;

namespace Unified.Net;

// A message can span several socket reads or writes. Keep one of each in flight.
// The handshake and each direction's tick messages have fixed, known lengths.
internal sealed class Channel : IDisposable {
    internal const int HelloSize = 56;
    internal const int WelcomeSize = 32;
    private readonly Socket _socket;
    private readonly byte[] _incoming;
    private readonly byte[] _outgoing;
    private int _received;
    private int _sent;
    private int _length;

    internal Channel(Socket socket, int rowSize) {
        _socket = socket;
        _socket.Blocking = false;
        _socket.NoDelay = true;
        _incoming = new byte[Math.Max(HelloSize, rowSize)];
        _outgoing = new byte[_incoming.Length];
    }

    internal ReadOnlySpan<byte> Message(int length) => _incoming.AsSpan(0, length);

    internal bool Receive(int length) {
        int count = _socket.Receive(_incoming.AsSpan(_received, length - _received), SocketFlags.None, out var error);
        if (!Progress(count, error)) {
            return false;
        }
        _received += count;
        if (_received < length) {
            return false;
        }
        _received = 0;
        return true;
    }

    internal bool Send(ReadOnlySpan<byte> message) {
        if (!Flush()) {
            return false;
        }
        message.CopyTo(_outgoing);
        _length = message.Length;
        _sent = 0;
        Flush();
        return true;
    }

    internal bool Flush() {
        if (_sent < _length) {
            int count = _socket.Send(_outgoing.AsSpan(_sent, _length - _sent), SocketFlags.None, out var error);
            if (!Progress(count, error)) {
                return false;
            }
            _sent += count;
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

    public void Dispose() => _socket.Dispose();
}
