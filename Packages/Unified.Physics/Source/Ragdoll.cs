using System.Numerics;

namespace Unified;

/// <summary>A human-scale articulated body. Keep these entity references in rollback state. Each bone is an ordinary body.</summary>
public readonly record struct Ragdoll(
    Entity Hips,
    Entity Chest,
    Entity Head,
    Entity LeftArm,
    Entity LeftForearm,
    Entity RightArm,
    Entity RightForearm,
    Entity LeftThigh,
    Entity LeftShin,
    Entity RightThigh,
    Entity RightShin
) {
    /// <summary>Start upright, facing negative Z, at the feet of a 1.82 metre character.</summary>
    public static Ragdoll Spawn(Frame frame, Vector3 feet, Vector3 velocity = default, ulong category = 1, ulong mask = ulong.MaxValue) {
        PhysicsWorld.Validate(feet);
        PhysicsWorld.Validate(velocity);
        var world = frame.Physics();
        const float density = 360;
        const float hip = 0.85f, knee = 0.44f, shoulder = 1.47f, elbow = 1.14f;
        var spring = new JointSpring(1.25f, 0.7f);

        Vector3 Point(float x, float y) => new(feet.X + x, feet.Y + y, feet.Z);

        Entity Bone(Body shape) {
            var entity = frame.Create();
            world.Add(entity, shape with { Density = density, Category = category, Mask = mask });
            world.SetVelocity(entity, velocity);
            return entity;
        }

        var hips = Bone(Body.Box(Point(0, 0.94f), new Vector3(0.165f, 0.09f, 0.105f)));
        var chest = Bone(Body.Capsule(Point(0, 1.285f), 0.145f, 0.115f));
        var head = Bone(Body.Sphere(Point(0, 1.685f), 0.135f));
        world.Socket(hips, chest, Point(0, 1.03f), Vector3.UnitY, 0.5f, new JointLimits(-0.45f, 0.45f), spring);
        world.Socket(chest, head, Point(0, 1.55f), Vector3.UnitY, 0.6f, new JointLimits(-0.6f, 0.6f), spring);

        (Entity, Entity) Arm(float x) {
            var upper = Bone(Body.Capsule(Point(x, 1.315f), 0.061f, 0.114f));
            var lower = Bone(Body.Capsule(Point(x, 0.978f), 0.055f, 0.117f));
            world.Socket(chest, upper, Point(x, shoulder), Vector3.UnitY, 1.45f, new JointLimits(-1.1f, 1.1f), spring);
            world.Hinge(upper, lower, Point(x, elbow), Vector3.UnitX, new JointLimits(0, 2.3f), spring);
            return (upper, lower);
        }

        (Entity, Entity) Leg(float x) {
            var thigh = Bone(Body.Capsule(Point(x, 0.66f), 0.086f, 0.114f));
            var shin = Bone(Body.Capsule(Point(x, 0.22f), 0.078f, 0.142f));
            world.Socket(hips, thigh, Point(x, hip), Vector3.UnitY, 1.25f, new JointLimits(-0.6f, 0.6f), spring);
            world.Hinge(thigh, shin, Point(x, knee), Vector3.UnitX, new JointLimits(-2.2f, 0), spring);
            return (thigh, shin);
        }

        var (leftArm, leftForearm) = Arm(-0.257f);
        var (rightArm, rightForearm) = Arm(0.257f);
        var (leftThigh, leftShin) = Leg(-0.098f);
        var (rightThigh, rightShin) = Leg(0.098f);
        return new Ragdoll(hips, chest, head, leftArm, leftForearm, rightArm, rightForearm, leftThigh, leftShin, rightThigh, rightShin);
    }

    /// <summary>Give every bone the velocity of a single spinning body, measured at the hips.</summary>
    public void SetVelocity(PhysicsWorld physics, Vector3 linear, Vector3 angular = default) {
        ReadOnlySpan<Entity> limbs = [
            Head, Chest, LeftArm, LeftForearm, RightArm, RightForearm, LeftThigh, LeftShin, RightThigh, RightShin
        ];
        foreach (var limb in limbs) {
            if (!physics.Read(limb).Enabled || physics.MotionOf(limb) == Motion.Static) {
                throw new InvalidOperationException($"Cannot move inactive ragdoll bone {limb}.");
            }
        }
        physics.SetVelocity(Hips, linear, angular);
        foreach (var limb in limbs) {
            var velocity = physics.VelocityAt(Hips, physics.Read(limb).Position);
            physics.SetVelocity(limb, velocity, angular);
        }
    }

    /// <summary>Removing each body also releases all attached joints.</summary>
    public void Destroy(Frame frame) {
        frame.Destroy(Head);
        frame.Destroy(LeftForearm);
        frame.Destroy(RightForearm);
        frame.Destroy(LeftShin);
        frame.Destroy(RightShin);
        frame.Destroy(LeftArm);
        frame.Destroy(RightArm);
        frame.Destroy(LeftThigh);
        frame.Destroy(RightThigh);
        frame.Destroy(Chest);
        frame.Destroy(Hips);
    }
}
