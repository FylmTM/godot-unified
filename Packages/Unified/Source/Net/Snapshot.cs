using System.Text;
using System.Buffers.Binary;

namespace Unified.Net;

/// <summary>
/// A verified save of a whole match: entities, components, tables and physics. Load it into a game built from the
/// same code. The protocol identifies the game and rules. Streams remain open.
/// </summary>
public static class Snapshot {
    private const uint Magic = 0x35534E55; // UNS5
    private const int MaxBody = 1 << 30;

    public static void Save<TInput>(
        Stream stream,
        Session<TInput> session,
        Protocol<TInput> protocol
    ) where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> {
        var frame = session.Verified;
        if (!frame.CanSave) {
            throw new InvalidOperationException("This world cannot be saved. Use an input recording.");
        }
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        Span<byte> header = stackalloc byte[Protocol<TInput>.HeaderSize];
        protocol.Header(header);
        writer.Write(header);
        // The body carries its length and checksum, so damaged bytes never reach the world's loaders.
        using var body = new MemoryStream();
        using (var content = new BinaryWriter(body, Encoding.UTF8, leaveOpen: true)) {
            Span<byte> row = stackalloc byte[protocol.RowSize];
            protocol.EncodeRow(row, frame, session.LastInputs);
            content.Write(row);
            frame.Save(content);
            content.Write(session.VerifiedHighestPlayer);
            content.Write(StateHash.Match(frame));
        }
        var bytes = body.GetBuffer().AsSpan(0, (int)body.Length);
        writer.Write(bytes.Length);
        writer.Write(Checksum(bytes));
        writer.Write(bytes);
    }

    /// <summary>Validate in isolation, then install into a fresh matching game. Loading does not publish past effects.</summary>
    public static void Load<TInput>(
        Stream stream,
        Session<TInput> session,
        Protocol<TInput> protocol
    ) where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> {
        if (!session.IsFresh) {
            throw new InvalidOperationException("Load a snapshot into a fresh session.");
        }
        using var outer = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (outer.ReadUInt32() != Magic) {
            throw new InvalidDataException("Unknown snapshot format.");
        }
        Span<byte> header = stackalloc byte[Protocol<TInput>.HeaderSize];
        stream.ReadExactly(header);
        protocol.ValidateHeader(header);
        int length = outer.ReadInt32();
        ulong checksum = outer.ReadUInt64();
        if (length is < 0 or > MaxBody) {
            throw new InvalidDataException("Invalid snapshot length.");
        }
        var bytes = outer.ReadBytes(length);
        if (bytes.Length != length || Checksum(bytes) != checksum || stream.ReadByte() != -1) {
            throw new InvalidDataException("Damaged snapshot.");
        }
        stream = new MemoryStream(bytes, writable: false);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        using var scratch = session.Replica();
        Span<byte> row = stackalloc byte[protocol.RowSize];
        stream.ReadExactly(row);
        int tick = BinaryPrimitives.ReadInt32LittleEndian(row);
        row = row[4..];
        if (tick < 0 || tick > int.MaxValue - session.PredictionWindow || session.SlotCount != protocol.Slots) {
            throw new InvalidDataException("Invalid snapshot tick or roster size.");
        }
        var players = new PlayerRef[protocol.Slots];
        var inputs = new TInput[protocol.Slots];
        for (int i = 0; i < protocol.Slots; i++) {
            int id = BinaryPrimitives.ReadInt32LittleEndian(row);
            inputs[i] = Protocol<TInput>.Decode(row.Slice(4, TInput.Size));
            row = row[(4 + TInput.Size)..];
            if (id < 0 || (id == 0 && !inputs[i].Equals(default))) {
                throw new InvalidDataException("Invalid player assignment.");
            }
            players[i] = id == 0 ? default : new PlayerRef(id);
            if ((id != 0 && players.AsSpan(0, i).Contains(players[i])) ||
                (!session.TracksMembers && players[i] != session.Verified.PlayerAt(i))) {
                throw new InvalidDataException("Unexpected player assignment.");
            }
        }
        ulong expected = BinaryPrimitives.ReadUInt64LittleEndian(row);
        scratch.Live.Load(reader);
        int highest = reader.ReadInt32();
        foreach (var player in players) {
            if (player.Id > highest) {
                throw new InvalidDataException("Invalid highest player.");
            }
        }
        scratch.Seed(tick, players, inputs, highest);
        if (reader.ReadUInt64() != StateHash.Match(scratch.Verified) || stream.ReadByte() != -1) {
            throw new InvalidDataException($"Invalid snapshot at tick {tick}.");
        }
        if (protocol.Digest(scratch.Verified) != expected) {
            throw new InvalidDataException($"The room's state digest differs from this build's at tick {tick}.");
        }
        session.Restore(scratch);
    }

    private static ulong Checksum(ReadOnlySpan<byte> bytes) {
        StateHash key = default;
        key.Add(bytes.Length);
        var words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(bytes);
        foreach (ulong word in words) {
            key.Add(BitConverter.IsLittleEndian ? word : BinaryPrimitives.ReverseEndianness(word));
        }
        foreach (byte value in bytes[(words.Length * sizeof(ulong))..]) {
            key.Add(value);
        }
        return key.Value;
    }
}
