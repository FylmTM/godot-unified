using System.Buffers.Binary;

namespace Unified.Net;

/// <summary>Subscribe Append to Session.Finalized before tick one. Unsubscribe and dispose to finish. Leaves the stream open.</summary>
public sealed class Recording<TInput> : IDisposable where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> {
    private readonly Protocol<TInput> _protocol;
    private readonly Stream _stream;
    private readonly byte[] _row;
    private int _ticks;
    private bool _finished;
    internal Action? Detach { get; set; }

    public Recording(Stream stream, Protocol<TInput> protocol) {
        _protocol = protocol;
        _stream = stream;
        _row = new byte[protocol.RowSize];
        Span<byte> header = stackalloc byte[Protocol<TInput>.HeaderSize];
        protocol.Header(header);
        stream.Write(header);
    }

    public void Append(ReadOnlyFrame frame, ReadOnlySpan<TInput> inputs) {
        ObjectDisposedException.ThrowIf(_finished, this);
        if (frame.Tick != _ticks + 1) {
            throw new InvalidOperationException("Record each verified tick once, starting at tick one.");
        }
        _protocol.EncodeRow(_row, frame, inputs);
        WriteRow(_row);
    }

    internal void WriteRow(ReadOnlySpan<byte> row) {
        _stream.Write(row);
        _ticks++;
    }

    public void Dispose() {
        if (_finished) {
            return;
        }
        _finished = true;
        Detach?.Invoke();
        Detach = null;
        Span<byte> end = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(end, ~_ticks);
        _stream.Write(end);
        _stream.Flush();
    }
}

/// <summary>Play one final input batch at a time into a fresh session. The caller owns the stream.</summary>
public sealed class Playback<TInput> where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> {
    private readonly Stream _stream;
    private readonly Authority<TInput> _authority;
    private readonly byte[] _row;
    private int _ticks;
    private bool _ended;

    public Playback(Stream stream, Protocol<TInput> protocol) {
        _stream = stream;
        _authority = new(protocol);
        _row = new byte[protocol.RowSize];
        Span<byte> header = stackalloc byte[Protocol<TInput>.HeaderSize];
        stream.ReadExactly(header);
        protocol.ValidateHeader(header);
    }

    public bool Step<TEvent>(Session<TInput, TEvent> session) where TEvent : unmanaged, IEquatable<TEvent> {
        if (_ended) {
            return false;
        }
        if (session.Verified.Tick != _ticks || session.Predicted.Tick != _ticks) {
            throw new InvalidOperationException("Playback requires a fresh session driven only by this recording.");
        }
        _stream.ReadExactly(_row.AsSpan(0, 4));
        int tick = BinaryPrimitives.ReadInt32LittleEndian(_row);
        if (tick == ~_ticks) {
            if (_stream.ReadByte() != -1) {
                throw new InvalidDataException("Trailing data after the end of the recording.");
            }
            _ended = true;
            return false;
        }
        _stream.ReadExactly(_row.AsSpan(4));
        _authority.Apply(session, _row);
        _ticks++;
        return true;
    }
}
