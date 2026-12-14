using System.Buffers.Binary;

namespace Unified.Net;

/// <summary>A fixed-width, canonical input. Reject unknown actions and invalid ranges in Decode.</summary>
public interface IGameInput<T> where T : unmanaged, IEquatable<T>, IGameInput<T> {
    static abstract int Size { get; }
    void Encode(Span<byte> destination);
    static abstract T Decode(ReadOnlySpan<byte> source);
}

/// <summary>Use the same rules fingerprint, tick rate and state digest for recording, playback, server and peers.</summary>
public sealed class Protocol<TInput> where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> {
    internal const int HeaderSize = 24;
    private const int RecordingVersion = 1;
    private const int RoomVersion = 3;

    public ulong Rules { get; }
    public int TickRate { get; }
    public int Slots { get; }
    public Func<ReadOnlyFrame, ulong> Digest { get; }
    internal int RowSize => sizeof(int) + Slots * (sizeof(int) + TInput.Size) + sizeof(ulong);

    public Protocol(ulong rules, int tickRate, int slots, Func<ReadOnlyFrame, ulong> digest) {
        ArgumentNullException.ThrowIfNull(digest);
        if (slots is < 1 or > 32 || tickRate is < 1 or > 1000 || TInput.Size is < 1 or > 256) {
            throw new ArgumentException("Expected 1–32 slots, 1–1000 Hz and a constant 1–256 bytes per input.");
        }
        Rules = rules;
        TickRate = tickRate;
        Slots = slots;
        Digest = digest;
    }

    internal void ValidateRoom<TEvent>(Session<TInput, TEvent> session) where TEvent : unmanaged, IEquatable<TEvent> {
        if (Slots < 2 || session.SlotCount != Slots || !session.IsFresh || session.PredictionWindow > 64) {
            throw new ArgumentException("Start with a fresh session, at least two members and a window up to 64.");
        }
        for (int i = 0; i < Slots && !session.TracksMembers; i++) {
            if (session.Verified.PlayerAt(i) == default) {
                throw new ArgumentException("Assign all players before opening a room.");
            }
        }
    }

    internal void Header(Span<byte> buffer, bool live = false) {
        "UNI2"u8.CopyTo(buffer);
        BinaryPrimitives.WriteInt32LittleEndian(buffer[4..], live ? RoomVersion : RecordingVersion);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer[8..], Rules);
        BinaryPrimitives.WriteInt32LittleEndian(buffer[16..], TickRate);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer[20..], (ushort)Slots);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer[22..], (ushort)TInput.Size);
    }

    internal void ValidateHeader(ReadOnlySpan<byte> source, bool live = false) {
        Span<byte> expected = stackalloc byte[HeaderSize];
        Header(expected, live);
        if (!expected.SequenceEqual(source)) {
            throw new InvalidDataException("Incompatible game, rules, input format, player count or tick rate.");
        }
    }

    internal static TInput Decode(ReadOnlySpan<byte> source) {
        var value = TInput.Decode(source);
        Span<byte> encoded = stackalloc byte[TInput.Size];
        encoded.Clear();
        value.Encode(encoded);
        if (!source.SequenceEqual(encoded)) {
            throw new InvalidDataException("Non-canonical input.");
        }
        return value;
    }

    internal void EncodeRow(Span<byte> row, ReadOnlyFrame frame, ReadOnlySpan<TInput> inputs) {
        if (inputs.Length != Slots || frame.SlotCount != Slots) {
            throw new ArgumentException("Unexpected roster size.");
        }
        BinaryPrimitives.WriteInt32LittleEndian(row, frame.Tick);
        row = row[4..];
        for (int i = 0; i < Slots; i++) {
            BinaryPrimitives.WriteInt32LittleEndian(row, frame.PlayerAt(i).Id);
            var buffer = row.Slice(4, TInput.Size);
            buffer.Clear();
            inputs[i].Encode(buffer);
            row = row[(4 + TInput.Size)..];
        }
        BinaryPrimitives.WriteUInt64LittleEndian(row, Digest(frame));
    }
}

// Decode and validate the whole row before submitting any part of it.
internal sealed class Authority<TInput>(Protocol<TInput> protocol)
    where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> {
    private readonly TInput[] _inputs = new TInput[protocol.Slots];
    private readonly PlayerRef[] _players = new PlayerRef[protocol.Slots];
    private VerifiedTick<TInput>? _check;
    private readonly ulong[] _expected = new ulong[64];
    internal int Pending { get; private set; }
    internal string? Report { get; private set; }
    internal int Mismatch { get; private set; }

    internal void Apply<TEvent>(
        Session<TInput, TEvent> session,
        ReadOnlySpan<byte> row
    ) where TEvent : unmanaged, IEquatable<TEvent> {
        Queue(session, row, [], [], []);
        Commit(session, true);
    }

    internal void Queue<TEvent>(
        Session<TInput, TEvent> session,
        ReadOnlySpan<byte> row,
        ReadOnlySpan<int> slots,
        ReadOnlySpan<PlayerRef> owners,
        ReadOnlySpan<TInput> local
    ) where TEvent : unmanaged, IEquatable<TEvent> {
        int tick = BinaryPrimitives.ReadInt32LittleEndian(row);
        if (tick != session.Verified.Tick + Pending + 1 || session.SlotCount != protocol.Slots || Pending == _expected.Length) {
            throw new InvalidDataException($"Unexpected input row {tick} after {session.Verified.Tick}.");
        }
        row = row[4..];
        int controller = 0;
        uint known = 0;
        for (int i = 0; i < protocol.Slots; i++) {
            int id = BinaryPrimitives.ReadInt32LittleEndian(row);
            var value = Protocol<TInput>.Decode(row.Slice(4, TInput.Size));
            if (id < 0 || (id == 0 && !value.Equals(default))) {
                throw new InvalidDataException("Invalid member or empty-slot controls.");
            }
            var player = id == 0 ? default : new PlayerRef(id);
            if ((id != 0 && _players.AsSpan(0, i).Contains(player)) ||
                (!session.TracksMembers && session.Verified.PlayerAt(i) != player)) {
                throw new InvalidDataException($"Invalid assignment for slot {i} on tick {tick}.");
            }
            if (controller < slots.Length && slots[controller] == i) {
                if (player != owners[controller] || !value.Equals(local[controller])) {
                    throw new InvalidDataException($"Changed local member or input at tick {tick}.");
                }
                known |= 1u << i;
                controller++;
            }
            _players[i] = player;
            _inputs[i] = value;
            row = row[(4 + TInput.Size)..];
        }
        _expected[tick % _expected.Length] = BinaryPrimitives.ReadUInt64LittleEndian(row);
        for (int i = 0; i < protocol.Slots; i++) {
            if ((known & (1u << i)) == 0) {
                Submit(session, tick, i, _players[i], _inputs[i]);
            }
        }
        Pending++;
    }

    internal bool Commit<TEvent>(Session<TInput, TEvent> session, bool advance = false) where TEvent : unmanaged, IEquatable<TEvent> {
        if (Pending == 0) {
            return false;
        }
        int tick = checked(session.Verified.Tick + Pending);
        Pending = 0;
        Mismatch = 0;
        bool repaired = false;
        _check ??= Verify;
        try {
            session.Run(advance, _check, tick);
        } catch (InvalidDataException error) when (!advance && Mismatch != 0) {
            Report = error.Message;
            int divergent = Mismatch;
            using var prediction = new OwnedFrame();
            session.CopyCheckpoint(divergent, prediction);
            Mismatch = 0;
            session.RepairPrediction(_check, tick);
            var expected = session.CheckpointView(divergent);
            if (expected.Difference(new ReadOnlyFrame(prediction)) is { } field) {
                Report += $" {field}";
            }
            repaired = true;
        }
        if (session.Verified.Tick != tick) {
            throw new InvalidOperationException("The transport must drive the session exclusively.");
        }
        return repaired;
    }

    internal static void Submit<TEvent>(
        Session<TInput, TEvent> session,
        int tick,
        int slot,
        PlayerRef member,
        TInput input
    ) where TEvent : unmanaged, IEquatable<TEvent> {
        if (session.TracksMembers) {
            session.Submit(tick, slot, member, input);
        } else {
            session.Submit(tick, slot, input);
        }
    }

    private void Verify(ReadOnlyFrame frame, ReadOnlySpan<TInput> inputs) {
        ulong actual = protocol.Digest(frame);
        ulong expected = _expected[frame.Tick % _expected.Length];
        if (actual != expected) {
            Mismatch = frame.Tick;
            throw new InvalidDataException($"State mismatch at tick {frame.Tick}. Expected {expected:x16}, got {actual:x16}.");
        }
    }
}
