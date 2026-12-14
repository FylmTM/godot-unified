using System.Numerics;
using System.Runtime.CompilerServices;

namespace Unified;

public static class PhysicsExtensions {
    /// <summary>Worker count includes the caller. Copying state preserves the destination's worker pool.</summary>
    public static PhysicsWorld EnablePhysics(this Frame frame, Vector3 gravity, int workerCount = 1) {
        ArgumentNullException.ThrowIfNull(frame);
        frame.RequireWrite();
        PhysicsWorld.Validate(gravity);
        if (workerCount is < 1 or > 32) {
            throw new ArgumentOutOfRangeException(nameof(workerCount));
        }
        if (frame.TryGetExtension<PhysicsState>(out _)) {
            throw new InvalidOperationException("Physics is already enabled on this frame.");
        }
        var state = frame.Attach(new PhysicsState(gravity, workerCount));
        return new PhysicsWorld(frame, state);
    }

    public static PhysicsWorld Physics(this Frame frame) {
        ArgumentNullException.ThrowIfNull(frame);
        frame.RequireWrite();
        return new PhysicsWorld(frame, frame.Extension<PhysicsState>());
    }
}

/// <summary>Borrowed for one gameplay callback. Destroying an entity removes its body immediately.</summary>
public readonly partial struct PhysicsWorld {
    private readonly Frame _frame;
    private readonly PhysicsState _state;
    private readonly long _revision;

    internal PhysicsWorld(Frame frame, PhysicsState state) {
        _frame = frame;
        _state = state;
        _revision = frame.Revision;
    }

    private PhysicsState State {
        get {
            if (_frame == null) {
                throw new InvalidOperationException("Acquire the physics world from the current frame before using it.");
            }
            _frame.ValidateRevision(_revision);
            return _state;
        }
    }

    internal static void Validate(Vector3 value, [CallerArgumentExpression(nameof(value))] string? name = null) {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z)) {
            throw new ArgumentOutOfRangeException(name, "A finite vector is required.");
        }
    }

    internal static void Validate(Quaternion rotation) {
        // Match the native scalar reduction. A SIMD dot product can round differently near the tolerance.
        const float tolerance = 20 * (1f / (1 << 23));
        float squared = rotation.X * rotation.X + rotation.Y * rotation.Y + rotation.Z * rotation.Z + rotation.W * rotation.W;
        if (!(1 - tolerance < squared && squared < 1 + tolerance)) {
            throw new ArgumentException("Expected a unit quaternion.", nameof(rotation));
        }
    }

    private static void Check(int result, Entity entity, [CallerMemberName] string? operation = null) {
        if (result == 0) {
            throw new InvalidOperationException($"Physics {operation} failed for {entity}.");
        }
    }

    private ulong Id(Entity entity) => _frame.TryRead<BodyHandle>(entity, out var handle)
        ? handle.Id
        : throw new InvalidOperationException($"{entity} has no physics body.");

    public bool Has(Entity entity) {
        State.Validate();
        return _frame.Has<BodyHandle>(entity);
    }

    private void ValidateBody(Entity entity, Vector3 position, Quaternion rotation, float friction, float restitution) {
        if (Has(entity) || !_frame.Exists(entity)) {
            throw new InvalidOperationException($"Expected a live entity without a body, got {entity}.");
        }
        Validate(position);
        Validate(rotation);
        if (!float.IsFinite(friction) || friction < 0) {
            throw new ArgumentOutOfRangeException(nameof(friction));
        }
        if (!float.IsFinite(restitution) || restitution < 0) {
            throw new ArgumentOutOfRangeException(nameof(restitution));
        }
    }

    private static void ValidateShape(in Body body) {
        Validate(body.Size);
        if (body.Size.X < 0.001f || body.Shape == Body.ShapeType.Box && MathF.Min(body.Size.Y, body.Size.Z) < 0.001f ||
            body.Shape == Body.ShapeType.Capsule && body.Size.Y <= 0.0025f) {
            throw new ArgumentOutOfRangeException(nameof(body), "Invalid collision shape dimensions.");
        }
    }

    public void Add(Entity entity, Body body) {
        ValidateBody(entity, body.Position, body.Rotation, body.Friction, body.Restitution);
        ValidateShape(body);
        if (!float.IsFinite(body.Density) || body.Density < 0 || body.Motion == Motion.Dynamic && body.Density == 0 ||
            !Enum.IsDefined(body.Motion)) {
            throw new ArgumentOutOfRangeException(nameof(body), "Invalid motion type or density.");
        }
        if ((int)body.Locks is < 0 or > 63) {
            throw new ArgumentOutOfRangeException(nameof(body), "Invalid motion lock flags.");
        }

        var definition = new Native.Definition(
            Native.Pack(entity),
            body.Category,
            body.Mask,
            body.Position,
            body.Rotation,
            body.Size,
            body.Density,
            body.Friction,
            body.Restitution,
            body.Motion,
            body.Shape,
            body.IsSensor ? 1 : 0,
            body.Enabled ? 1 : 0,
            body.Locks
        );
        var world = State.Edit();
        ulong id = body.Shape == Body.ShapeType.Convex
            ? Native.AddHull(world, definition, body.Points.AsSpan(), body.Points.Length)
            : Native.Add(world, definition);
        if (id == 0 && body.Shape == Body.ShapeType.Convex) {
            throw new ArgumentException("Expected points forming a nondegenerate solid convex hull.", nameof(body));
        }
        if (id == 0) {
            throw new InvalidOperationException($"Failed to create a physics body for {entity}.");
        }
        _frame.Add(entity, new BodyHandle(id));
    }

    public void Add(Entity entity, Terrain terrain) {
        ValidateBody(entity, terrain.Position, terrain.Rotation, terrain.Friction, terrain.Restitution);
        var definition = new Native.Definition(
            Native.Pack(entity),
            terrain.Category,
            terrain.Mask,
            terrain.Position,
            terrain.Rotation,
            Vector3.One,
            0,
            terrain.Friction,
            terrain.Restitution,
            Motion.Static,
            Body.ShapeType.Terrain,
            0,
            terrain.Enabled ? 1 : 0,
            MotionLocks.None
        );
        var world = State.Edit();
        ulong id = terrain.IsConvex
            ? Native.AddHull(world, definition, terrain.Vertices, terrain.Vertices.Length)
            : Native.AddMesh(world, definition, terrain.Vertices, terrain.Vertices.Length, terrain.Indices, terrain.Indices.Length);
        if (id == 0) {
            if (terrain.IsConvex) {
                throw new ArgumentException("Expected 4 to 44 finite points forming a solid convex hull.", nameof(terrain));
            }
            throw new ArgumentException("Expected finite vertices and valid indices forming nondegenerate triangles.", nameof(terrain));
        }
        _frame.Add(entity, new BodyHandle(id));
    }

    public bool Remove(Entity entity) {
        if (!Has(entity)) {
            return false;
        }
        State.OnDestroy(_frame, entity);
        return _frame.Remove<BodyHandle>(entity);
    }

    public BodyState Read(Entity entity) {
        Check(Native.Read(State.Read(), Id(entity), out var value), entity);
        return new BodyState(value.Position, value.Rotation, value.Linear, value.Angular, value.Awake != 0, value.Enabled != 0);
    }

    public void SetPose(Entity entity, Vector3 position, Quaternion rotation) {
        Validate(position);
        Validate(rotation);
        Check(Native.Pose(State.Edit(), Id(entity), position, rotation), entity);
    }

    public void SetVelocity(Entity entity, Vector3 linear, Vector3 angular = default) {
        Validate(linear);
        Validate(angular);
        Check(Native.Velocity(State.Edit(), Id(entity), linear, angular), entity);
    }

    /// <summary>Drive a kinematic body toward the next pose with velocity. Call before every Step, including stops.</summary>
    public void MoveTo(Entity entity, Vector3 position, float deltaTime = 1f / 64, Quaternion? rotation = null) {
        Validate(position);
        if (!float.IsFinite(deltaTime) || deltaTime <= 0 || !float.IsFinite(1 / deltaTime)) {
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        }
        var orientation = rotation ?? Read(entity).Rotation;
        Validate(orientation);
        Check(Native.Target(State.Edit(), Id(entity), position, orientation, deltaTime), entity);
    }

    public Motion MotionOf(Entity entity) {
        Check(Native.GetMotion(State.Read(), Id(entity), out var motion), entity);
        return motion;
    }

    /// <summary>Switch an enabled, nonstatic body between kinematic and dynamic motion. Dynamic bodies need positive density.</summary>
    public void SetMotion(Entity entity, Motion motion) {
        if (motion is not (Motion.Kinematic or Motion.Dynamic)) {
            throw new ArgumentOutOfRangeException(nameof(motion));
        }
        Check(Native.SetMotion(State.Edit(), Id(entity), motion, 0), entity);
    }

    internal void Park(Entity entity) => Check(Native.SetMotion(State.Edit(), Id(entity), Motion.Kinematic, 1), entity);

    /// <summary>Recompute mass and inertia from a positive density. Static geometry cannot change mass.</summary>
    public void SetDensity(Entity entity, float density) {
        if (!float.IsFinite(density) || density <= 0) {
            throw new ArgumentOutOfRangeException(nameof(density));
        }
        Check(Native.Density(State.Edit(), Id(entity), density), entity);
    }

    public void SetEnabled(Entity entity, bool enabled) =>
        Check(Native.Enabled(State.Edit(), Id(entity), enabled ? 1 : 0), entity);

    public void SetAwake(Entity entity, bool awake) =>
        Check(Native.Awake(State.Edit(), Id(entity), awake ? 1 : 0), entity);

    /// <summary>Queries see the new filter immediately. The next step reports contact changes.</summary>
    public void SetFilter(Entity entity, ulong category, ulong mask) =>
        Check(Native.Filter(State.Edit(), Id(entity), category, mask), entity);

    /// <summary>Change gravity for a dynamic body and wake it if enabled.</summary>
    public void SetGravityScale(Entity entity, float scale) {
        if (!float.IsFinite(scale)) {
            throw new ArgumentOutOfRangeException(nameof(scale));
        }
        Check(Native.GravityScale(State.Edit(), Id(entity), scale), entity);
    }

    public float Mass(Entity entity) {
        Check(Native.Mass(State.Read(), Id(entity), out float mass), entity);
        return mass;
    }

    private Vector3 Point(Entity entity, Vector3 point, Native.PointOperation operation) {
        Validate(point);
        Check(Native.Point(State.Read(), Id(entity), point, operation, out var result), entity);
        return result;
    }

    public Vector3 WorldPoint(Entity entity, Vector3 localPoint) => Point(entity, localPoint, Native.PointOperation.World);
    public Vector3 LocalPoint(Entity entity, Vector3 worldPoint) => Point(entity, worldPoint, Native.PointOperation.Local);
    public Vector3 WorldVector(Entity entity, Vector3 localVector) => Point(entity, localVector, Native.PointOperation.WorldVector);
    public Vector3 LocalVector(Entity entity, Vector3 worldVector) => Point(entity, worldVector, Native.PointOperation.LocalVector);
    public Vector3 VelocityAt(Entity entity, Vector3 worldPoint) => Point(entity, worldPoint, Native.PointOperation.Velocity);

    /// <summary>Set nonnegative linear and angular damping coefficients on a dynamic body.</summary>
    public void SetDamping(Entity entity, float linear, float angular) {
        if (!float.IsFinite(linear) || linear < 0) {
            throw new ArgumentOutOfRangeException(nameof(linear));
        }
        if (!float.IsFinite(angular) || angular < 0) {
            throw new ArgumentOutOfRangeException(nameof(angular));
        }
        Check(Native.Damping(State.Edit(), Id(entity), linear, angular), entity);
    }

    public void ApplyTorque(Entity entity, Vector3 torque) {
        Validate(torque);
        Check(Native.Force(State.Edit(), Id(entity), torque, Native.ForceOperation.Torque), entity);
    }

    public void ApplyAngularImpulse(Entity entity, Vector3 impulse) {
        Validate(impulse);
        Check(Native.Force(State.Edit(), Id(entity), impulse, Native.ForceOperation.AngularImpulse), entity);
    }

    public void ApplyForce(Entity entity, Vector3 force) {
        Validate(force);
        Check(Native.Force(State.Edit(), Id(entity), force, Native.ForceOperation.Force), entity);
    }

    public void ApplyImpulse(Entity entity, Vector3 impulse) {
        Validate(impulse);
        Check(Native.Force(State.Edit(), Id(entity), impulse, Native.ForceOperation.Impulse), entity);
    }

    public void ApplyForce(Entity entity, Vector3 force, Vector3 worldPoint) {
        Validate(force);
        Validate(worldPoint);
        Check(Native.ForceAt(State.Edit(), Id(entity), force, worldPoint, 0), entity);
    }

    public void ApplyImpulse(Entity entity, Vector3 impulse, Vector3 worldPoint) {
        Validate(impulse);
        Validate(worldPoint);
        Check(Native.ForceAt(State.Edit(), Id(entity), impulse, worldPoint, 1), entity);
    }

    public void Step(float deltaTime = 1f / 64, int substeps = 4) {
        if (!float.IsFinite(deltaTime) || deltaTime <= 0) {
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        }
        if (substeps is < 1 or > 128) {
            throw new ArgumentOutOfRangeException(nameof(substeps));
        }
        State.Step(deltaTime, substeps);
    }

    /// <summary>Borrowed until the next step or restore. Process exits before enters, then ongoing contacts.</summary>
    public ReadOnlySpan<PhysicsEvent> Events => State.Events;

    /// <summary>Solid contacts in entity order. Retry with count slots if the span was too small. Reads work after restore.</summary>
    public unsafe bool TryContacts(Entity body, Span<BodyContact> results, out int count) {
        var world = State.Read();
        count = Native.Contacts(world, Id(body), out var contacts);
        if (count < 0) {
            throw new InvalidOperationException("Contact queries require a solid body.");
        }
        if (count > results.Length) {
            return false;
        }
        for (int i = 0; i < count; i++) {
            var contact = contacts[i];
            results[i] = new BodyContact(Native.Unpack(contact.Entity), contact.Normal, contact.Impulse);
        }
        GC.KeepAlive(world);
        return true;
    }

    /// <summary>Last stepped sensor overlaps in entity order, skipping destroyed and disabled visitors. Retry with count slots.</summary>
    public bool TryVisitors(Entity sensor, Span<Entity> results, out int count) {
        var state = State;
        Span<ulong> ids = results.Length <= 128 ? stackalloc ulong[results.Length] : state.OverlapBuffer(results.Length);
        count = Native.Visitors(state.Read(), Id(sensor), ids, ids.Length);
        if (count < 0) {
            throw new InvalidOperationException("Visitor queries require a sensor.");
        }
        if (count > results.Length) {
            return false;
        }
        for (int i = 0; i < count; i++) {
            results[i] = Native.Unpack(ids[i]);
        }
        return true;
    }

    /// <summary>Cast from origin to origin + translation. Ignore initial overlaps. Exact ties favor the lower entity index.</summary>
    public bool Raycast(
        Vector3 origin,
        Vector3 translation,
        out RayHit hit,
        ulong mask = ulong.MaxValue,
        bool includeSensors = true,
        Entity ignore = default,
        ulong category = ulong.MaxValue
    ) {
        var options = new Native.QueryFilter(mask, category, Native.Pack(ignore), includeSensors ? 1 : 0);
        return Cast(Body.Sphere(origin, 0), translation, out hit, options);
    }

    /// <summary>Sweep a sphere with the same initial overlap and tie rules as a ray. The hit point lies on the target.</summary>
    public bool SphereCast(
        Vector3 origin,
        float radius,
        Vector3 translation,
        out RayHit hit,
        ulong mask = ulong.MaxValue,
        bool includeSensors = true,
        Entity ignore = default,
        ulong category = ulong.MaxValue
    ) {
        ValidateRadius(radius);
        var options = new Native.QueryFilter(mask, category, Native.Pack(ignore), includeSensors ? 1 : 0);
        return Cast(Body.Sphere(origin, radius), translation, out hit, options);
    }

    /// <summary>Sweep the shape at its given pose using its category and mask. Orientation stays fixed during the sweep.</summary>
    public bool ShapeCast(in Body shape, Vector3 translation, out RayHit hit, bool includeSensors = true, Entity ignore = default) {
        ValidateShape(shape);
        Validate(shape.Rotation);
        var options = new Native.QueryFilter(shape.Mask, shape.Category, Native.Pack(ignore), includeSensors ? 1 : 0);
        return Cast(shape, translation, out hit, options);
    }

    private bool Cast(in Body shape, Vector3 translation, out RayHit hit, Native.QueryFilter options) {
        Validate(shape.Position);
        Validate(translation);
        if (translation == Vector3.Zero) {
            throw new ArgumentOutOfRangeException(nameof(translation));
        }
        var geometry = new Native.Geometry(shape.Shape, shape.Size, shape.Rotation);
        var points = shape.Points.AsSpan();
        int found = Native.Cast(State.Read(), shape.Position, translation, geometry, points, points.Length, options, out var value);
        if (found == 0) {
            hit = default;
            return false;
        }
        hit = new RayHit(Native.Unpack(value.Entity), value.Point, value.Normal, value.Fraction);
        return true;
    }

    private static void ValidateRadius(float radius) {
        if (!float.IsFinite(radius) || radius <= 0) {
            throw new ArgumentOutOfRangeException(nameof(radius));
        }
    }

    /// <summary>On success, hits are in entity order. If full, returns false and the required count without writing results.</summary>
    public bool TryOverlapSphere(
        Vector3 center,
        float radius,
        Span<Entity> results,
        out int count,
        ulong mask = ulong.MaxValue,
        bool includeSensors = true,
        Entity ignore = default,
        ulong category = ulong.MaxValue
    ) {
        ValidateRadius(radius);
        var shape = Body.Sphere(center, radius) with { Mask = mask, Category = category };
        return Overlap(shape, results, out count, includeSensors, ignore);
    }

    /// <summary>Test a shape at its given pose using its category and mask. An undersized span is left untouched.</summary>
    public bool TryOverlap(in Body shape, Span<Entity> results, out int count, bool includeSensors = true, Entity ignore = default) {
        ValidateShape(shape);
        Validate(shape.Rotation);
        return Overlap(shape, results, out count, includeSensors, ignore);
    }

    private bool Overlap(in Body shape, Span<Entity> results, out int count, bool includeSensors, Entity ignore) {
        Validate(shape.Position);
        var state = State;
        Span<ulong> ids = results.Length <= 128 ? stackalloc ulong[results.Length] : state.OverlapBuffer(results.Length);
        var options = new Native.QueryFilter(shape.Mask, shape.Category, Native.Pack(ignore), includeSensors ? 1 : 0);
        var geometry = new Native.Geometry(shape.Shape, shape.Size, shape.Rotation);
        var points = shape.Points.AsSpan();
        count = Native.Overlap(state.Read(), shape.Position, geometry, points, points.Length, options, ids, ids.Length);
        if (count < 0) {
            throw new InvalidOperationException("Physics shape overlap failed.");
        }
        if (count > results.Length) {
            return false;
        }
        for (int i = 0; i < count; i++) {
            results[i] = Native.Unpack(ids[i]);
        }
        return true;
    }
}
