using System.Diagnostics;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Unified.Net;

// A bounded ordered channel. Acknowledgements name the first unread packet and a bit for each
// following packet already buffered. Lost acknowledgements cost a retransmission, never a second input.
internal sealed class Datagram(DatagramSocket owner, Guid id, SocketAddress? destination) : IDisposable {
    internal const int Header = 32;
    internal const int MaxPacket = 1200;
    internal const uint Magic = 0x32474455;
    private const int Window = 32;
    // Retry after the smoothed round trip plus four deviations. Start near a fast local link and double the
    // wait on every timeout, so a slow link soon gets a packet acknowledged before its retry and can be measured.
    private const int FirstRetryMs = 64;
    private const int MinRetryMs = 30;
    private const int MaxRetryMs = 1000;
    private const int HeartbeatMs = 1000;
    private const int TimeoutMs = 15000;

    private readonly byte[] _incoming = new byte[MaxPacket * Window];
    private readonly byte[] _outgoing = new byte[MaxPacket * Window];
    private readonly int[] _sizes = new int[Window];
    private readonly int[] _outSizes = new int[Window];
    private readonly long[] _sentAt = new long[Window];
    private readonly bool[] _resent = new bool[Window];
    private double _roundTrip = -1;
    private double _deviation;
    private int _retryMs = FirstRetryMs;
    private int _first = 1;
    private int _next = 1;
    private int _read = 1;
    private int _offset;
    private uint _seen;
    private bool _ack;
    private int _end;
    private bool _disposed;
    // Milliseconds from a high-resolution clock, so round trips are not measured in 15.6 ms steps on Windows.
    private static long Now => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    private long _lastReceive = Now;
    private long _lastSend;

    internal bool Drained => _first == _next;
    internal double RoundTripMs => _roundTrip;
    internal int RetryMs => _retryMs;
    internal bool Matches(SocketAddress? address) => Equals(destination, address);

    internal void Poll() {
        if (destination == null) {
            owner.Receive();
        }
        long now = Now;
        if (now - _lastReceive > TimeoutMs || _end != 0 && _read >= _end) {
            throw new EndOfStreamException("Datagram peer disconnected.");
        }
        int retry = _retryMs;
        bool expired = false;
        for (int seq = _first; seq < _next; seq++) {
            int index = seq % Window;
            if (_outSizes[index] > 0 && now - _sentAt[index] >= retry) {
                _resent[index] = true;
                SendPacket(seq, now);
                expired = true;
            }
        }
        if (expired) {
            _retryMs = Math.Min(_retryMs * 2, MaxRetryMs);
        }
        if (now - _lastSend > HeartbeatMs) {
            _ack = true;
        }
    }

    internal void Acknowledge() {
        if (_ack) {
            Span<byte> ack = stackalloc byte[Header];
            Transmit(ack, 0, Now);
        }
    }

    private void Transmit(Span<byte> packet, int sequence, long now) {
        BinaryPrimitives.WriteUInt32LittleEndian(packet, Magic);
        id.TryWriteBytes(packet[4..20]);
        BinaryPrimitives.WriteInt32LittleEndian(packet[20..], sequence);
        BinaryPrimitives.WriteInt32LittleEndian(packet[24..], _read);
        BinaryPrimitives.WriteUInt32LittleEndian(packet[28..], sequence < 0 ? (uint)_next : _seen);
        owner.Send(packet, destination);
        _lastSend = now;
        _ack = false;
    }

    private void SendPacket(int sequence, long now) {
        int index = sequence % Window;
        var packet = _outgoing.AsSpan(index * MaxPacket, _outSizes[index]);
        Transmit(packet, sequence, now);
        _sentAt[index] = now;
    }

    private void Measure(double sample) {
        if (_roundTrip < 0) {
            _roundTrip = sample;
            _deviation = sample / 2;
        } else {
            _deviation += (Math.Abs(sample - _roundTrip) - _deviation) * 0.25;
            _roundTrip += (sample - _roundTrip) * 0.125;
        }
        _retryMs = (int)Math.Clamp(_roundTrip + Math.Max(4 * _deviation, 10), MinRetryMs, MaxRetryMs);
    }

    internal int Write(ReadOnlySpan<byte> source) {
        int sent = 0;
        while (sent < source.Length && _next - _first < Window) {
            int index = _next % Window;
            int count = Math.Min(source.Length - sent, MaxPacket - Header);
            source.Slice(sent, count).CopyTo(_outgoing.AsSpan(index * MaxPacket + Header));
            _outSizes[index] = Header + count;
            _resent[index] = false;
            SendPacket(_next, Now);
            _next = checked(_next + 1);
            sent += count;
        }
        return sent;
    }

    internal void Accept(ReadOnlySpan<byte> packet) {
        int sequence = BinaryPrimitives.ReadInt32LittleEndian(packet[20..]);
        int first = BinaryPrimitives.ReadInt32LittleEndian(packet[24..]);
        uint seen = BinaryPrimitives.ReadUInt32LittleEndian(packet[28..]);
        if (first < 1 || first > _next || (sequence > 0) != (packet.Length > Header)) {
            return;
        }
        _lastReceive = Now;
        if (sequence == -1) {
            _end = (int)seen;
            return;
        }
        if (first >= _first) {
            // Time only packets sent once. An acknowledged retry cannot tell which copy arrived.
            long newest = -1;
            for (int seq = _first; seq < first; seq++) {
                int at = seq % Window;
                if (_outSizes[at] > 0 && !_resent[at]) {
                    newest = Math.Max(newest, _sentAt[at]);
                }
                _outSizes[at] = 0;
            }
            _first = first;
            for (int seq = first; seq < _next; seq++) {
                int at = seq % Window;
                if ((seen & (1u << (seq - first))) != 0) {
                    if (_outSizes[at] > 0 && !_resent[at]) {
                        newest = Math.Max(newest, _sentAt[at]);
                    }
                    _outSizes[at] = 0;
                }
            }
            if (newest >= 0) {
                Measure(_lastReceive - newest);
            }
        }
        if (sequence <= 0) {
            return;
        }
        _ack = true;
        int distance = sequence - _read;
        if ((uint)distance >= Window || (_seen & (1u << distance)) != 0) {
            return;
        }
        int index = sequence % Window;
        packet[Header..].CopyTo(_incoming.AsSpan(index * MaxPacket));
        _sizes[index] = packet.Length - Header;
        _seen |= 1u << distance;
    }

    internal int Read(Span<byte> target) {
        int written = 0;
        while ((_seen & 1) != 0 && written < target.Length) {
            int index = _read % Window;
            int count = Math.Min(_sizes[index] - _offset, target.Length - written);
            _incoming.AsSpan(index * MaxPacket + _offset, count).CopyTo(target[written..]);
            written += count;
            _offset += count;
            if (_offset == _sizes[index]) {
                _offset = 0;
                _seen >>= 1;
                _read++;
                _ack = true;
            }
        }
        return written;
    }

    public void Dispose() {
        if (_disposed) {
            return;
        }
        _disposed = true;
        Span<byte> goodbye = stackalloc byte[Header];
        try {
            Transmit(goodbye, -1, Now);
        } catch (SocketException) {
            // The peer can already be gone.
        } finally {
            owner.Close(id);
        }
    }
}
