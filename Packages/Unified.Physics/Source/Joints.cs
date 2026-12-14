using System.Numerics;

namespace Unified;

public readonly partial struct PhysicsWorld {
    /// <summary>Maintain the current relative pose starting at the next step.</summary>
    public Joint Weld(Entity a, Entity b) => Connect(a, b, Native.Constraint.Weld);

    /// <summary>Suppress collisions between two bodies until this joint is released.</summary>
    public Joint IgnoreCollision(Entity a, Entity b) => Connect(a, b, Native.Constraint.Filter);

    /// <summary>Rotate about a world axis through the pivot. Angular limits are radians relative to the starting pose.</summary>
    public Joint Hinge(Entity a, Entity b, Vector3 pivot, Vector3 axis, JointLimits? limits = null, JointSpring spring = default) =>
        Connect(a, b, Native.Constraint.Hinge, pivot, axis, limits, spring);

    /// <summary>Slide along a world axis, keeping the relative rotation fixed. Travel starts at zero metres.</summary>
    public Joint Slider(Entity a, Entity b, Vector3 pivot, Vector3 axis, JointLimits? limits = null, JointSpring spring = default) =>
        Connect(a, b, Native.Constraint.Slider, pivot, axis, limits, spring);

    /// <summary>Share a world pivot with optional twist limits and swing cone half angle in radians.</summary>
    public Joint Socket(
        Entity a,
        Entity b,
        Vector3 pivot,
        Vector3 axis,
        float? swing = null,
        JointLimits? twist = null,
        JointSpring spring = default
    ) {
        if (swing.HasValue && swing.Value is not (>= 0 and <= MathF.PI / 2)) {
            throw new ArgumentOutOfRangeException(nameof(swing));
        }
        return Connect(a, b, Native.Constraint.Socket, pivot, axis, twist, spring, swing: swing ?? -1);
    }

    /// <summary>Hold two world points at the chosen separation. A positive spring frequency allows extension and compression.</summary>
    public Joint Distance(Entity a, Entity b, Vector3 anchorA, Vector3 anchorB, float length, JointSpring spring = default) {
        if (!float.IsFinite(length) || length <= 0) {
            throw new ArgumentOutOfRangeException(nameof(length));
        }
        return Connect(a, b, Native.Constraint.Distance, anchorA, anchorB, spring: spring, length: length);
    }

    private Joint Connect(
        Entity a,
        Entity b,
        Native.Constraint kind,
        Vector3 pivot = default,
        Vector3 axis = default,
        JointLimits? limits = null,
        JointSpring spring = default,
        float length = 0,
        float swing = -1
    ) {
        if (a == b) {
            throw new ArgumentException("Cannot connect a body to itself.", nameof(b));
        }
        Validate(pivot);
        Validate(axis);
        if (kind is Native.Constraint.Hinge or Native.Constraint.Slider or Native.Constraint.Socket) {
            float squared = axis.X * axis.X + axis.Y * axis.Y + axis.Z * axis.Z;
            if (!float.IsFinite(squared) || squared < 1e-10f) {
                throw new ArgumentOutOfRangeException(nameof(axis));
            }
        }
        var range = limits.GetValueOrDefault();
        const float bound = 0.99f * MathF.PI;
        if (!float.IsFinite(range.Lower) || !float.IsFinite(range.Upper) || range.Lower > range.Upper ||
            kind != Native.Constraint.Slider && (range.Lower < -bound || range.Upper > bound)) {
            throw new ArgumentOutOfRangeException(nameof(limits));
        }
        if (!float.IsFinite(spring.Hertz) || spring.Hertz < 0 || !float.IsFinite(spring.DampingRatio) || spring.DampingRatio < 0) {
            throw new ArgumentOutOfRangeException(nameof(spring));
        }
        var definition = new Native.JointDefinition(
            kind,
            limits.HasValue ? 1 : 0,
            pivot,
            axis,
            range.Lower,
            range.Upper,
            length,
            swing,
            spring.Hertz,
            spring.DampingRatio
        );
        ulong id = Native.Joint(State.Edit(), Id(a), Id(b), definition);
        if (id == 0) {
            throw new InvalidOperationException($"Failed to create {kind} for {a} and {b}. Expected enabled bodies, at least one dynamic.");
        }
        return new Joint(a, b, id);
    }

    public bool IsValid(Joint joint) {
        var state = State;
        return _frame.TryRead<BodyHandle>(joint.A, out var a) && _frame.TryRead<BodyHandle>(joint.B, out var b) &&
            Native.IsValid(state.Read(), joint.Id, a.Id, b.Id) != 0;
    }

    public bool Release(Joint joint) => IsValid(joint) && Native.Release(State.Edit(), joint.Id) != 0;

    /// <summary>Drive a hinge in radians/s or a slider in m/s. Cap torque or force at maximum. Zero disables the motor.</summary>
    public void Drive(Joint joint, float speed, float maximum) {
        if (!float.IsFinite(speed)) {
            throw new ArgumentOutOfRangeException(nameof(speed));
        }
        if (!float.IsFinite(maximum) || maximum < 0) {
            throw new ArgumentOutOfRangeException(nameof(maximum));
        }
        if (!IsValid(joint) || Native.Drive(State.Edit(), joint.Id, speed, maximum) == 0) {
            throw new InvalidOperationException("Drive needs a live hinge or slider.");
        }
    }

    /// <summary>Current hinge angle in radians, slider travel or distance joint length in metres.</summary>
    public float Travel(Joint joint) {
        if (!IsValid(joint) || Native.Travel(State.Read(), joint.Id, out float value) == 0) {
            throw new InvalidOperationException("Travel needs a live hinge, slider or distance joint.");
        }
        return value;
    }

    /// <summary>Reaction magnitudes from the most recent solve, in newtons and newton metres.</summary>
    public (float Force, float Torque) ReadLoad(Joint joint) {
        if (!IsValid(joint) || Native.JointLoad(State.Read(), joint.Id, out float force, out float torque) == 0) {
            throw new InvalidOperationException($"Cannot read joint load for {joint.A} and {joint.B}.");
        }
        return (force, torque);
    }
}
