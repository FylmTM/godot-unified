using System.Text;
using System.Buffers.Binary;

namespace Unified.Net;

/// <summary>A verified save for a typed match. The protocol identifies the game and rules. Streams remain open.</summary>
public static class Snapshot {
    private const uint Magic = 0x32534E55; // UNS2
    private const uint EntityMagic = 0x33534E55; // UNS3

    private sealed class ImageFullException : Exception;

    private sealed class TransferBuffer(int limit) : MemoryStream {
        private void Check(int count) {
            if (Position + count > limit) {
                throw new ImageFullException();
            }
        }

        public override void WriteByte(byte value) {
            Check(1);
            base.WriteByte(value);
        }

        public override void Write(byte[] buffer, int offset, int count) {
            Check(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer) {
            Check(buffer.Length);
            base.Write(buffer);
        }
    }

    internal static ReadOnlyMemory<byte> Transfer<TInput, TEvent>(
        Session<TInput, TEvent> session,
        Protocol<TInput> protocol,
        int limit
    ) where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> where TEvent : unmanaged, IEquatable<TEvent> {
        using var buffer = new TransferBuffer(limit);
        try {
            Save(buffer, session, protocol);
            return buffer.GetBuffer().AsMemory(0, checked((int)buffer.Length));
        } catch (ImageFullException) {
            return default;
        }
    }

    public static void Save<TInput, TEvent>(
        Stream stream,
        Session<TInput, TEvent> session,
        Protocol<TInput> protocol
    ) where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> where TEvent : unmanaged, IEquatable<TEvent> {
        var frame = session.Verified;
        if (!session.CanSnapshot) {
            throw new InvalidOperationException("Reserve entity slots and component types at initialization. Use a recording for physics.");
        }
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(session.HasEntitySlots ? EntityMagic : Magic);
        Span<byte> header = stackalloc byte[Protocol<TInput>.HeaderSize];
        protocol.Header(header);
        writer.Write(header);
        Span<byte> row = stackalloc byte[protocol.RowSize];
        protocol.EncodeRow(row, frame, session.LastInputs);
        writer.Write(row);
        writer.Write(Checksum(row));
        session.SaveState(writer);
        writer.Write(StateHash.Match(frame));
    }

    /// <summary>Validate in isolation, then install into a fresh matching game. Loading does not publish past effects.</summary>
    public static void Load<TInput, TEvent>(
        Stream stream,
        Session<TInput, TEvent> session,
        Protocol<TInput> protocol
    ) where TInput : unmanaged, IEquatable<TInput>, IGameInput<TInput> where TEvent : unmanaged, IEquatable<TEvent> {
        if (!session.IsFresh) {
            throw new InvalidOperationException("Load a snapshot into a fresh session.");
        }
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        uint magic = reader.ReadUInt32();
        if (magic is not (Magic or EntityMagic)) {
            throw new InvalidDataException("Unknown snapshot format.");
        }
        Span<byte> header = stackalloc byte[Protocol<TInput>.HeaderSize];
        stream.ReadExactly(header);
        protocol.ValidateHeader(header);
        using var scratch = session.Replica();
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
        scratch.LoadState(reader, magic == EntityMagic);
        scratch.Seed(tick, players, inputs);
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
