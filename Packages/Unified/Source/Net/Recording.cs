using System.Buffers.Binary;

namespace Unified.Net;

/// <summary>Subscribe Append to Session.Finalized before tick one. Unsubscribe and dispose to finish. Leaves the stream open.</summary>
public sealed class Recording<TInput> : IDisposable where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> {
    private readonly Protocol<TInput> _protocol;
    private readonly Stream _stream;
    private readonly byte[] _row;
    private readonly long _start;
    private int _ticks;
    private bool _finished;
    internal Action? Detach { get; set; }

    public Recording(Stream stream, Protocol<TInput> protocol) {
        _protocol = protocol;
        _stream = stream;
        _start = stream.CanSeek ? stream.Position : -1;
        _row = new byte[protocol.RowSize];
        Span<byte> header = stackalloc byte[Protocol<TInput>.HeaderSize];
        protocol.Header(header);
        stream.Write(header);
    }

    /// <summary>Subscribe before the first tick. Dispose to stop recording and detach from this session.</summary>
    public static Recording<TInput> Start<TEvent>(
        Session<TInput, TEvent> session,
        Stream output,
        Protocol<TInput> protocol
    ) where TEvent : unmanaged, IEquatable<TEvent> {
        if (!session.IsFresh || protocol.Slots != session.SlotCount) {
            throw new ArgumentException("Record a fresh session with matching input slots.");
        }
        var record = new Recording<TInput>(output, protocol);
        session.Finalized += record.Append;
        record.Detach = () => session.Finalized -= record.Append;
        return record;
    }

    /// <summary>Save a playable copy through the last verified tick and keep recording. Call between ticks.</summary>
    public void CopyTo(Stream destination) {
        ObjectDisposedException.ThrowIf(_finished, this);
        ArgumentNullException.ThrowIfNull(destination);
        if (destination == _stream) {
            throw new ArgumentException("Use a separate destination stream.", nameof(destination));
        }
        if (_start < 0 || !_stream.CanRead) {
            throw new NotSupportedException("Copying a live recording requires a readable, seekable stream.");
        }
        long position = _stream.Position;
        if (position != _stream.Length || position - _start != Protocol<TInput>.HeaderSize + (long)_ticks * _row.Length) {
            throw new InvalidOperationException("The recording must end at the current stream position.");
        }
        try {
            _stream.Position = _start;
            _stream.CopyTo(destination);
            Finish(destination);
        } finally {
            _stream.Position = position;
        }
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
        Finish(_stream);
    }

    private void Finish(Stream output) {
        Span<byte> end = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(end, ~_ticks);
        output.Write(end);
        output.Flush();
    }
}

/// <summary>Play one final input batch at a time into a fresh session. The caller owns the stream.</summary>
public sealed class Playback<TInput> where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> {
    private readonly Stream _stream;
    private readonly Protocol<TInput> _protocol;
    private readonly long _start;
    private readonly Authority<TInput> _authority;
    private readonly byte[] _row;
    private int _ticks;
    private bool _ended;

    public Playback(Stream stream, Protocol<TInput> protocol) {
        _stream = stream;
        _start = stream.CanSeek ? stream.Position : -1;
        _protocol = protocol;
        _authority = new(protocol);
        _row = new byte[protocol.RowSize];
        Span<byte> header = stackalloc byte[Protocol<TInput>.HeaderSize];
        stream.ReadExactly(header);
        protocol.ValidateHeader(header);
    }

    /// <summary>Rebuild through the requested tick in isolation. Skips historical callbacks. Cost is linear in the target tick.</summary>
    public void Seek<TEvent>(Session<TInput, TEvent> session, int tick) where TEvent : unmanaged, IEquatable<TEvent> {
        ArgumentOutOfRangeException.ThrowIfNegative(tick);
        if (_start < 0) {
            throw new NotSupportedException("Playback requires a seekable recording to change position.");
        }
        if (session.Verified.Tick != _ticks || session.Predicted.Tick != _ticks) {
            throw new InvalidOperationException("Seek only in the session driven by this recording.");
        }
        long previous = _stream.Position;
        try {
            _stream.Position = _start;
            using var scratch = session.Replica();
            scratch.VerifyRollback = session.VerifyRollback;
            var replay = new Playback<TInput>(_stream, _protocol);
            while (scratch.Verified.Tick < tick) {
                if (!replay.Step(scratch)) {
                    throw new ArgumentOutOfRangeException(nameof(tick), "Tick is beyond the recording.");
                }
            }
            session.Restore(scratch);
            _ticks = tick;
            _ended = false;
        } catch {
            _stream.Position = previous;
            throw;
        }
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
