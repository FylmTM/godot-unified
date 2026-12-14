using System.Numerics;

namespace Unified;

/// <summary>Limp characters retain dynamics without steering. Dormant characters are stationary solid obstacles.</summary>
public enum CharacterMode { Active, Limp, Dormant }

/// <summary>Store this alongside the player in rollback state. Ground and Jumped describe the last Move.</summary>
public struct CharacterState {
    public Entity Body { get; internal set; }
    public Entity Ground { get; internal set; }
    public CharacterMode Mode { get; internal set; }
    public int Teleports { get; internal set; }
    public bool Grounded => Ground != default;
    public bool Jumped { get; internal set; }
    internal int Grace;
    internal int Buffer;
}

/// <summary>Y-up dynamic capsule. Share one immutable set of tuning values among characters.</summary>
public sealed record CharacterMotor {
    public float Radius { get; init; } = 0.35f;
    public float Height { get; init; } = 1.8f;
    public float Density { get; init; } = 100;
    public float Speed { get; init; } = 5;
    public float GroundAcceleration { get; init; } = 35;
    public float AirAcceleration { get; init; } = 8;
    public float JumpSpeed { get; init; } = 5;
    /// <summary>Maximum rise of a static stair tread in metres. Zero disables assisted stepping.</summary>
    public float StepHeight { get; init; }
    public float GroundDistance { get; init; } = 0.06f;
    public float MinimumGroundNormalY { get; init; } = 0.7f;
    public int CoyoteTicks { get; init; } = 4;
    public int JumpBufferTicks { get; init; } = 4;
    public ulong Category { get; init; } = 1;
    public ulong Mask { get; init; } = ulong.MaxValue;

    /// <summary>Create an upright body with the bottom of the capsule at feet.</summary>
    public CharacterState Spawn(PhysicsWorld physics, Entity entity, Vector3 feet) {
        Validate();
        const MotionLocks upright = MotionLocks.AngularX | MotionLocks.AngularY | MotionLocks.AngularZ;
        var center = feet + new Vector3(0, Height / 2, 0);
        var capsule = Body.Capsule(center, Radius, Height / 2 - Radius);
        physics.Add(entity, capsule with { Locks = upright, Density = Density, Friction = 0, Category = Category, Mask = Mask });
        return new CharacterState { Body = entity };
    }

    /// <summary>Stop driving a carried character, park an idle guard, or return to player control. Clear buffered input.</summary>
    public void SetMode(PhysicsWorld physics, ref CharacterState character, CharacterMode mode) {
        if (!Enum.IsDefined(mode)) {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }
        if (mode == character.Mode) {
            return;
        }
        var body = character.Body;
        if (!physics.Read(body).Enabled) {
            throw new InvalidOperationException("Enable the character before changing mode.");
        }
        if (mode == CharacterMode.Dormant) {
            physics.Park(body);
        } else if (character.Mode == CharacterMode.Dormant) {
            physics.SetMotion(body, Motion.Dynamic);
        }
        character = new CharacterState { Body = body, Mode = mode, Teleports = character.Teleports };
    }

    /// <summary>Place the feet at the destination and discard previous velocity, ground, jump grace and buffered input.</summary>
    public void Teleport(PhysicsWorld physics, ref CharacterState character, Vector3 feet) {
        Validate();
        var body = character.Body;
        if (!physics.Read(body).Enabled) {
            throw new InvalidOperationException("Enable the character before teleporting.");
        }
        physics.SetPose(body, feet + new Vector3(0, Height / 2, 0), Quaternion.Identity);
        physics.SetVelocity(body, Vector3.Zero);
        if (character.Mode != CharacterMode.Dormant) {
            physics.SetAwake(body, true);
        }
        character = new CharacterState { Body = body, Mode = character.Mode, Teleports = unchecked(character.Teleports + 1) };
    }

    /// <summary>Set world velocity and leave the support. A launch pad or portal cannot spend the old jump grace.</summary>
    public void Launch(PhysicsWorld physics, ref CharacterState character, Vector3 velocity) {
        if (character.Mode == CharacterMode.Dormant) {
            throw new InvalidOperationException("Wake the character before launching.");
        }
        physics.SetVelocity(character.Body, velocity);
        character = new CharacterState { Body = character.Body, Mode = character.Mode, Teleports = character.Teleports };
    }

    /// <summary>Call once before Step. Move in XZ with a unit stick and pass a jump press for one tick.</summary>
    public void Move(
        PhysicsWorld physics,
        ref CharacterState character,
        Fix2 stick,
        bool jump,
        float deltaTime = 1f / 64
    ) {
        Validate();
        if (!float.IsFinite(deltaTime) || deltaTime <= 0) {
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        }
        if (character.Mode != CharacterMode.Active) {
            return;
        }
        var pose = physics.Read(character.Body);
        if (!pose.Enabled) {
            throw new InvalidOperationException("Enable the character before moving it.");
        }

        // Sweep from above the lower cap. Shrink slightly to clear a wall the character is sliding along.
        float inset = Radius * 0.05f;
        float lift = Radius * 0.25f;
        var origin = pose.Position + new Vector3(0, Radius - Height / 2 + lift, 0);
        var down = new Vector3(0, -(lift + inset + GroundDistance), 0);
        bool supported = physics.SphereCast(origin, Radius - inset, down, out var hit, Mask, false, character.Body, Category)
            && hit.Normal.Y >= MinimumGroundNormalY;
        bool onTread = StepHeight > 0 && OnTread(physics, character, pose, inset, ref hit);
        supported |= onTread;
        var surface = supported ? physics.VelocityAt(hit.Entity, hit.Point) : Vector3.Zero;
        var velocity = pose.LinearVelocity;
        var relative = velocity - surface;
        // A rising character can still be within probe distance for another tick.
        const float separationSpeed = 0.25f;
        float separation = relative.X * hit.Normal.X + relative.Y * hit.Normal.Y + relative.Z * hit.Normal.Z;
        if (supported && separation > separationSpeed) {
            supported = false;
            surface = Vector3.Zero;
        }

        bool launch = (jump || character.Buffer > 0) && (supported || character.Grace > 0);
        character.Jumped = launch;
        character.Ground = supported && !launch ? hit.Entity : default;
        character.Grace = launch ? 0 : supported ? CoyoteTicks : Math.Max(character.Grace - 1, 0);
        character.Buffer = launch ? 0 : jump ? JumpBufferTicks : Math.Max(character.Buffer - 1, 0);

        var input = stick.IsWithin(Fix2.Zero, Fix.One) ? stick : stick.Normalized();
        float dx = surface.X + input.X.ToSingle() * Speed - velocity.X;
        float dz = surface.Z + input.Y.ToSingle() * Speed - velocity.Z;
        float limit = (supported ? GroundAcceleration : AirAcceleration) * deltaTime;
        // Keep the reduction order explicit. A vector length can round differently with different SIMD widths.
        float change = MathF.Sqrt(dx * dx + dz * dz);
        float fraction = change > limit ? limit / change : 1;
        velocity.X += dx * fraction;
        velocity.Z += dz * fraction;
        if (launch) {
            velocity.Y = surface.Y + JumpSpeed;
        } else if (supported) {
            float rise = (velocity.X - surface.X) * hit.Normal.X + (velocity.Z - surface.Z) * hit.Normal.Z;
            velocity.Y = surface.Y - rise / hit.Normal.Y;
            if (onTread) {
                velocity.Y += (hit.Point.Y + inset - (pose.Position.Y - Height / 2)) / deltaTime;
            }
            if (StepHeight > 0 && stick != Fix2.Zero) {
                var travel = new Vector3(velocity.X, 0, velocity.Z) * deltaTime;
                if (TryStep(physics, ref character, pose, hit.Point.Y, travel, inset)) {
                    velocity.Y = 0;
                }
            }
        }
        physics.SetVelocity(character.Body, velocity);
    }

    // Until the center reaches a new tread, the rounded lower cap can see the edge as a steep ramp.
    // Keep supporting the leading foot only while the same static tread remains within reach.
    private bool OnTread(PhysicsWorld physics, in CharacterState character, BodyState pose, float inset, ref RayHit hit) {
        const float flatNormalY = 0.999f;
        if (!character.Grounded || hit.Normal.Y >= flatNormalY) {
            return false;
        }
        var velocity = pose.LinearVelocity;
        float speed = MathF.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z);
        if (speed == 0) {
            return false;
        }
        var forward = new Vector3(velocity.X / speed, 0, velocity.Z / speed);
        float feet = pose.Position.Y - Height / 2;
        var origin = hit.Entity == character.Ground
            ? hit.Point + forward * inset
            : pose.Position + forward * (Radius + inset);
        origin.Y = feet + inset;
        if (!physics.Raycast(origin, Vector3.UnitY * (-3 * inset), out var tread, Mask, false, character.Body, Category)
            || tread.Entity != character.Ground || tread.Normal.Y < Math.Max(flatNormalY, MinimumGroundNormalY)
            || physics.MotionOf(tread.Entity) != Motion.Static) {
            return false;
        }
        hit = tread;
        return true;
    }

    private bool TryStep(
        PhysicsWorld physics,
        ref CharacterState character,
        BodyState pose,
        float groundY,
        Vector3 travel,
        float inset
    ) {
        var body = character.Body;
        float length = MathF.Sqrt(travel.X * travel.X + travel.Z * travel.Z);
        if (length == 0) {
            return false;
        }
        // Look only as far as the next footfall. A smaller cap clears the floor and detects a riser even at rest against it.
        var margin = travel * (inset / length);
        float halfSegment = Height / 2 - Radius;
        var ankle = pose.Position - Vector3.UnitY * halfSegment;
        if (!physics.SphereCast(ankle, Radius - inset, travel + 2 * margin, out var face, Mask, false, body, Category)
            || face.Normal.Y >= MinimumGroundNormalY || physics.MotionOf(face.Entity) != Motion.Static) {
            return false;
        }

        // Probe just inside the lip. Limit the rise from the supporting surface, independent of solver penetration.
        var above = face.Point + margin;
        above.Y = groundY + StepHeight + inset;
        var down = new Vector3(0, -StepHeight - inset, 0);
        if (!physics.Raycast(above, down, out var tread, Mask, false, body, Category)
            || tread.Entity != face.Entity || tread.Normal.Y < MinimumGroundNormalY || tread.Point.Y > groundY + StepHeight) {
            return false;
        }
        float rise = tread.Point.Y - (pose.Position.Y - Height / 2);
        if (rise <= inset) {
            return false;
        }

        // Sweep the head through the ascent. A separate occupancy test covers initial overlaps ignored by casts.
        // Keep one inset above the corner until the center crosses it, so contacts cannot kick the capsule into the air.
        var lift = Vector3.UnitY * (rise + inset);
        var head = pose.Position + Vector3.UnitY * halfSegment;
        var toLip = new Vector3(above.X - head.X, 0, above.Z - head.Z);
        var raised = Body.Capsule(pose.Position + lift, Radius, halfSegment) with { Category = Category, Mask = Mask };
        if (physics.SphereCast(head, Radius, lift, out _, Mask, false, body, Category)
            || toLip == Vector3.Zero || physics.SphereCast(head + lift, Radius, toLip, out _, Mask, false, body, Category)
            || !physics.TryOverlap(raised, [], out _, false, body)
            || physics.ShapeCast(raised, travel, out _, false, body)) {
            return false;
        }
        // Leave all horizontal motion to the solver so thin walls and triggers behave as on level ground.
        physics.SetPose(body, raised.Position, pose.Rotation);
        character.Ground = tread.Entity;
        return true;
    }

    private void Validate() {
        static bool Positive(float value) => float.IsFinite(value) && value > 0;
        static bool Nonnegative(float value) => float.IsFinite(value) && value >= 0;
        if (!Positive(Radius) || !Positive(Height) || Height / 2 - Radius <= 0.0025f || !Positive(Density) ||
            !Nonnegative(Speed) || !Nonnegative(GroundAcceleration) || !Nonnegative(AirAcceleration) || !Positive(JumpSpeed) ||
            !Nonnegative(StepHeight) || !Positive(GroundDistance) || MinimumGroundNormalY is not (> 0 and <= 1) ||
            CoyoteTicks < 0 || JumpBufferTicks < 0) {
            throw new ArgumentException("Expected a valid capsule and ground probe, nonnegative speed, step height and jump windows.");
        }
    }
}
