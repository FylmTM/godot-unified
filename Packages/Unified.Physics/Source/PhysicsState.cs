using System.Numerics;

namespace Unified;

// The frame copies this component along with the rest of the entity. Only physics may create or replace it.
internal readonly record struct BodyHandle(ulong Id, uint Warp = 0);

internal sealed class PhysicsState : IFrameExtension {
    private Native.World? _world;
    private Native.Snapshot? _snapshot;
    private bool _pendingRestore;
    private bool _snapshotCurrent;
    private ulong _snapshotDigest;
    private bool _disposed;
    private PhysicsEvent[] _events = [];
    private int _eventCount;
    private ulong[] _overlaps = [];
    private const int MaxSnapshot = 32 * 1024 * 1024;

    internal PhysicsState(Vector3 gravity, int workerCount) => _world = Native.Open(gravity, workerCount);

    // Checkpoint frames only allocate a solver if a query or a simulation actually needs it.
    private PhysicsState() { }

    internal void Validate() => ObjectDisposedException.ThrowIf(_disposed, this);

    internal Span<ulong> OverlapBuffer(int capacity) {
        if (_overlaps.Length < capacity) {
            _overlaps = new ulong[Math.Max(capacity, _overlaps.Length * 2)];
        }
        return _overlaps.AsSpan(0, capacity);
    }

    internal Native.World Read() {
        Validate();
        if (_pendingRestore) {
            // Worker pools belong to the destination world. Fresh checkpoint reads need no background threads.
            _world ??= Native.Open(Vector3.Zero, 1);
            Restore(_snapshot!);
        }
        return _world!;
    }

    internal Native.World Edit() {
        var world = Read();
        _snapshotCurrent = false;
        return world;
    }

    private void Restore(Native.Snapshot snapshot) {
        if (Native.Restore(_world!, snapshot) == 0) {
            throw new InvalidOperationException("Failed to restore the physics world.");
        }
        _pendingRestore = false;
    }

    public IFrameExtension CreateCopy() {
        var copy = new PhysicsState();
        try {
            CopyTo(copy);
            return copy;
        } catch {
            copy.Dispose();
            throw;
        }
    }

    public void CopyTo(IFrameExtension destination) {
        var other = (PhysicsState)destination;
        other._eventCount = 0;
        if (_snapshotCurrent && other._world != null) {
            // The common correction path restores straight into the existing solver.
            other.Restore(_snapshot!);
            other._snapshotCurrent = false;
            return;
        }

        var snapshot = other._snapshot ??= Native.CreateSnapshot();
        if (snapshot.IsInvalid || (_snapshotCurrent ? Native.Copy(_snapshot!, snapshot) : Native.Save(_world!, snapshot)) == 0) {
            throw new InvalidOperationException("Failed to save the physics world.");
        }
        other._snapshotDigest = _snapshotCurrent ? _snapshotDigest : Native.Digest(_world!);
        other._snapshotCurrent = other._pendingRestore = true;
    }

    public bool CanSave => true;

    public void Save(BinaryWriter writer) {
        Validate();
        if (_snapshotCurrent) {
            Write(writer, _snapshot!);
            return;
        }
        using var saved = Native.CreateSnapshot();
        if (saved.IsInvalid || Native.Save(_world!, saved) == 0) {
            throw new InvalidOperationException("Failed to save the physics world.");
        }
        Write(writer, saved);
    }

    private static void Write(BinaryWriter writer, Native.Snapshot snapshot) {
        int size = Native.Export(snapshot, default, 0);
        var bytes = size > 0 ? new byte[size] : null;
        if (bytes == null || Native.Export(snapshot, bytes, size) != size) {
            throw new InvalidOperationException("Failed to write the physics world.");
        }
        writer.Write(size);
        writer.Write(bytes);
    }

    // The frame ran the game's initializer, so this world exists with its own worker pool.
    public void Load(BinaryReader reader) {
        Validate();
        int size = reader.ReadInt32();
        if (size is <= 0 or > MaxSnapshot) {
            throw new InvalidDataException("Invalid physics snapshot size.");
        }
        var bytes = reader.ReadBytes(size);
        var snapshot = _snapshot ??= Native.CreateSnapshot();
        if (bytes.Length != size || snapshot.IsInvalid || Native.Import(snapshot, bytes, size) == 0) {
            throw new InvalidDataException("Invalid physics snapshot.");
        }
        _world ??= Native.Open(Vector3.Zero, 1);
        if (Native.Restore(_world, snapshot) == 0) {
            // A failed restore can leave the solver half rebuilt, and destroying it could crash. Leak this world.
            _world.SetHandleAsInvalid();
            _world = null;
            throw new InvalidDataException("The physics snapshot could not be restored.");
        }
        _pendingRestore = false;
        _snapshotCurrent = false;
        _eventCount = 0;
    }

    public bool TryAppendDigest(ref StateHash hash) {
        Validate();
        hash.Add(_snapshotCurrent ? _snapshotDigest : Native.Digest(_world!));
        return true;
    }

    public void OnDestroy(Frame frame, Entity entity) {
        if (frame.TryRead<BodyHandle>(entity, out var body) && Native.Remove(Edit(), body.Id) == 0) {
            throw new InvalidOperationException($"Failed to remove the body of {entity}.");
        }
    }

    internal ReadOnlySpan<PhysicsEvent> Events {
        get {
            Validate();
            return _events.AsSpan(0, _eventCount);
        }
    }

    internal unsafe void Step(float deltaTime, int substeps) {
        var world = Edit();
        _eventCount = 0;
        if (Native.Step(world, deltaTime, substeps) == 0) {
            throw new InvalidOperationException("Failed to advance physics.");
        }

        int count = Native.Events(world, out var events);
        if (count < 0) {
            throw new InvalidOperationException("Failed to read physics events.");
        }
        if (count > _events.Length) {
            _events = new PhysicsEvent[Math.Max(count, _events.Length * 2)];
        }
        for (int i = 0; i < count; i++) {
            var e = events[i];
            _events[i] = new PhysicsEvent(Native.Unpack(e.A), Native.Unpack(e.B), e.Sensor != 0, e.Phase);
        }
        GC.KeepAlive(world);
        _eventCount = count;
    }

    public void Dispose() {
        if (_disposed) {
            return;
        }
        _disposed = true;
        _snapshot?.Dispose();
        _world?.Dispose();
    }
}
