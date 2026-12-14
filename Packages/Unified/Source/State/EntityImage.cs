using System.Numerics;

namespace Unified;

// Freeze the set of allowable types using only the local initializer.
// The stream never selects a runtime type or dictates a new capacity.
public partial class Frame {
    internal sealed class EntityImage(Frame initial) {
        private readonly int _limit = initial._generations.Length;
        private readonly int[] _indices = Enumerable.Range(0, initial._pools.Length)
            .Where(i => initial._pools[i] != null)
            .OrderBy(i => initial._pools[i]!.Key, StringComparer.Ordinal)
            .ToArray();

        internal bool Fits(Frame frame) {
            if (frame._next > _limit) {
                return false;
            }
            for (int i = 0; i < frame._pools.Length; i++) {
                if (frame._pools[i] is { } pool && !_indices.AsSpan().Contains(i) && pool.Members.AsSpan().ContainsAnyExcept(0UL)) {
                    return false;
                }
            }
            return true;
        }

        internal void Save(BinaryWriter writer, Frame frame) {
            writer.Write(frame._next);
            for (int i = 0; i < frame._next; i++) {
                writer.Write(frame._generations[i]);
            }
            writer.Write(frame._freeCount);
            for (int i = 0; i < frame._freeCount; i++) {
                writer.Write(frame._free[i]);
            }
            writer.Write(_indices.Length);
            foreach (int i in _indices) {
                frame._pools[i]!.Save(writer, frame.WordCount);
            }
        }

        internal void Load(BinaryReader reader, Frame frame) {
            int length = reader.ReadInt32();
            if (length <= 0 || length > _limit || length < frame._next) {
                throw new InvalidDataException("Invalid entity count.");
            }
            frame._next = length;
            Array.Clear(frame._alive);
            for (int i = 0; i < length; i++) {
                uint generation = reader.ReadUInt32();
                if (generation == 0) {
                    throw new InvalidDataException("Invalid entity generation.");
                }
                frame._generations[i] = generation;
                frame._alive[i >> 6] |= 1UL << i;
            }
            int count = reader.ReadInt32();
            if ((uint)count > length) {
                throw new InvalidDataException("Invalid free entity count.");
            }
            frame.EnsureFreeCapacity(count);
            frame._freeCount = count;
            for (int i = 0; i < count; i++) {
                int slot = reader.ReadInt32();
                if ((uint)slot >= length || frame._generations[slot] < 2 || (frame._alive[slot >> 6] & (1UL << slot)) == 0) {
                    throw new InvalidDataException("Invalid free entity slot.");
                }
                frame._free[i] = slot;
                frame._alive[slot >> 6] &= ~(1UL << slot);
            }
            if (reader.ReadInt32() != _indices.Length) {
                throw new InvalidDataException("Different component set.");
            }
            foreach (int i in _indices) {
                frame._pools[i]!.Load(reader, frame._alive.AsSpan(0, frame.WordCount));
            }
        }
    }

    internal bool HasEntitySlots => _next != 0;
    internal EntityImage? CaptureLayout() => _generations.Length > 0 && ImageStorage != null ? new(this) : null;
}

internal sealed partial class Components<T> {
    internal override void Save(BinaryWriter writer, int words) {
        writer.Write(Identity.Tag);
        writer.Write(ImageLayout<T>.Schema);
        for (int page = 0; page < words; page++) {
            ulong mask = page < Members.Length ? Members[page] : 0;
            writer.Write(mask);
            while (mask != 0) {
                int index = (page << 6) + BitOperations.TrailingZeroCount(mask);
                ImageLayout<T>.Write(writer, in At(index));
                mask &= mask - 1;
            }
        }
    }

    internal override void Load(BinaryReader reader, ReadOnlySpan<ulong> alive) {
        if (reader.ReadUInt64() != Identity.Tag || reader.ReadUInt64() != ImageLayout<T>.Schema) {
            throw new InvalidDataException($"Incompatible component layout for {Key}.");
        }
        Array.Clear(Members);
        for (int page = 0; page < alive.Length; page++) {
            ulong mask = reader.ReadUInt64();
            if ((mask & ~alive[page]) != 0) {
                throw new InvalidDataException($"Component {Key} on an absent entity.");
            }
            while (mask != 0) {
                int index = (page << 6) + BitOperations.TrailingZeroCount(mask);
                Add(index, ImageLayout<T>.Read(reader));
                mask &= mask - 1;
            }
        }
    }
}
