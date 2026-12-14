using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Unified.Net;

// A server shares one socket among its channels. Client sockets are connected to one endpoint.
internal sealed class DatagramSocket : IDisposable {
    private readonly Socket _socket;
    private readonly SocketAddress? _address;
    private readonly Dictionary<Guid, Datagram> _routes = [];
    private readonly Queue<Datagram> _pending = [];
    // A delayed duplicate hello must never reclaim a recently resumed seat.
    private readonly Queue<Guid> _closed = [];
    private readonly byte[] _buffer = new byte[Datagram.MaxPacket + 1];

    internal DatagramSocket(IPEndPoint endpoint) {
        _socket = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
        try {
            _socket.Bind(endpoint);
            _address = endpoint.Serialize();
        } catch {
            _socket.Dispose();
            throw;
        }
    }

    private DatagramSocket(Socket socket) {
        _socket = socket;
        _socket.Blocking = false;
    }

    internal static Datagram Connect(Socket socket) {
        var owner = new DatagramSocket(socket);
        Guid id = Guid.NewGuid();
        var peer = new Datagram(owner, id, null);
        owner._routes.Add(id, peer);
        return peer;
    }

    internal int Port => ((IPEndPoint)_socket.LocalEndPoint!).Port;
    internal bool TryAccept(out Datagram? channel) => _pending.TryDequeue(out channel);

    internal void Receive() {
        const int maxBatch = 512;
        for (int i = 0; i < maxBatch && _socket.Poll(0, SelectMode.SelectRead); i++) {
            int length;
            try {
                length = _address == null
                    ? _socket.Receive(_buffer)
                    : _socket.ReceiveFrom(_buffer, SocketFlags.None, _address);
            } catch (SocketException error) when (error.SocketErrorCode is SocketError.WouldBlock or SocketError.MessageSize
                or SocketError.ConnectionReset or SocketError.ConnectionRefused) {
                continue;
            }
            var packet = _buffer.AsSpan(0, length);
            if (length is < Datagram.Header or > Datagram.MaxPacket || BinaryPrimitives.ReadUInt32LittleEndian(packet) != Datagram.Magic) {
                continue;
            }
            Guid id = new(packet[4..20]);
            if (!_routes.TryGetValue(id, out var route)) {
                if (_address == null || id == default || _closed.Contains(id) || _pending.Count >= 32 || length != Datagram.Header + Channel.HelloSize ||
                    BinaryPrimitives.ReadInt32LittleEndian(packet[20..]) != 1 || !packet[Datagram.Header..].StartsWith("UNI2"u8)) {
                    continue;
                }
                var address = new SocketAddress(_address.Family, _address.Size);
                _address.Buffer.CopyTo(address.Buffer);
                route = new Datagram(this, id, address);
                _routes.Add(id, route);
                _pending.Enqueue(route);
            }
            if (route.Matches(_address)) {
                route.Accept(packet);
            }
        }
    }

    internal void Send(ReadOnlySpan<byte> packet, SocketAddress? address) {
        try {
            if (address == null) {
                _socket.Send(packet);
            } else {
                _socket.SendTo(packet, SocketFlags.None, address);
            }
        } catch (SocketException error) when (error.SocketErrorCode is SocketError.WouldBlock or SocketError.NoBufferSpaceAvailable) {
            // Retransmission also covers temporary local backpressure.
        }
    }

    internal void Close(Guid id) {
        _routes.Remove(id);
        if (_address == null) {
            Dispose();
            return;
        }
        if (_closed.Count == 128) {
            _closed.Dequeue();
        }
        _closed.Enqueue(id);
    }

    public void Dispose() => _socket.Dispose();
}
