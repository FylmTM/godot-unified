using System.Numerics;

namespace Unified;

public enum Motion {
    Static,
    Kinematic,
    Dynamic
}

[Flags]
public enum MotionLocks {
    None = 0,
    LinearX = 1,
    LinearY = 2,
    LinearZ = 4,
    AngularX = 8,
    AngularY = 16,
    AngularZ = 32,
    PlaneXZ = LinearY | AngularX | AngularZ,
    PlaneXY = LinearZ | AngularX | AngularY
}

public readonly record struct Body {
    internal enum ShapeType {
        Sphere,
        Box,
        Capsule,
        Terrain
    }

    internal ShapeType Shape { get; }
    internal Vector3 Size { get; }

    public Vector3 Position { get; init; }
    public Quaternion Rotation { get; init; } = Quaternion.Identity;
    public Motion Motion { get; init; }
    /// <summary>World axes constrained during simulation. An explicit pose change can still move a locked body.</summary>
    public MotionLocks Locks { get; init; }
    public float Density { get; init; } = 1;
    public float Friction { get; init; } = 0.6f;
    public float Restitution { get; init; }
    public bool IsSensor { get; init; }
    public bool Enabled { get; init; } = true;
    public ulong Category { get; init; } = 1;
    public ulong Mask { get; init; } = ulong.MaxValue;

    private Body(ShapeType shape, Vector3 position, Vector3 size, Motion motion) {
        Shape = shape;
        Position = position;
        Size = size;
        Motion = motion;
    }

    public static Body Sphere(Vector3 position, float radius, Motion motion = Motion.Dynamic) =>
        new(ShapeType.Sphere, position, new Vector3(radius, 0, 0), motion);

    public static Body Box(Vector3 position, Vector3 halfExtents, Motion motion = Motion.Dynamic) =>
        new(ShapeType.Box, position, halfExtents, motion);

    /// <summary>The segment runs along local Y, with a spherical cap centered on each endpoint.</summary>
    public static Body Capsule(Vector3 position, float radius, float segmentHalfLength, Motion motion = Motion.Dynamic) =>
        new(ShapeType.Capsule, position, new Vector3(radius, segmentHalfLength, 0), motion);
}

/// <summary>Static triangles with counterclockwise front faces, or a solid convex hull. The world copies the geometry.</summary>
public readonly ref struct Terrain(ReadOnlySpan<Vector3> vertices, ReadOnlySpan<int> indices) {
    /// <summary>A solid hull of 4 to 44 points. Coplanar or degenerate input fails at Add.</summary>
    public static Terrain Convex(ReadOnlySpan<Vector3> points) => new(points, []) { IsConvex = true };
    public bool IsConvex { get; private init; }
    public ReadOnlySpan<Vector3> Vertices { get; } = vertices;
    public ReadOnlySpan<int> Indices { get; } = indices;
    public Vector3 Position { get; init; }
    public Quaternion Rotation { get; init; } = Quaternion.Identity;
    public float Friction { get; init; } = 0.6f;
    public float Restitution { get; init; }
    public bool Enabled { get; init; } = true;
    public ulong Category { get; init; } = 1;
    public ulong Mask { get; init; } = ulong.MaxValue;
}

[SolverData]
/// <summary>
/// A body's pose and motion. <paramref name="Warp"/> is the tick the body was last placed, by <c>Add</c> or
/// <c>SetPose</c>. Pass it to <c>ViewTrack.BlendWeight</c> as the teleport so a respawn snaps instead of gliding
/// across the map, including when a correction moves the respawn to another tick or undoes it.
/// </summary>
public readonly record struct BodyState(
    Vector3 Position,
    Quaternion Rotation,
    Vector3 LinearVelocity,
    Vector3 AngularVelocity,
    bool Awake,
    bool Enabled,
    uint Warp = 0
);

public enum ContactPhase {
    Exit,
    Enter,
    Stay
}

/// <summary>A is the sensor for trigger events. Either entity may have been destroyed since the interaction.</summary>
public readonly record struct PhysicsEvent(Entity A, Entity B, bool IsSensor, ContactPhase Phase);

public readonly record struct RayHit(Entity Entity, Vector3 Point, Vector3 Normal, float Fraction);

public readonly record struct JointLimits(float Lower, float Upper);
public readonly record struct JointSpring(float Hertz, float DampingRatio = 1);

/// <summary>Store the joint in a component. Removing either body invalidates the joint.</summary>
public readonly record struct Joint {
    public Entity A { get; }
    public Entity B { get; }
    internal ulong Id { get; }

    internal Joint(Entity a, Entity b, ulong id) {
        A = a;
        B = b;
        Id = id;
    }
}
