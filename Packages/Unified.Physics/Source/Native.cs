using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Unified;

// Layout and enum values match Native/unified_physics.h. Keep pointers and native handles out of gameplay state.
internal static partial class Native {
    private const string Library = "unified_physics";
    private static readonly Lock WorldSlots = new();

    static Native() {
        // A host can load managed assemblies from memory. For project references the native
        // binary is beside the game, with no runtime asset entry for the host to resolve.
        string file = OperatingSystem.IsWindows() ? "unified_physics.dll"
            : OperatingSystem.IsMacOS() ? "libunified_physics.dylib" : "libunified_physics.so";
        if (NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, file), out nint library)) {
            NativeLibrary.SetDllImportResolver(typeof(Native).Assembly, (name, _, _) => name == Library ? library : 0);
        }
    }

    internal sealed class World() : SafeHandleZeroOrMinusOneIsInvalid(true) {
        protected override bool ReleaseHandle() {
            lock (WorldSlots) {
                Destroy(handle);
            }
            return true;
        }
    }

    internal sealed class Snapshot() : SafeHandleZeroOrMinusOneIsInvalid(true) {
        protected override bool ReleaseHandle() {
            DestroySnapshot(handle);
            return true;
        }
    }

    internal static World Open(Vector3 gravity, int workerCount) {
        // Allocation and release share a process-wide table, including on the finalizer thread.
        lock (WorldSlots) {
            var world = Create(gravity, workerCount);
            if (world.IsInvalid) {
                world.Dispose();
                throw new InvalidOperationException("Could not allocate a physics world.");
            }
            return world;
        }
    }

    internal static ulong Pack(Entity entity) => ((ulong)(uint)entity.Index << 32) | entity.Generation;
    internal static Entity Unpack(ulong id) => new((int)(id >> 32), unchecked((uint)id));

    internal readonly record struct Definition(
        ulong Entity,
        ulong Category,
        ulong Mask,
        Vector3 Position,
        Quaternion Rotation,
        Vector3 Size,
        float Density,
        float Friction,
        float Restitution,
        Motion Motion,
        Body.ShapeType Shape,
        int Sensor,
        int Enabled,
        MotionLocks Locks
    );

    internal readonly record struct State(
        Vector3 Position,
        Quaternion Rotation,
        Vector3 Linear,
        Vector3 Angular,
        int Awake,
        int Enabled
    );

    internal readonly record struct Event(ulong A, ulong B, int Sensor, ContactPhase Phase);
    internal readonly record struct Hit(ulong Entity, Vector3 Point, Vector3 Normal, float Fraction);

    [LibraryImport(Library, EntryPoint = "up_create")]
    private static partial World Create(Vector3 gravity, int workerCount);

    [LibraryImport(Library, EntryPoint = "up_destroy")]
    private static partial void Destroy(nint world);

    [LibraryImport(Library, EntryPoint = "up_add")]
    internal static partial ulong Add(World world, in Definition definition);

    [LibraryImport(Library, EntryPoint = "up_add_mesh")]
    internal static partial ulong AddMesh(
        World world,
        in Definition definition,
        ReadOnlySpan<Vector3> vertices,
        int vertexCount,
        ReadOnlySpan<int> indices,
        int indexCount
    );

    [LibraryImport(Library, EntryPoint = "up_remove")]
    internal static partial int Remove(World world, ulong body);

    [LibraryImport(Library, EntryPoint = "up_read")]
    internal static partial int Read(World world, ulong body, out State state);

    [LibraryImport(Library, EntryPoint = "up_pose")]
    internal static partial int Pose(World world, ulong body, Vector3 position, Quaternion rotation);

    [LibraryImport(Library, EntryPoint = "up_velocity")]
    internal static partial int Velocity(World world, ulong body, Vector3 linear, Vector3 angular);

    [LibraryImport(Library, EntryPoint = "up_enabled")]
    internal static partial int Enabled(World world, ulong body, int enabled);

    [LibraryImport(Library, EntryPoint = "up_awake")]
    internal static partial int Awake(World world, ulong body, int awake);

    [LibraryImport(Library, EntryPoint = "up_force")]
    internal static partial int Force(World world, ulong body, Vector3 force, int impulse);

    [LibraryImport(Library, EntryPoint = "up_weld")]
    internal static partial ulong Weld(World world, ulong a, ulong b);

    [LibraryImport(Library, EntryPoint = "up_valid_joint")]
    internal static partial int IsValid(World world, ulong joint, ulong a, ulong b);

    [LibraryImport(Library, EntryPoint = "up_release")]
    internal static partial int Release(World world, ulong joint);

    [LibraryImport(Library, EntryPoint = "up_step")]
    internal static partial int Step(World world, float dt, int substeps);

    [LibraryImport(Library, EntryPoint = "up_events")]
    internal static unsafe partial int Events(World world, out Event* events);

    [LibraryImport(Library, EntryPoint = "up_ray")]
    internal static partial int Ray(World world, Vector3 origin, Vector3 translation, ulong mask, int sensors, out Hit hit);

    [LibraryImport(Library, EntryPoint = "up_sphere_cast")]
    internal static partial int SphereCast(
        World world,
        Vector3 origin,
        Vector3 translation,
        float radius,
        ulong mask,
        int sensors,
        out Hit hit
    );

    [LibraryImport(Library, EntryPoint = "up_overlap")]
    internal static partial int Overlap(
        World world,
        Vector3 center,
        float radius,
        ulong mask,
        int sensors,
        Span<ulong> entities,
        int capacity
    );

    [LibraryImport(Library, EntryPoint = "up_snapshot_create")]
    internal static partial Snapshot CreateSnapshot();

    [LibraryImport(Library, EntryPoint = "up_snapshot_destroy")]
    private static partial void DestroySnapshot(nint snapshot);

    [LibraryImport(Library, EntryPoint = "up_snapshot_copy")]
    internal static partial int Copy(Snapshot source, Snapshot destination);

    [LibraryImport(Library, EntryPoint = "up_save")]
    internal static partial int Save(World world, Snapshot destination);

    [LibraryImport(Library, EntryPoint = "up_restore")]
    internal static partial int Restore(World world, Snapshot source);
}
