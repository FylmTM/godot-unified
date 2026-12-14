using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Unified.Testing;

// A loopback UDP relay between one player and the room. Each packet in either direction is
// dropped or held for the configured delay plus jitter, so packets can also arrive out of order.
internal sealed class LossyLink : IDisposable {
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
    private readonly IPEndPoint _server;
    private readonly NetworkConditions _conditions;
    private readonly Random _random;
    private readonly List<(long Due, byte[] Bytes, EndPoint Destination)> _held = [];
    private readonly byte[] _packet = new byte[2048];
    private EndPoint? _player;

    internal int Port => ((IPEndPoint)_socket.LocalEndPoint!).Port;

    internal LossyLink(int serverPort, NetworkConditions conditions, int seed) {
        _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        _server = new IPEndPoint(IPAddress.Loopback, serverPort);
        _conditions = conditions;
        _random = new Random(seed);
    }

    internal void Pump() {
        long now = Stopwatch.GetTimestamp();
        while (_socket.Available > 0) {
            EndPoint source = new IPEndPoint(IPAddress.Any, 0);
            int length;
            try {
                length = _socket.ReceiveFrom(_packet, ref source);
            } catch (SocketException) {
                // Windows reports an earlier send to a closed port on the next receive.
                continue;
            }
            bool fromServer = source.Equals(_server);
            if (!fromServer) {
                _player = source;
            }
            var destination = fromServer ? _player : _server;
            if (destination == null || _random.NextDouble() < _conditions.Loss) {
                continue;
            }
            int jitter = _conditions.JitterMs == 0 ? 0 : _random.Next(-_conditions.JitterMs, _conditions.JitterMs + 1);
            long delay = Math.Max(0, _conditions.DelayMs + jitter) * Stopwatch.Frequency / 1000;
            _held.Add((now + delay, _packet[..length], destination));
        }
        for (int i = 0; i < _held.Count;) {
            var (due, bytes, destination) = _held[i];
            if (due <= now) {
                try {
                    _socket.SendTo(bytes, destination);
                } catch (SocketException) {
                    // The other end closed. The room notices through its own timeouts.
                }
                _held.RemoveAt(i);
            } else {
                i++;
            }
        }
    }

    public void Dispose() => _socket.Dispose();
}
