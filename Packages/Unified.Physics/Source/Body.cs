using System.Collections.Immutable;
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
        Terrain,
        Convex
    }

    internal ShapeType Shape { get; }
    internal Vector3 Size { get; }
    internal ImmutableArray<Vector3> Points { get; private init; }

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

    /// <summary>Copy 4 to 44 local points into a reusable body definition. Cook the solid hull on Add.</summary>
    public static Body Convex(Vector3 position, ReadOnlySpan<Vector3> points, Motion motion = Motion.Dynamic) {
        if (points.Length is < 4 or > 44) {
            throw new ArgumentOutOfRangeException(nameof(points), "A convex hull requires 4 to 44 points.");
        }
        foreach (var point in points) {
            PhysicsWorld.Validate(point);
        }
        return new Body(ShapeType.Convex, position, Vector3.One, motion) { Points = [.. points] };
    }

    /// <summary>A 16-sided solid cylinder centered on its local Y axis. Reuse the definition when spawning many props.</summary>
    public static Body Cylinder(Vector3 position, float radius, float halfHeight, Motion motion = Motion.Dynamic) {
        if (!float.IsFinite(radius) || radius < 0.001f) {
            throw new ArgumentOutOfRangeException(nameof(radius));
        }
        if (!float.IsFinite(halfHeight) || halfHeight < 0.001f) {
            throw new ArgumentOutOfRangeException(nameof(halfHeight));
        }
        // Fixed samples at multiples of 22.5 degrees avoid platform-specific trigonometric rounding.
        ReadOnlySpan<float> quarter = [1, 0.9238795f, 0.70710677f, 0.38268343f, 0];
        Span<Vector3> points = stackalloc Vector3[32];
        for (int i = 0; i < 16; i++) {
            float x = radius * quarter[i % 4];
            float z = radius * quarter[4 - i % 4];
            (x, z) = (i / 4) switch {
                1 => (-z, x),
                2 => (-x, -z),
                3 => (z, -x),
                _ => (x, z)
            };
            points[2 * i] = new Vector3(x, halfHeight, z);
            points[2 * i + 1] = new Vector3(x, -halfHeight, z);
        }
        return Convex(position, points, motion);
    }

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

/// <summary>Normal points toward the queried body at the strongest manifold. Impulse sums all normal impulses for the pair.</summary>
public readonly record struct BodyContact(Entity Other, Vector3 Normal, float Impulse);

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
