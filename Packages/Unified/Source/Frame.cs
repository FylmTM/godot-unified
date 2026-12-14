using System.Numerics;
using System.Runtime.CompilerServices;

namespace Unified;

public readonly record struct Entity(int Index, uint Generation) : IQueryResult<Entity> {
    static Query<Entity> IQueryResult<Entity>.Select(Query<Entity> query) => query;
    static Entity IQueryResult<Entity>.Bind(Frame frame, Entity entity) => entity;
}

/// <summary>Gameplay access to the current simulation tick. The session owns the frame.</summary>
public abstract partial class Frame {
    private Components?[] _pools = [];
    private ulong[] _alive = [];
    private uint[] _generations = [];
    private int[] _free = [];
    private int _freeCount;
    private int _next;

    private protected Frame() { }

    public int Count => _next - _freeCount;
    public int Tick { get; internal set; }

    public void Reserve(int capacity) {
        RequireWrite();
        EnsureCapacity(capacity);
        EnsureFreeCapacity(capacity);
    }

    private void EnsureFreeCapacity(int count) {
        if (count > _free.Length) {
            Array.Resize(ref _free, Math.Max(count, Math.Max(16, checked(_free.Length * 2))));
        }
    }

    private void EnsureCapacity(int capacity) {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        if (capacity <= _generations.Length) {
            return;
        }

        Array.Resize(ref _generations, capacity);
        Array.Resize(ref _alive, ((capacity - 1) >> 6) + 1);
    }

    public void Reserve<T>(int capacity) where T : unmanaged {
        Reserve(capacity);
        Pool<T>().Reserve(capacity);
    }

    internal Components<T> Pool<T>() where T : unmanaged {
        int index = Components<T>.Index;
        if (index >= _pools.Length) {
            Array.Resize(ref _pools, Math.Max(index + 1, _pools.Length * 2));
        }
        if (_pools[index] is Components<T> pool) {
            return pool;
        }
        _digestPools = null;
        var created = new Components<T>();
        _pools[index] = created;
        return created;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Components<T>? Find<T>() where T : unmanaged {
        int index = Components<T>.Index;
        return index < _pools.Length ? (Components<T>?)_pools[index] : null;
    }

    public Entity Create() {
        RequireWrite();
        int index;
        if (_freeCount != 0) {
            index = _free[--_freeCount];
        } else {
            if (_next == _generations.Length) {
                EnsureCapacity(Math.Max(64, checked(_next * 2)));
            }
            index = _next++;
            _generations[index] = 1;
        }

        _alive[index >> 6] |= 1UL << index;
        return new Entity(index, _generations[index]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Exists(Entity entity) =>
        (uint)entity.Index < (uint)_next &&
        _generations[entity.Index] == entity.Generation &&
        (_alive[entity.Index >> 6] & (1UL << entity.Index)) != 0;

    private static InvalidOperationException Stale(Entity entity) => new($"Entity {entity} is no longer alive.");

    private static InvalidOperationException Missing<T>(Entity entity) => new($"{entity} has no {typeof(T).Name}.");

    private int Validate(Entity entity) => Exists(entity) ? entity.Index : throw Stale(entity);

    public void Destroy(Entity entity) {
        RequireWrite();
        int index = Validate(entity);
        uint generation = checked(entity.Generation + 1);
        if (_extensions != null) {
            foreach (var extension in _extensions.Values) {
                extension.OnDestroy(this, entity);
            }
        }
        EnsureFreeCapacity(_freeCount + 1);
        _generations[index] = generation;
        _alive[index >> 6] &= ~(1UL << index);
        foreach (var pool in _pools) {
            pool?.Remove(index);
        }
        InvalidateSlot(index);
        _free[_freeCount++] = index;
    }

    public bool Has<T>(Entity entity) where T : unmanaged =>
        Exists(entity) && Find<T>() is { } pool && pool.Contains(entity.Index);

    public ref T Add<T>(Entity entity, T value = default) where T : unmanaged {
        RequireWrite();
        int index = Validate(entity);
        var pool = Pool<T>();
        if (pool.Contains(index)) {
            throw new InvalidOperationException($"{entity} already has {typeof(T).Name}.");
        }
        _compositionVersion++;
        return ref pool.Add(index, value);
    }

    /// <summary>Returns the stored component, inserting <paramref name="initialValue"/> only when missing.</summary>
    public ref T GetOrAdd<T>(Entity entity, T initialValue = default) where T : unmanaged {
        RequireWrite();
        int index = Validate(entity);
        var pool = Pool<T>();
        if (pool.Contains(index)) {
            return ref pool.At(index);
        }

        _compositionVersion++;
        return ref pool.Add(index, initialValue);
    }

    /// <summary>Inserts a component or replaces its entire value in place.</summary>
    public void Set<T>(Entity entity, T value) where T : unmanaged => GetOrAdd<T>(entity) = value;

    public bool Remove<T>(Entity entity) where T : unmanaged {
        RequireWrite();
        int index = Validate(entity);
        if (Find<T>() is not { } pool || !pool.Remove(index)) {
            return false;
        }
        _compositionVersion++;
        return true;
    }

    public ref T Edit<T>(Entity entity) where T : unmanaged {
        RequireWrite();
        return ref Resolve<T>(entity);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref T Resolve<T>(Entity entity) where T : unmanaged {
        int index = Validate(entity);
        if (Find<T>() is not { } pool || !pool.Contains(index)) {
            throw Missing<T>(entity);
        }
        return ref pool.At(index);
    }

    public ref readonly T Read<T>(Entity entity) where T : unmanaged => ref Resolve<T>(entity);

    /// <summary>Resolve the only component of this type. Missing or duplicate instances are game setup errors.</summary>
    public ref T Singleton<T>() where T : unmanaged {
        RequireWrite();
        return ref ResolveSingleton<T>();
    }

    internal ref T ResolveSingleton<T>() where T : unmanaged {
        ThrowIfDisposed();
        var pool = Find<T>();
        var words = (pool?.Members).AsSpan();
        int page = words.IndexOfAnyExcept(0UL);
        if (page < 0) {
            throw new InvalidOperationException($"Expected one {typeof(T).Name}, found none.");
        }
        ulong mask = words[page];
        if (!BitOperations.IsPow2(mask) || words[(page + 1)..].ContainsAnyExcept(0UL)) {
            throw new InvalidOperationException($"Expected one {typeof(T).Name}, found multiple.");
        }
        return ref pool!.At((page << 6) + BitOperations.TrailingZeroCount(mask));
    }

    public bool TryRead<T>(Entity entity, out T value) where T : unmanaged {
        if (Exists(entity) && Find<T>() is { } pool && pool.Contains(entity.Index)) {
            value = pool.At(entity.Index);
            return true;
        }

        value = default;
        return false;
    }

    // Copy only simulation state. Query plans, scratch buffers and spare capacity belong to each frame.
    internal void CopyTo(Frame destination) {
        ArgumentNullException.ThrowIfNull(destination);
        ThrowIfDisposed();
        destination.ThrowIfDisposed();
        if (_depth != 0 || destination._depth != 0) {
            throw new InvalidOperationException("Finish active queries before copying or restoring a frame.");
        }
        if (ReferenceEquals(this, destination)) {
            return;
        }

        // A growing match revisits each history slot with a slightly larger world.
        // Grow geometrically and reserve only the free slots this checkpoint needs.
        if (_next > destination._generations.Length) {
            destination.EnsureCapacity(Math.Max(_next, Math.Max(64, checked(destination._generations.Length * 2))));
        }
        destination.Tick = Tick;
        if (Roster != destination.Roster) {
            if (destination.Roster.Length != Roster.Length) {
                destination.Roster = new PlayerRef[Roster.Length];
            }
            Roster.AsSpan().CopyTo(destination.Roster);
        }
        int oldWords = destination.WordCount;
        int words = WordCount;
        destination._next = _next;
        destination._freeCount = _freeCount;
        Array.Copy(_generations, destination._generations, _next);
        if (_freeCount != 0) {
            destination.EnsureFreeCapacity(_freeCount);
            Array.Copy(_free, destination._free, _freeCount);
        }
        if (oldWords > words) {
            Array.Clear(destination._alive, words, oldWords - words);
        }
        Array.Copy(_alive, destination._alive, words);

        foreach (var pool in destination._pools) {
            if (pool != null) {
                Array.Clear(pool.Members, 0, Math.Min(oldWords, pool.Members.Length));
            }
        }
        foreach (var pool in _pools) {
            pool?.CopyTo(destination, words);
        }
        CopyExtensionsTo(destination);
    }
}
