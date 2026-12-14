namespace Unified;

// A whole frame written to bytes: entities, their components, game tables and physics.
// A late joiner loads it into a freshly initialized frame of the same build instead of replaying the match.
public partial class Frame {
    private const int MaxEntities = 1 << 24;

    internal bool CanSave {
        get {
            if (_extensions == null) {
                return true;
            }
            foreach (var extension in _extensions.Values) {
                if (!extension.CanSave) {
                    return false;
                }
            }
            return true;
        }
    }

    internal void Save(BinaryWriter writer) {
        ThrowIfDisposed();
        EnsureNoQueries();
        writer.Write(_next);
        writer.Write(_freeCount);
        for (int i = 0; i < _next; i++) {
            writer.Write(_generations[i]);
        }
        for (int i = 0; i < _freeCount; i++) {
            writer.Write(_free[i]);
        }
        int words = _next == 0 ? 0 : WordCount;
        for (int i = 0; i < words; i++) {
            writer.Write(_alive[i]);
        }
        var pools = _pools.OfType<Components>()
            .Where(pool => pool.Members.AsSpan(0, Math.Min(words, pool.Members.Length)).ContainsAnyExcept(0UL))
            .OrderBy(pool => pool.Key, StringComparer.Ordinal)
            .ToArray();
        writer.Write(pools.Length);
        foreach (var pool in pools) {
            writer.Write(pool.Key);
            pool.Save(writer, words);
        }
        int count = _extensions?.Count ?? 0;
        writer.Write(count);
        for (int i = 0; i < count; i++) {
            var (type, extension) = _extensions!.GetAt(i);
            if (!extension.CanSave) {
                throw new InvalidOperationException($"{type.Name} cannot be saved. Use an input recording.");
            }
            writer.Write(type.FullName!);
            extension.Save(writer);
        }
    }

    // Load into a frame that ran the same initializer. Extensions must match in kind and order.
    internal void Load(BinaryReader reader) {
        ThrowIfDisposed();
        EnsureNoQueries();
        int next = reader.ReadInt32();
        int free = reader.ReadInt32();
        if (next is < 0 or > MaxEntities || free < 0 || free > next) {
            throw new InvalidDataException("Invalid snapshot entity count.");
        }
        EnsureCapacity(next);
        EnsureFreeCapacity(free);
        Array.Clear(_generations);
        Array.Clear(_alive);
        for (int i = 0; i < next; i++) {
            _generations[i] = reader.ReadUInt32();
            if (_generations[i] == 0) {
                throw new InvalidDataException("Invalid snapshot entity generation.");
            }
        }
        for (int i = 0; i < free; i++) {
            _free[i] = reader.ReadInt32();
            if ((uint)_free[i] >= (uint)next) {
                throw new InvalidDataException("Invalid snapshot free entity.");
            }
        }
        _next = next;
        _freeCount = free;
        int words = next == 0 ? 0 : WordCount;
        for (int i = 0; i < words; i++) {
            _alive[i] = reader.ReadUInt64();
        }
        if (words > 0 && (_alive[words - 1] & ~(ulong.MaxValue >> (63 - ((next - 1) & 63)))) != 0) {
            throw new InvalidDataException("Invalid snapshot entity set.");
        }
        // Every free index must be dead and listed once, or Create would hand out a live entity.
        int living = 0;
        for (int i = 0; i < words; i++) {
            living += System.Numerics.BitOperations.PopCount(_alive[i]);
        }
        var listed = new HashSet<int>(free);
        for (int i = 0; i < free; i++) {
            int index = _free[i];
            if ((_alive[index >> 6] & (1UL << (index & 63))) != 0 || !listed.Add(index)) {
                throw new InvalidDataException("Invalid snapshot free entity.");
            }
        }
        if (living + free != next) {
            throw new InvalidDataException("Invalid snapshot entity set.");
        }
        foreach (var pool in _pools) {
            pool?.Clear();
        }
        int pools = reader.ReadInt32();
        if (pools < 0) {
            throw new InvalidDataException("Invalid snapshot component count.");
        }
        string previous = "";
        for (int i = 0; i < pools; i++) {
            string key = reader.ReadString();
            if (string.CompareOrdinal(key, previous) <= 0) {
                throw new InvalidDataException("Snapshot components are out of order.");
            }
            previous = key;
            var pool = PoolFor(key);
            pool.Load(reader, words);
            for (int word = 0; word < Math.Min(words, pool.Members.Length); word++) {
                if ((pool.Members[word] & ~_alive[word]) != 0) {
                    throw new InvalidDataException($"Snapshot {key} belongs to a destroyed entity.");
                }
            }
        }
        int count = reader.ReadInt32();
        if (count != (_extensions?.Count ?? 0)) {
            throw new InvalidDataException("Snapshot extensions differ from the game. Enable the same features in initialization.");
        }
        for (int i = 0; i < count; i++) {
            var (type, extension) = _extensions!.GetAt(i);
            if (reader.ReadString() != type.FullName) {
                throw new InvalidDataException("Snapshot extensions differ from the game. Enable the same features in initialization.");
            }
            extension.Load(reader);
        }
        _compositionVersion++;
        _digestPools = null;
    }

    private Components PoolFor(string key) {
        var created = Components.Create(key) ?? throw new InvalidDataException($"Snapshot component {key} is not part of this game.");
        int index = created.Slot;
        if (index >= _pools.Length) {
            Array.Resize(ref _pools, Math.Max(index + 1, _pools.Length * 2));
        }
        if (_pools[index] is { } existing) {
            return existing;
        }
        created.Validate();
        _digestPools = null;
        _pools[index] = created;
        return created;
    }
}
