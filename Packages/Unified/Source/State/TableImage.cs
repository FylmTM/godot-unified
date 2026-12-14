namespace Unified;

internal sealed partial class GameStorage<TState> {
    public void Save(BinaryWriter writer) {
        writer.Write(ImageLayout<TState>.Schema);
        ImageLayout<TState>.Write(writer, in Value);
        writer.Write(_tables.Count);
        foreach (var table in _tables) {
            table.Save(writer);
        }
    }

    public void Load(BinaryReader reader) {
        if (reader.ReadUInt64() != ImageLayout<TState>.Schema) {
            throw new InvalidDataException("Snapshot state schema differs from the game.");
        }
        Value = ImageLayout<TState>.Read(reader);
        if (reader.ReadInt32() != _tables.Count) {
            throw new InvalidDataException("Snapshot table count differs from the game.");
        }
        foreach (var table in _tables) {
            table.Load(reader);
        }
    }
}

internal sealed partial class TableRows<T> {
    public void Save(BinaryWriter writer) {
        writer.Write(ImageLayout<T>.Schema);
        writer.Write(Capacity);
        writer.Write(Generation);
        writer.Write(Length);
        writer.Write(_freeCount);
        for (int i = 0; i < _freeCount; i++) {
            writer.Write(_free[i]);
        }
        for (int i = 0; i < Length; i++) {
            writer.Write(Births[i]);
            if (Births[i] != 0) {
                ImageLayout<T>.Write(writer, in _items[i]);
            }
        }
    }

    public void Load(BinaryReader reader) {
        if (reader.ReadUInt64() != ImageLayout<T>.Schema || reader.ReadInt32() != Capacity) {
            throw new InvalidDataException($"Table {Id} has a different schema or capacity.");
        }
        Generation = reader.ReadUInt64();
        Length = reader.ReadInt32();
        _freeCount = reader.ReadInt32();
        if ((uint)Length > _items.Length || (uint)_freeCount > Length || Generation < (ulong)Length) {
            throw new InvalidDataException($"Invalid dimensions for table {Id}.");
        }
        var free = new bool[Length];
        for (int i = 0; i < _freeCount; i++) {
            int index = reader.ReadInt32();
            if ((uint)index >= Length || free[index]) {
                throw new InvalidDataException($"Invalid free slot for table {Id}.");
            }
            free[index] = true;
            _free[i] = index;
        }
        var seen = new HashSet<ulong>();
        for (int i = 0; i < Length; i++) {
            ulong birth = reader.ReadUInt64();
            if ((birth == 0) != free[i] || birth > Generation || (birth != 0 && !seen.Add(birth))) {
                throw new InvalidDataException($"Invalid generation for table {Id}, row {i}.");
            }
            Births[i] = birth;
            _items[i] = birth == 0 ? default : ImageLayout<T>.Read(reader);
        }
    }
}
