using System.Numerics;
using Unified;
using static Unified.Tests.Assertions;

namespace PhysicsTests;

internal static class BodyChecks {
    public static void Run() {
        WorldLifetime();
        SleepAfterRestore();
        FixedMovement();
        PoseFields();
        PlaneMotion();
        BodyLifecycle();
        foreach (bool sensor in new[] { false, true }) {
            foreach (bool visitor in new[] { false, true }) {
                PendingExit(sensor, visitor);
            }
        }
    }

    private static void SleepAfterRestore() {
        using var source = new OwnedFrame();
        using var copy = new OwnedFrame();
        var world = source.EnablePhysics(Vector3.Zero);
        Entity last = default;
        for (int i = 0; i < 16; i++) {
            last = source.Create();
            world.Add(last, Body.Sphere(new Vector3(i, 0, 0), 0.1f));
            world.SetVelocity(last, Vector3.UnitZ);
        }
        world.Step();
        source.CopyTo(copy);
        var restored = copy.Physics();
        restored.SetAwake(last, false);
        world.SetAwake(last, false);
        Check(!restored.Read(last).Awake && source.MatchDigest() == copy.MatchDigest());
        world.Step();
        restored.Step();
        Check(source.MatchDigest() == copy.MatchDigest());
    }

    private static void PoseFields() {
        using var frame = new OwnedFrame();
        var entity = frame.Create();
        frame.Add<BodyState>(entity);
        ulong original = frame.MatchDigest();
        ref var pose = ref frame.Edit<BodyState>(entity);
        pose = pose with { AngularVelocity = new Vector3(0, 0, -0f) };
        Check(original != frame.MatchDigest());
        pose = pose with { AngularVelocity = new Vector3(float.NaN, 0, 0) };
        Throws<InvalidOperationException>(() => frame.MatchDigest());
    }

    // Interpolate the requested displacement in the game. Convert only at the native velocity boundary.
    private static void FixedMovement() {
        const int tickRate = 64;
        const float radius = 0.25f;
        var player = new PlayerRef(1);
        var start = Fix.FromRatio(90, 100);
        var end = Fix.FromRatio(130, 100);
        var progress = Fix.FromRatio(1, 4);
        Match<Entity, bool> Start() => new(
            1,
            frame => {
                var world = frame.Frame.EnablePhysics(Vector3.Zero);
                frame.State = frame.Frame.Create();
                world.Add(frame.State, Body.Sphere(Vector3.Zero, radius));
            },
            frame => {
                var world = frame.Frame.Physics();
                var displacement = frame.Input(player) ? Fix.Lerp(start, end, progress) : start;
                var speed = displacement * tickRate;
                world.SetVelocity(frame.State, new Vector3(speed.ToSingle(), 0, 0));
                world.Step(1f / tickRate, substeps: 1);
                var body = world.Read(frame.State);
                Check(body.Position.X == displacement.ToSingle());
                if (body.Position.X >= 1f) {
                    frame.Emit(frame.State);
                }
            }
        );
        using var onTime = Start();
        using var late = Start();
        var expected = new List<TickEvent<Entity>>();
        var emitted = new List<TickEvent<Entity>>();
        var confirmed = new List<TickEvent<Entity>>();
        onTime.Session.Events<Entity>().Confirmed += expected.Add;
        late.Session.Events<Entity>().Emitted += emitted.Add;
        late.Session.Events<Entity>().Confirmed += confirmed.Add;
        onTime.Session.Submit(1, 0, true);
        Check(onTime.Session.Advance() && late.Session.Advance());
        Check(expected.Count == 1 && emitted.Count == 0 && confirmed.Count == 0);
        late.Session.Submit(1, 0, true);
        late.Session.Reconcile();
        Check(late.Session.ReplayedTicks == 1 && emitted.SequenceEqual(expected) && confirmed.SequenceEqual(expected));
        Check(confirmed[0].Value == late.Verified);
    }

    private static void WorldLifetime() {
        PhysicsWorld missing = default;
        Throws<InvalidOperationException>(() => missing.Step());
        Throws<InvalidOperationException>(() => missing.Add(default, Body.Sphere(Vector3.Zero, 1)));
        Throws<ArgumentNullException>(() => PhysicsExtensions.Physics(null!));

        Frame saved = null!;
        PhysicsWorld previous = default;
        using var session = new Session<int>(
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

    private static void PlaneMotion() {
        using var frame = new OwnedFrame();
        using var saved = new OwnedFrame();
        using var fresh = new OwnedFrame();
        var world = frame.EnablePhysics(-10 * Vector3.UnitY);
        var e = frame.Create();
        var sphere = Body.Sphere(Vector3.UnitY, 0.5f);
        Throws<ArgumentOutOfRangeException>(() => world.Add(e, sphere with { Locks = (MotionLocks)64 }));
        world.Add(e, sphere with { Locks = MotionLocks.PlaneXZ });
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
        Check(world.Remove(e));
        world.Add(e, sphere with { Locks = MotionLocks.PlaneXY });
        world.SetVelocity(e, new Vector3(1, 2, 3), new Vector3(1, 2, 3));
        world.Step();
        var planar = world.Read(e);
        Check(planar.Position is { X: > 0, Y: > 1, Z: 0 } && planar.AngularVelocity == new Vector3(0, 0, 3));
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
        Check(frame.MatchDigest() == after.MatchDigest() && frame.MatchDigest() == fresh.MatchDigest());
        var next = visitor
            ? enter with { B = new Entity(b.Index, b.Generation + 1) }
            : enter with { A = new Entity(a.Index, a.Generation + 1) };
        PhysicsEvent[] expected = [enter with { Phase = ContactPhase.Exit }, next];
        physics.Step();
        Check(physics.Events.SequenceEqual(expected));
        physics.Step();
        after.CopyTo(frame);
        Check(frame.MatchDigest() == after.MatchDigest());
        after.Dispose();
        physics.Step();
        fresh.Physics().Step();
        Check(physics.Events.SequenceEqual(expected) && fresh.Physics().Events.SequenceEqual(expected));
        Check(frame.MatchDigest() == fresh.MatchDigest());
    }
}
