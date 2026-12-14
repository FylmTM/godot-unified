using System.Text;
using System.Buffers.Binary;

namespace Unified.Net;

/// <summary>A verified save for a typed match. The protocol identifies the game and rules. Streams remain open.</summary>
public static class Snapshot {
    private const uint Magic = 0x33534E55; // UNS3

    public static void Save<TInput>(
        Stream stream,
        Session<TInput> session,
        Protocol<TInput> protocol
    ) where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> {
        var frame = session.Verified;
        var storage = frame.ImageStorage ?? throw new InvalidOperationException("Use an input recording for a world with objects or physics.");
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        Span<byte> header = stackalloc byte[Protocol<TInput>.HeaderSize];
        protocol.Header(header);
        writer.Write(header);
        Span<byte> row = stackalloc byte[protocol.RowSize];
        protocol.EncodeRow(row, frame, session.LastInputs);
        writer.Write(row);
        writer.Write(Checksum(row));
        storage.Save(writer);
        writer.Write(session.VerifiedHighestPlayer);
        writer.Write(StateHash.Match(frame));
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
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != Magic) {
            throw new InvalidDataException("Unknown snapshot format.");
        }
        Span<byte> header = stackalloc byte[Protocol<TInput>.HeaderSize];
        stream.ReadExactly(header);
        protocol.ValidateHeader(header);
        using var scratch = session.Replica();
        var storage = scratch.ImageStorage ?? throw new InvalidOperationException("Cannot restore this world from a table snapshot.");
        Span<byte> row = stackalloc byte[protocol.RowSize];
        stream.ReadExactly(row);
        if (reader.ReadUInt64() != Checksum(row)) {
            throw new InvalidDataException("Invalid snapshot input row.");
        }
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
        storage.Load(reader);
        int highest = reader.ReadInt32();
        foreach (var player in players) {
            if (player.Id > highest) {
                throw new InvalidDataException("Invalid highest player.");
            }
        }
        scratch.Seed(tick, players, inputs, highest);
        if (reader.ReadUInt64() != StateHash.Match(scratch.Verified) ||
            stream.ReadByte() != -1 || protocol.Digest(scratch.Verified) != expected) {
            throw new InvalidDataException($"Invalid snapshot at tick {tick}.");
        }
        session.Restore(scratch);
    }

    private static ulong Checksum(ReadOnlySpan<byte> row) {
        StateHash key = default;
        foreach (byte value in row) {
            key.Add(value);
        }
        return key.Value;
    }
}
