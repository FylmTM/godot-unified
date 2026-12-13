using System.Numerics;
using Unified;
using static Unified.Tests.Assertions;

namespace PhysicsTests;

internal static class JointChecks {
    public static void Run() {
        Regrab();
        ReusedJointSlot();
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
