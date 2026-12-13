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
    AngularZ = 32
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

/// <summary>Static triangles with counterclockwise front faces. The world copies the geometry when added.</summary>
public readonly ref struct Terrain(ReadOnlySpan<Vector3> vertices, ReadOnlySpan<int> indices) {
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

public readonly record struct BodyState(
    Vector3 Position,
    Quaternion Rotation,
    Vector3 LinearVelocity,
    Vector3 AngularVelocity,
    bool Awake,
    bool Enabled
);

public enum ContactPhase {
    Exit,
    Enter,
    Stay
}

/// <summary>A is the sensor for trigger events. Either entity may have been destroyed since the interaction.</summary>
public readonly record struct PhysicsEvent(Entity A, Entity B, bool IsSensor, ContactPhase Phase);

public readonly record struct RayHit(Entity Entity, Vector3 Point, Vector3 Normal, float Fraction);

/// <summary>Store the joint in a component. Removing either body invalidates the joint.</summary>
public readonly record struct WeldJoint {
    public Entity A { get; }
    public Entity B { get; }
    internal ulong Id { get; }

    internal WeldJoint(Entity a, Entity b, ulong id) {
        A = a;
        B = b;
        Id = id;
    }
}
