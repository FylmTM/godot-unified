using System.Buffers.Binary;

namespace Unified.Net;

/// <summary>
/// A fixed-width, canonical input. Mark a partial struct with <see cref="GameInputAttribute"/> to generate this.
/// Write it by hand only for a custom wire format: reject unknown actions and invalid ranges in Decode.
/// </summary>
public interface IGameInput<T> where T : unmanaged, IEquatable<T>, IGameInput<T> {
    static abstract int Size { get; }
    void Encode(Span<byte> destination);
    static abstract T Decode(ReadOnlySpan<byte> source);

    /// <summary>The input assumed for a tick that has not arrived. Generated inputs clear their one-shot members.</summary>
    static virtual T Predict(T last) => last;

    /// <summary>
    /// Fold what must not be lost from an input the room played too late into the next one: generated inputs keep
    /// one-shot presses and commands, so a pick sent on a bad connection lands a few ticks late instead of never.
    /// False leaves <paramref name="next"/> unchanged when it has no room, and the room tries again a tick later.
    /// </summary>
    static virtual bool TryCarry(T late, ref T next) => true;

    /// <summary>Describes the encoded format. A change gives the protocol a different fingerprint.</summary>
    static virtual string Layout => typeof(T).FullName ?? typeof(T).Name;
}

/// <summary>Reach a nested input's static members from generated code.</summary>
public static class InputCodec {
    public static int Size<T>() where T : unmanaged, IEquatable<T>, IGameInput<T> => T.Size;
    public static string Layout<T>() where T : unmanaged, IEquatable<T>, IGameInput<T> => T.Layout;
    public static T Decode<T>(ReadOnlySpan<byte> source) where T : unmanaged, IEquatable<T>, IGameInput<T> => T.Decode(source);
    public static T Predict<T>(T last) where T : unmanaged, IEquatable<T>, IGameInput<T> => T.Predict(last);
    public static bool TryCarry<T>(T late, ref T next) where T : unmanaged, IEquatable<T>, IGameInput<T> => T.TryCarry(late, ref next);
}

/// <summary>Use the same rules fingerprint, tick rate and state digest for recording, playback, server and peers.</summary>
public sealed class Protocol<TInput> where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> {
    internal const int HeaderSize = 24;
    private const int RecordingVersion = 1;
    private const int RoomVersion = 2;

    public ulong Rules { get; }
    public int TickRate { get; }
    public int Slots { get; }
    // The largest message on a room connection: a row with its queue depth, or a hello with the entry input.
    internal int MessageSize => Math.Max(RowSize + 1, Channel.HelloSize + TInput.Size);
    public Func<ReadOnlyFrame, ulong> Digest { get; }
    internal int RowSize => sizeof(int) + Slots * (sizeof(int) + TInput.Size) + sizeof(ulong);

    /// <summary>
    /// Fingerprint the game by name, version, input format and, when given, the layout of its state type including
    /// table rows. Change the version whenever the rules change, so an old build refuses a new room instead of diverging.
    /// Pass a hash of content the rules read, such as a baked level, so peers with a different level refuse each other.
    /// </summary>
    public Protocol(
        string game,
        string version,
        int tickRate,
        int slots,
        Func<ReadOnlyFrame, ulong>? digest = null,
        Type? state = null,
        ulong content = 0
    ) : this(Fingerprint(game, version, state, content), tickRate, slots, digest ?? StateHash.Match) { }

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

    private static ulong Fingerprint(string game, string version, Type? state, ulong content) {
        ArgumentException.ThrowIfNullOrWhiteSpace(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        StateHash key = default;
        key.Add(game);
        key.Add(version);
        key.Add(TInput.Layout);
        if (state != null) {
            key.Add(TypeLayout.Describe(state));
        }
        if (content != 0) {
            key.Add(content);
        }
        return key.Value;
    }

    internal void ValidateRoom(Session<TInput> session) {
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
            throw new InvalidDataException(HeaderDifference(expected, source));
        }
    }

    // Name the first part that differs, so a stale recording says whether the rules, the input or the tick rate moved.
    private static string HeaderDifference(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual) {
        if (actual.Length < HeaderSize || !actual[..8].SequenceEqual(expected[..8])) {
            return "Not a Unified file or room of this version.";
        }
        ulong rules = BinaryPrimitives.ReadUInt64LittleEndian(actual[8..]);
        if (rules != BinaryPrimitives.ReadUInt64LittleEndian(expected[8..])) {
            return $"Incompatible rules {rules:x16}, expected {BinaryPrimitives.ReadUInt64LittleEndian(expected[8..]):x16}: " +
                "the game, version, input format, state layout or content differs.";
        }
        int rate = BinaryPrimitives.ReadInt32LittleEndian(actual[16..]);
        if (rate != BinaryPrimitives.ReadInt32LittleEndian(expected[16..])) {
            return $"Incompatible tick rate {rate} Hz, expected {BinaryPrimitives.ReadInt32LittleEndian(expected[16..])} Hz.";
        }
        int slots = BinaryPrimitives.ReadUInt16LittleEndian(actual[20..]);
        if (slots != BinaryPrimitives.ReadUInt16LittleEndian(expected[20..])) {
            return $"Incompatible player count {slots}, expected {BinaryPrimitives.ReadUInt16LittleEndian(expected[20..])}.";
        }
        return $"Incompatible input size {BinaryPrimitives.ReadUInt16LittleEndian(actual[22..])} bytes, expected {TInput.Size}.";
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
    internal int Replaced { get; private set; }
    internal string? Report { get; private set; }
    internal int Mismatch { get; private set; }

    internal void Apply(
        Session<TInput> session,
        ReadOnlySpan<byte> row
    ) {
        Queue(session, row, -1, default);
        Commit(session, true);
    }

    internal void Queue(
        Session<TInput> session,
        ReadOnlySpan<byte> row,
        int localSlot,
        TInput local
    ) {
        int tick = BinaryPrimitives.ReadInt32LittleEndian(row);
        if (tick != session.Verified.Tick + Pending + 1 || session.SlotCount != protocol.Slots || Pending == _expected.Length) {
            throw new InvalidDataException($"Unexpected input row {tick} after {session.Verified.Tick}.");
        }
        row = row[4..];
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
            if (i == localSlot && !value.Equals(local)) {
                // The referee finalized this tick before our input arrived and predicted it instead.
                Replaced++;
            }
            _players[i] = player;
            _inputs[i] = value;
            row = row[(4 + TInput.Size)..];
        }
        _expected[tick % _expected.Length] = BinaryPrimitives.ReadUInt64LittleEndian(row);
        for (int i = 0; i < protocol.Slots; i++) {
            Submit(session, tick, i, _players[i], _inputs[i]);
        }
        Pending++;
    }

    internal bool Commit(Session<TInput> session, bool advance = false) {
        if (Pending == 0) {
            return false;
        }
        int tick = checked(session.Verified.Tick + Pending);
        Pending = 0;
        Mismatch = 0;
        bool repaired = false;
        _check ??= Verify;
        try {
            session.Run(advance, _check);
        } catch (InvalidDataException error) when (!advance && Mismatch != 0) {
            Report = error.Message;
            int divergent = Mismatch;
            using var prediction = new OwnedFrame();
            session.CopyCheckpoint(divergent, prediction);
            Mismatch = 0;
            session.RepairPrediction(_check);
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

    internal static void Submit(
        Session<TInput> session,
        int tick,
        int slot,
        PlayerRef member,
        TInput input
    ) {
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
