using System.Numerics;
using Unified;
using static Unified.Tests.Assertions;

namespace PhysicsTests;

internal static class ConstraintChecks {
    public static void Run() {
        Motors();
        PairFilter();
        Tumble();
    }

    private static void Motors() {
        using var frame = new OwnedFrame();
        using var copy = new OwnedFrame();
        var world = frame.EnablePhysics(Vector3.Zero);
        var fixedPoint = frame.Create();
        var door = frame.Create();
        var lift = frame.Create();
        var weight = frame.Create();
        world.Add(fixedPoint, Body.Sphere(Vector3.Zero, 0.1f, Motion.Static));
        world.Add(door, Body.Box(Vector3.UnitX, new(1, 0.5f, 0.1f)));
        world.Add(lift, Body.Box(-3 * Vector3.UnitX, new(0.5f)));
        world.Add(weight, Body.Sphere(new(0, 0, 4), 0.4f));
        var hinge = world.Hinge(fixedPoint, door, Vector3.Zero, Vector3.UnitY, new JointLimits(0, 1));
        var slider = world.Slider(fixedPoint, lift, new(-3, 0, 0), Vector3.UnitY, new JointLimits(-1, 2));
        var rope = world.Distance(fixedPoint, weight, Vector3.Zero, new(0, 0, 4), 3, new JointSpring(4));
        Throws<ArgumentException>(() => world.Slider(door, door, default, Vector3.UnitX));
        Throws<ArgumentOutOfRangeException>(() => world.Hinge(door, lift, default, default));
        Throws<ArgumentOutOfRangeException>(() => world.Socket(door, lift, default, Vector3.UnitY, swing: 2));
        Throws<ArgumentOutOfRangeException>(() => world.Hinge(door, lift, default, Vector3.UnitY, new JointLimits(2, 1)));
        Throws<InvalidOperationException>(() => world.Drive(rope, 1, 1));
        ulong stopped = frame.MatchDigest();
        world.Drive(hinge, 2, 30);
        Check(frame.MatchDigest() != stopped);
        world.Drive(slider, 4, 100);
        for (int tick = 0; tick < 16; tick++) {
            world.Step();
        }
        frame.CopyTo(copy);
        var restored = copy.Physics();
        for (int tick = 0; tick < 64; tick++) {
            world.Step();
            restored.Step();
            Check(frame.MatchDigest() == copy.MatchDigest());
        }
        Check(world.Travel(hinge) is > 0.98f and < 1.02f);
        Check(world.Travel(slider) is > 1.98f and < 2.02f);
        Check(world.Travel(rope) is > 2.98f and < 3.02f);
        Check(world.ReadLoad(hinge).Torque > 0 && world.ReadLoad(slider).Force > 0);
        world.Drive(hinge, -2, 30);
        world.Drive(slider, 0, 0);
        for (int i = 0; i < 16; i++) {
            world.Step();
        }
        Check(world.Travel(hinge) < 0.8f);
        Check(world.Release(rope));
        Throws<InvalidOperationException>(() => world.Travel(rope));
        frame.Destroy(fixedPoint);
        Check(!world.IsValid(slider) && !world.IsValid(hinge));
    }

    private static void PairFilter() {
        using var frame = new OwnedFrame();
        var world = frame.EnablePhysics(Vector3.Zero);
        var a = frame.Create();
        var b = frame.Create();
        world.Add(a, Body.Sphere(Vector3.Zero, 1));
        world.Add(b, Body.Sphere(Vector3.UnitX, 1));
        var filter = world.IgnoreCollision(a, b);
        world.Step();
        Check(world.Events.Length == 0 && world.IsValid(filter));
        Check(world.Release(filter));
        world.Step();
        Check(world.Events.Length == 1 && world.Events[0].Phase == ContactPhase.Enter);
    }

    private static void Tumble() {
        using var frame = new OwnedFrame();
        using var copy = new OwnedFrame();
        var world = frame.EnablePhysics(new Vector3(0, -10, 0), workerCount: 4);
        world.Add(frame.Create(), Body.Box(new(0, -0.5f, 0), new(10, 0.5f, 10), Motion.Static));
        var doll = Ragdoll.Spawn(frame, Vector3.UnitY, new Vector3(1, 0, 0));
        world.ApplyImpulse(doll.Chest, new Vector3(0, 0, 15));
        for (int i = 0; i < 30; i++) {
            world.Step();
        }
        frame.CopyTo(copy);
        var restored = copy.Physics();
        for (int i = 0; i < 96; i++) {
            world.Step();
            restored.Step();
            Check(frame.MatchDigest() == copy.MatchDigest());
        }
        var head = world.Read(doll.Head).Position;
        var chest = world.Read(doll.Chest).Position;
        Check(head.Y is > 0.1f and < 1 && Vector3.Distance(head, chest) < 0.45f);
        Console.WriteLine($"Articulated body {frame.MatchDigest():x16}.");
        var forward = new Vector3(0, 0, 3);
        doll.SetVelocity(world, forward, Vector3.UnitX);
        Check(world.Read(doll.Hips).LinearVelocity == forward);
        Check(world.Read(doll.Head).LinearVelocity == world.VelocityAt(doll.Hips, head));
        Check(world.Read(doll.RightShin).AngularVelocity == Vector3.UnitX);
        world.SetEnabled(doll.RightShin, false);
        Throws<InvalidOperationException>(() => doll.SetVelocity(world, Vector3.Zero));
        Check(world.Read(doll.Hips).LinearVelocity == forward);
        doll.Destroy(frame);
        Check(frame.Count == 1);
        world.Step();
    }
}
