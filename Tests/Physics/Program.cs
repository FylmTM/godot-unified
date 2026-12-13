using System.Numerics;
using System.Runtime.CompilerServices;
using Unified;

namespace PhysicsTests;

internal static class Program {
    private static void Main(string[] args) {
        WorldLifetime();
        SessionCorrection();
        MixedReplay.Run();
        SpatialQueries();
        PlaneMotion();
        BodyLifecycle();
        Regrab();
        ReusedJointSlot();
        foreach (bool sensor in new[] { false, true }) {
            foreach (bool visitor in new[] { false, true }) {
                PendingExit(sensor, visitor);
            }
        }
        TerrainLifetime();
        bool benchmark = args.Contains("--bench");
        StackReplay.Run(benchmark);
        StackReplay.Workers(benchmark);
        if (benchmark) {
            StackReplay.Workers(true, planar: true);
            StackReplay.Run(true, 64);
            StackReplay.Run(true, 128);
        }
        Console.WriteLine("Physics passed. Corrections, events, body reuse, queries and worker counts agree.");
    }

    internal static void Check(bool condition, [CallerArgumentExpression(nameof(condition))] string? expression = null) {
        if (!condition) {
            throw new InvalidOperationException($"Failed: {expression}");
        }
    }

    private static void Throws<T>(Action action) where T : Exception {
        try {
            action();
        } catch (T) {
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static Runner ReadRunner(ReadOnlyFrame frame) {
        foreach (var runner in frame.Query().With<Runner>()) {
            return frame.Read<Runner>(runner);
        }
        throw new InvalidOperationException("Missing runner.");
    }

    private static void WorldLifetime() {
        PhysicsWorld missing = default;
        Throws<InvalidOperationException>(() => missing.Step());
        Throws<InvalidOperationException>(() => missing.Add(default, Body.Sphere(Vector3.Zero, 1)));
        Throws<ArgumentNullException>(() => PhysicsExtensions.Physics(null!));

        Frame saved = null!;
        PhysicsWorld previous = default;
        using var session = new Session<int, int>(
            1,
            frame => {
                saved = frame;
                previous = frame.EnablePhysics(Vector3.Zero);
            },
            frame => {
                // A different callback on the same live frame cannot revive the old world handle.
                Throws<InvalidOperationException>(() => previous.Step());
                var world = frame.Physics();
                world.Step();
                previous = world;
            }
        );

        Throws<InvalidOperationException>(() => saved.Physics());
        Throws<InvalidOperationException>(() => previous.Step());
        Check(session.Advance());
        Throws<InvalidOperationException>(() => _ = previous.Events.Length);
        session.Submit(1, 0, 1);
        session.Reconcile();
        Check(session.ReplayedTicks == 1 && session.Verified.Tick == 1);
        Throws<InvalidOperationException>(() => previous.Step());
    }

    private static void SessionCorrection() {
        using var clean = Gates.Start();
        using var session = Gates.Start();
        var expected = new List<TickEvent<Crossed>>();
        var confirmed = new List<TickEvent<Crossed>>();
        var emitted = new List<TickEvent<Crossed>>();
        var retracted = new List<TickEvent<Crossed>>();
        clean.Confirmed += expected.Add;
        session.Confirmed += confirmed.Add;
        session.Emitted += emitted.Add;
        session.Retracted += retracted.Add;

        // Predict continued motion to the right while the player actually reverses on tick two.
        session.Submit(1, 0, new Move(1));
        for (int tick = 1; tick <= 9; tick++) {
            clean.Submit(tick, 0, new Move(tick == 1 ? 1 : -1));
            Check(clean.Advance() && session.Advance());
        }
        Check(session.Verified.Tick == 1 && session.Predicted.Tick == 9);
        Check(ReadRunner(session.Verified).Score == 0 && ReadRunner(session.Predicted).Score == 1);
        Check(emitted.Count == 1 && confirmed.Count == 0 && expected.Count == 1);
        var wrong = emitted[0];

        for (int tick = 9; tick >= 2; tick--) {
            session.Submit(tick, 0, new Move(-1));
        }
        session.Reconcile();
        Check(session.ReplayedTicks == 8 && session.Verified.Tick == 9);
        Check(retracted.SequenceEqual([wrong]) && emitted.Count == 2 && emitted[1] == expected[0]);
        Check(wrong.Value.Gate != expected[0].Value.Gate && expected.SequenceEqual(confirmed));
        Check(ReadRunner(session.Verified) == ReadRunner(clean.Verified));

        // Reuse every history slot with a second correction crossing both gates.
        for (int tick = 10; tick <= 21; tick++) {
            clean.Submit(tick, 0, new Move(1));
            Check(clean.Advance() && session.Advance());
            session.Submit(tick, 0, new Move(1));
        }
        session.Reconcile();
        Check(expected.Count == 3 && confirmed.SequenceEqual(expected));
        Check(ReadRunner(session.Verified) == ReadRunner(clean.Verified));
        session.Dispose();
        Throws<ObjectDisposedException>(() => session.Advance());
    }

    private static void SpatialQueries() {
        using var frame = new OwnedFrame();
        var physics = frame.EnablePhysics(Vector3.Zero);
        var first = frame.Create();
        var second = frame.Create();
        frame.Destroy(first);
        first = frame.Create();
        Check(first.Index < second.Index && first.Generation > second.Generation);
        var sphere = Body.Sphere(Vector3.Zero, 1, Motion.Static);
        physics.Add(second, sphere with { Category = 2 });
        physics.Add(first, sphere with { IsSensor = true });
        var origin = new Vector3(-3, 0, 0);
        var segment = new Vector3(6, 0, 0);
        Check(physics.Raycast(origin, segment, out var hit) && hit.Entity == first);
        Check(Vector3.Distance(hit.Point, -Vector3.UnitX) < 0.001f && MathF.Abs(hit.Fraction - 1f / 3) < 0.001f);
        Check(physics.Raycast(origin, segment, out hit, includeSensors: false) && hit.Entity == second);
        Check(physics.Raycast(origin, segment, out hit, mask: 2) && hit.Entity == second);
        Check(!physics.Raycast(origin, segment, out _, mask: 4));
        var graze = origin + Vector3.UnitY * 1.15f;
        Check(!physics.Raycast(graze, segment, out _));
        Check(physics.SphereCast(graze, 0.25f, segment, out var swept) && swept.Entity == first);
        Check(swept.Fraction is > 0.4f and < 0.45f);
        Check(physics.SphereCast(graze, 0.25f, segment, out hit, includeSensors: false) && hit.Entity == second);
        Check(physics.SphereCast(graze, 0.25f, segment, out hit, mask: 2) && hit.Entity == second);
        Check(!physics.SphereCast(graze, 0.25f, segment, out _, mask: 4));
        Throws<ArgumentOutOfRangeException>(() => physics.SphereCast(origin, -1, segment, out _));
        Throws<ArgumentOutOfRangeException>(() => physics.SphereCast(origin, float.NaN, segment, out _));
        Throws<ArgumentOutOfRangeException>(() => physics.SphereCast(origin, 1, Vector3.Zero, out _));

        var beyond = frame.Create();
        physics.Add(beyond, Body.Sphere(Vector3.UnitX * 4, 0.5f, Motion.Static));
        Check(physics.Raycast(Vector3.Zero, segment, out hit) && hit.Entity == beyond);
        Check(physics.SphereCast(Vector3.Zero, 0.25f, segment, out hit) && hit.Entity == beyond);
        frame.Destroy(beyond);

        Span<Entity> hits = stackalloc Entity[3];
        hits[0] = second;
        Check(!physics.TryOverlapSphere(Vector3.Zero, 2, [], out int total) && total == 2);
        Check(!physics.TryOverlapSphere(Vector3.Zero, 2, hits[..1], out int count) && count == 2 && hits[0] == second);
        Check(physics.TryOverlapSphere(Vector3.Zero, 2, hits, out count) && count == 2 && hits[..count].SequenceEqual([first, second]));
        Check(physics.TryOverlapSphere(Vector3.Zero, 2, hits, out count, 2) && count == 1 && hits[0] == second);
        Check(physics.TryOverlapSphere(Vector3.Zero, 2, hits, out count, includeSensors: false) && count == 1 && hits[0] == second);
        var many = new Entity[256];
        Check(physics.TryOverlapSphere(Vector3.Zero, 2, many, out count) && many.AsSpan(0, count).SequenceEqual([first, second]));

        using var verified = new OwnedFrame();
        frame.CopyTo(verified);
        physics.SetPose(second, -Vector3.UnitX, Quaternion.Identity);
        Check(physics.Raycast(origin, segment, out hit) && hit.Entity == second);
        Check(verified.Physics().Raycast(origin, segment, out hit) && hit.Entity == first);
        frame.Destroy(second);
        Check(physics.Raycast(origin, segment, out hit) && hit.Entity == first);
        frame.Destroy(first);
        Check(!physics.Raycast(origin, segment, out _));

        verified.CopyTo(frame);
        Check(physics.Raycast(origin, segment, out hit) && hit.Entity == first);
        Check(physics.SphereCast(graze, 0.25f, segment, out hit) && hit == swept);
        physics.SetEnabled(first, false);
        Check(!physics.Read(first).Enabled && physics.Raycast(origin, segment, out hit) && hit.Entity == second);
        physics.SetEnabled(first, true);
        Check(physics.Read(first).Enabled && physics.Raycast(origin, segment, out hit) && hit.Entity == first);
    }

    private static void PlaneMotion() {
        using var frame = new OwnedFrame();
        using var saved = new OwnedFrame();
        using var fresh = new OwnedFrame();
        var world = frame.EnablePhysics(-10 * Vector3.UnitY);
        var e = frame.Create();
        var sphere = Body.Sphere(Vector3.UnitY, 0.5f);
        Throws<ArgumentOutOfRangeException>(() => world.Add(e, sphere with { Locks = (MotionLocks)64 }));
        world.Add(e, sphere with { Locks = MotionLocks.LinearY | MotionLocks.AngularX | MotionLocks.AngularZ });
        frame.CopyTo(saved);
        saved.CopyTo(fresh);

        Check(world.Remove(e));
        world.Add(e, sphere);
        world.Step();
        Check(world.Read(e).Position.Y < 1);
        saved.CopyTo(frame);

        foreach (var f in new[] { frame, fresh }) {
            var physics = f.Physics();
            physics.SetVelocity(e, new Vector3(1, 8, 2), new Vector3(1, 2, 3));
            physics.ApplyImpulse(e, Vector3.UnitY);
            physics.Step();
            var state = physics.Read(e);
            Check(state.Position is { X: > 0, Y: 1, Z: > 0 } && state.LinearVelocity.Y == 0);
            Check(state.AngularVelocity == new Vector3(0, 2, 0));
        }
        Check(world.Read(e) == fresh.Physics().Read(e));
    }

    private static void BodyLifecycle() {
        using var frame = new OwnedFrame();
        Throws<InvalidOperationException>(() => frame.Physics());
        Throws<ArgumentOutOfRangeException>(() => frame.EnablePhysics(new Vector3(float.NaN)));
        Throws<ArgumentOutOfRangeException>(() => frame.EnablePhysics(Vector3.Zero, 0));
        Throws<ArgumentOutOfRangeException>(() => frame.EnablePhysics(Vector3.Zero, 33));
        var physics = frame.EnablePhysics(Vector3.Zero);
        Throws<InvalidOperationException>(() => frame.EnablePhysics(Vector3.Zero));
        var entity = frame.Create();
        var capsule = Body.Capsule(Vector3.Zero, 0.25f, 0.5f);
        Throws<ArgumentOutOfRangeException>(() => physics.Add(entity, Body.Sphere(Vector3.Zero, -1)));
        Throws<ArgumentException>(() => physics.Add(entity, capsule with { Rotation = default }));
        Throws<ArgumentOutOfRangeException>(() => physics.Add(entity, capsule with { Friction = float.NaN }));
        Throws<ArgumentOutOfRangeException>(() => physics.Add(entity, capsule with { Restitution = -1 }));
        Throws<ArgumentOutOfRangeException>(() => physics.Add(entity, capsule with { Density = 0 }));
        Check(!physics.Has(entity));
        physics.Add(entity, capsule);
        Check(physics.Has(entity) && physics.Read(entity).Enabled);
        Throws<InvalidOperationException>(() => physics.Add(entity, capsule));
        Throws<ArgumentOutOfRangeException>(() => physics.Step(0));
        Throws<ArgumentOutOfRangeException>(() => physics.Step(substeps: 129));
        Throws<ArgumentOutOfRangeException>(() => physics.Raycast(Vector3.Zero, Vector3.Zero, out _));
        Throws<ArgumentOutOfRangeException>(() => physics.SetVelocity(entity, new Vector3(float.NegativeInfinity)));
        physics.SetAwake(entity, false);
        Check(!physics.Read(entity).Awake);
        physics.SetAwake(entity, true);
        physics.ApplyImpulse(entity, Vector3.UnitX);
        physics.ApplyForce(entity, Vector3.UnitZ);
        physics.Step();
        Check(physics.Read(entity).LinearVelocity is { X: > 0, Z: > 0 });
        var rotation = new Quaternion(0, 0, 1, 0);
        physics.SetVelocity(entity, Vector3.UnitZ, Vector3.UnitY);
        physics.SetPose(entity, Vector3.UnitX, rotation);
        var state = physics.Read(entity);
        Check(state.Position == Vector3.UnitX && state.Rotation == rotation);
        Check(state.LinearVelocity == Vector3.UnitZ && state.AngularVelocity == Vector3.UnitY);
        Check(physics.Remove(entity) && !physics.Remove(entity) && !physics.Has(entity));
        Throws<InvalidOperationException>(() => physics.Read(entity));
        physics.Add(entity, capsule);
        frame.Destroy(entity);
        Throws<InvalidOperationException>(() => physics.Add(entity, capsule));
        Check(!physics.Has(entity));

        using var noPhysics = new OwnedFrame();
        noPhysics.CopyTo(frame);
        Throws<ObjectDisposedException>(() => physics.Step());
        Throws<InvalidOperationException>(() => frame.Physics());
    }

    private static void PendingExit(bool sensor, bool visitor) {
        using var frame = new OwnedFrame();
        using var before = new OwnedFrame();
        using var after = new OwnedFrame();
        using var fresh = new OwnedFrame();
        var physics = frame.EnablePhysics(Vector3.Zero);
        var a = frame.Create();
        var b = frame.Create();
        var fixedBody = Body.Sphere(Vector3.Zero, 0.5f, Motion.Static) with { IsSensor = sensor };
        var movingBody = Body.Sphere(new Vector3(0.995f, 0, 0), 0.5f);
        physics.Add(a, fixedBody);
        physics.Add(b, movingBody);
        physics.Step();
        var enter = new PhysicsEvent(a, b, sensor, ContactPhase.Enter);
        Check(physics.Events.SequenceEqual([enter]));
        frame.CopyTo(before);

        void Replace() {
            var old = visitor ? b : a;
            frame.Destroy(old);
            var replacement = frame.Create();
            Check(replacement.Index == old.Index && replacement.Generation != old.Generation);
            physics.Add(replacement, visitor ? movingBody : fixedBody);
        }

        Replace();
        physics.Step();
        before.CopyTo(frame);
        Check(physics.Events.IsEmpty);
        physics.Step();
        Check(physics.Events.SequenceEqual([enter with { Phase = ContactPhase.Stay }]));

        // Save after destruction and before either the old exit or the replacement enter is delivered.
        before.CopyTo(frame);
        Replace();
        frame.CopyTo(after);
        after.CopyTo(fresh);
        var next = visitor
            ? enter with { B = new Entity(b.Index, b.Generation + 1) }
            : enter with { A = new Entity(a.Index, a.Generation + 1) };
        PhysicsEvent[] expected = [enter with { Phase = ContactPhase.Exit }, next];
        physics.Step();
        Check(physics.Events.SequenceEqual(expected));
        physics.Step();
        after.CopyTo(frame);
        after.Dispose();
        physics.Step();
        fresh.Physics().Step();
        Check(physics.Events.SequenceEqual(expected) && fresh.Physics().Events.SequenceEqual(expected));
    }

    private static void TerrainLifetime() {
        using var frame = new OwnedFrame();
        using var original = new OwnedFrame();
        using var pending = new OwnedFrame();
        using var fresh = new OwnedFrame();
        var world = frame.EnablePhysics(-Vector3.UnitY * 10);
        var floor = frame.Create();
        var ball = frame.Create();
        Vector3[] vertices = [new(-2, 0, -2), new(-2, 0, 2), new(2, 0, -2), new(2, 0, 2)];
        int[] triangles = [0, 1, 2, 2, 1, 3];
        Throws<ArgumentException>(() => world.Add(floor, new Terrain(vertices, [0, 1])));
        Throws<ArgumentException>(() => world.Add(floor, new Terrain(vertices, [0, 1, 4])));
        Throws<ArgumentException>(() => world.Add(floor, new Terrain(vertices, [0, 0, 0])));
        Check(!world.Has(floor));
        world.Add(floor, new Terrain(vertices, triangles) { Category = 2 });
        world.Add(ball, Body.Sphere(new Vector3(0, 0.495f, 0), 0.5f));
        world.Step();
        var enter = new PhysicsEvent(floor, ball, false, ContactPhase.Enter);
        Check(world.Events.SequenceEqual([enter]));
        frame.CopyTo(original);

        static float Height(PhysicsWorld physics, Entity expected) {
            var origin = new Vector3(0.3f, 2, 0.4f);
            Check(physics.Raycast(origin, -4 * Vector3.UnitY, out var hit, mask: 2) && hit.Entity == expected);
            return hit.Point.Y;
        }

        // Change the source data and replace the surface while a contact is active.
        for (int i = 0; i < vertices.Length; i++) {
            vertices[i].Y = -1;
        }
        Check(MathF.Abs(Height(world, floor)) < 0.001f);
        Check(world.Remove(floor));
        world.Add(floor, new Terrain(vertices, triangles) { Category = 2 });
        Check(MathF.Abs(Height(world, floor) + 1) < 0.001f);
        frame.CopyTo(pending);
        pending.CopyTo(fresh);
        pending.Dispose();
        original.CopyTo(frame);
        original.Dispose();
        Check(MathF.Abs(Height(world, floor)) < 0.001f);
        world.Step();
        Check(world.Events.SequenceEqual([enter with { Phase = ContactPhase.Stay }]));
        frame.Dispose();

        // This checkpoint is now the sole owner of the replacement geometry.
        Check(MathF.Abs(Height(fresh.Physics(), floor) + 1) < 0.001f);
        fresh.Physics().Step();
        Check(fresh.Physics().Events.SequenceEqual([enter with { Phase = ContactPhase.Exit }]));
    }

    private static void Regrab() {
        using var frame = new OwnedFrame();
        using var before = new OwnedFrame();
        using var holding = new OwnedFrame();
        using var fresh = new OwnedFrame();
        var world = frame.EnablePhysics(Vector3.Zero);
        var sensor = frame.Create();
        var item = frame.Create();
        var left = frame.Create();
        var right = frame.Create();
        world.Add(sensor, Body.Sphere(Vector3.Zero, 0.4f, Motion.Static) with { IsSensor = true });
        world.Add(item, Body.Sphere(Vector3.Zero, 0.15f));
        world.Add(left, Body.Sphere(-Vector3.UnitX, 0.1f, Motion.Kinematic));
        world.Add(right, Body.Sphere(Vector3.UnitX, 0.1f, Motion.Kinematic));
        world.Step();
        Check(world.Events.SequenceEqual([new PhysicsEvent(sensor, item, true, ContactPhase.Enter)]));
        world.SetAwake(item, false);
        frame.CopyTo(before);

        Throws<ArgumentException>(() => world.Weld(item, item));
        Throws<InvalidOperationException>(() => world.Weld(left, right));
        Check(!world.IsValid(default) && !world.Release(default));
        var predicted = world.Weld(right, item);
        Check(world.IsValid(predicted));
        world.SetVelocity(right, Vector3.UnitX * 6);
        world.Step();
        before.CopyTo(frame);
        Check(!world.IsValid(predicted) && !world.Read(item).Awake);

        var original = world.Weld(left, item);
        frame.Add(item, original);
        world.Step();
        Check(world.Read(item).Awake && world.IsValid(original));
        Check(world.Release(original));
        var replacement = world.Weld(right, item);
        frame.Edit<WeldJoint>(item) = replacement;
        Check(!world.Release(original) && world.IsValid(replacement));
        world.SetVelocity(right, Vector3.UnitX * 6);
        frame.CopyTo(holding);
        holding.CopyTo(fresh);

        // Destroy each end in separate timelines. Neither stale joint can release a replacement.
        frame.Destroy(right);
        Check(!world.IsValid(replacement) && !world.Release(replacement));
        var reused = frame.Create();
        Check(reused.Index == right.Index && reused != right);
        world.Add(reused, Body.Sphere(Vector3.UnitX, 0.1f, Motion.Kinematic));
        var wrong = world.Weld(reused, item);
        Check(!world.Release(replacement) && world.IsValid(wrong));
        world.Step();
        holding.CopyTo(frame);
        holding.Dispose();
        Check(!world.IsValid(wrong) && world.IsValid(frame.Read<WeldJoint>(item)));
        Check(fresh.Physics().IsValid(fresh.Read<WeldJoint>(item)));

        int exits = 0;
        for (int tick = 0; tick < 10; tick++) {
            world.Step();
            fresh.Physics().Step();
            Check(world.Read(item) == fresh.Physics().Read(item));
            Check(world.Events.SequenceEqual(fresh.Physics().Events));
            foreach (var contact in world.Events) {
                if (contact == new PhysicsEvent(sensor, item, true, ContactPhase.Exit)) {
                    exits++;
                }
            }
        }
        Check(exits == 1 && world.Read(item).Position.X > 0.8f);
        frame.Destroy(item);
        Check(!world.IsValid(replacement) && !world.Release(replacement));
        Check(fresh.Physics().Release(replacement) && !fresh.Physics().IsValid(replacement));
    }

    private static void ReusedJointSlot() {
        using var frame = new OwnedFrame();
        using var saved = new OwnedFrame();
        var world = frame.EnablePhysics(Vector3.Zero);
        var a = frame.Create();
        var b = frame.Create();
        world.Add(a, Body.Sphere(Vector3.UnitX, 0.1f, Motion.Static));
        world.Add(b, Body.Sphere(Vector3.Zero, 0.1f));
        var first = world.Weld(a, b);
        Check(world.Release(first));
        // Reusing the same slot beyond the solver's generation range must not revive the original joint.
        for (int i = 0; i < ushort.MaxValue; i++) {
            Check(world.Release(world.Weld(a, b)));
        }
        var current = world.Weld(a, b);
        Check(!world.IsValid(first) && world.IsValid(current));
        frame.CopyTo(saved);
        Check(world.Release(current));
        saved.CopyTo(frame);
        Check(!world.Release(first) && world.Release(current));
    }
}
