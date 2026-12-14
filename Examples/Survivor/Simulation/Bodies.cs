using System.Numerics;
using Unified;

namespace Survivor;

/// <summary>A box on the ground plane: its centre and half size along X and Z.</summary>
public readonly record struct Footprint(Fix2 Center, Fix2 Half);

/// <summary>
/// What the rules read from the baked arena: the pillars enemies walk around, how far the walls' inner faces are
/// from the centre, each slot's start spot and the item markers in scene order. Shared by every checkpoint.
/// </summary>
public sealed class ArenaLevel {
    private readonly LevelMarker[] _items;

    public StaticLevel Source { get; }
    public Footprint[] Pillars { get; }
    public Fix Inner { get; }
    public Fix3[] Spawns { get; }
    public int ItemCount => _items.Length;
    public ulong ContentHash => Source.ContentHash;

    public ArenaLevel(StaticLevel level) {
        Source = level;
        List<Footprint> pillars = [];
        Fix inner = 32;
        foreach (var shape in level.Colliders) {
            if (shape.Category is not (Bodies.Pillar or Bodies.Wall)) {
                continue;
            }
            if (shape.Shape != LevelShape.Box) {
                throw new InvalidDataException($"{shape.Path} must be a box.");
            }
            var box = new Footprint(Fix2Of(shape.Position.X, shape.Position.Z), Fix2Of(shape.Size.X, shape.Size.Z));
            if (shape.Category == Bodies.Pillar) {
                pillars.Add(box);
                continue;
            }
            // A wall along X faces the centre across Z, and one along Z across X.
            var face = box.Half.X > box.Half.Y ? Fix.Abs(box.Center.Y) - box.Half.Y : Fix.Abs(box.Center.X) - box.Half.X;
            if (face < inner) {
                inner = face;
            }
        }
        Pillars = [.. pillars];
        Inner = inner;
        Spawns = new Fix3[Game.Slots];
        var placed = new bool[Game.Slots];
        foreach (var marker in level.Markers.Where(marker => marker.Kind == "spawn")) {
            long slot = marker.Get<long>("slot");
            if (slot is < 0 or >= Game.Slots || placed[slot]) {
                throw new InvalidDataException($"{marker.Path} needs a free slot below {Game.Slots}.");
            }
            placed[slot] = true;
            Spawns[slot] = Fix3Of(marker.Position);
        }
        if (Array.IndexOf(placed, false) >= 0) {
            throw new InvalidDataException("The arena needs one spawn marker per slot.");
        }
        _items = [.. level.Markers.Where(marker => marker.Kind is "crate" or "barrel")];
        if (_items.Length > Tuning.MaxItems) {
            throw new InvalidDataException($"The arena holds more than {Tuning.MaxItems} items.");
        }
    }

    public ItemKind KindAt(int spot) => _items[spot].Kind == "barrel" ? ItemKind.Barrel : ItemKind.Crate;
    internal LevelMarker ItemAt(int spot) => _items[spot];

    private static Fix Quantize(float value) => Fix.FromRaw((long)MathF.Round(value * Fix.Scale));
    internal static Fix2 Fix2Of(float x, float z) => new(Quantize(x), Quantize(z));
    internal static Fix3 Fix3Of(Vector3 value) => new(Quantize(value.X), Quantize(value.Y), Quantize(value.Z));
}

/// <summary>
/// The boundary with the native solver, which works in floats. Rules pass fixed-point values in and read quantized
/// positions back, so no float reaches a rule. Only this file is exempt from the gameplay checks.
/// </summary>
public static class Bodies {
    public const ulong Ground = 1;
    public const ulong Crate = 2;
    public const ulong Barrel = 4;
    public const ulong Player = 8;
    public const ulong Pillar = 16;
    public const ulong Wall = 32;
    public const ulong Level = Ground | Pillar | Wall;
    private const float StepTime = 1f / Tuning.Hz;
    private const float CrateHalf = 0.5f;
    private const float BarrelRadius = 0.4f;
    private const float BarrelHalfHeight = 0.3f;
    private const float ClimbRayFrom = 3;
    private const float ClimbHeight = 0.8f;
    private static readonly Vector3 Gravity = new(0, -9.81f, 0);
    private static readonly float PlayerRadius = Tuning.PlayerRadius.ToSingle();

    public static void Enable(Frame frame, ArenaLevel level) {
        frame.EnablePhysics(Gravity);
        level.Source.AddTo(frame);
    }

    public static void Step(Frame frame) => frame.Physics().Step(StepTime);

    public static Fix3 Position(in BodyState pose) => ArenaLevel.Fix3Of(pose.Position);

    /// <summary>An upright capsule that never tips over, standing at the spot.</summary>
    public static Entity AddPlayer(Frame frame, Fix3 spot) {
        var entity = frame.Create();
        var body = Body.Capsule(Vector(spot), PlayerRadius, PlayerRadius) with {
            Category = Player,
            Locks = MotionLocks.AngularX | MotionLocks.AngularY | MotionLocks.AngularZ
        };
        frame.Physics().Add(entity, body);
        return entity;
    }

    /// <summary>Teleport a body back into play. Its pose's Warp becomes this tick, so its view snaps instead of gliding.</summary>
    public static void Warp(Frame frame, Entity body, Fix3 spot) {
        var physics = frame.Physics();
        // The solver refuses velocity for a disabled body, so enable it first.
        physics.SetEnabled(body, true);
        physics.SetPose(body, Vector(spot), Quaternion.Identity);
        physics.SetVelocity(body, Vector3.Zero);
    }

    public static void Disable(Frame frame, Entity body) => frame.Physics().SetEnabled(body, false);

    /// <summary>Set the ground velocity and keep the body's own fall speed.</summary>
    public static void Drive(Frame frame, Entity body, Fix2 velocity) {
        var physics = frame.Physics();
        float fall = physics.Read(body).LinearVelocity.Y;
        physics.SetVelocity(body, new Vector3(velocity.X.ToSingle(), fall, velocity.Y.ToSingle()));
    }

    public static Entity AddItem(Frame frame, ArenaLevel level, int spot) {
        var marker = level.ItemAt(spot);
        var entity = frame.Create();
        var body = level.KindAt(spot) == ItemKind.Barrel
            ? Body.Capsule(marker.Position, BarrelRadius, BarrelHalfHeight) with { Category = Barrel }
            : Body.Box(marker.Position, new Vector3(CrateHalf)) with { Category = Crate };
        frame.Physics().Add(entity, body with { Rotation = marker.Rotation });
        return entity;
    }

    public static void Push(Frame frame, Entity body, Fix3 impulse) => frame.Physics().ApplyImpulse(body, Vector(impulse));

    /// <summary>Whether a crate or barrel under this point rises above climbing height.</summary>
    public static bool StandsHigh(Frame frame, Fix2 at) {
        var from = new Vector3(at.X.ToSingle(), ClimbRayFrom, at.Y.ToSingle());
        bool hit = frame.Physics().Raycast(from, new Vector3(0, -ClimbRayFrom, 0), out var ray, mask: Crate | Barrel);
        return hit && ray.Point.Y > ClimbHeight;
    }

    /// <summary>The closest level shape, crate or barrel the segment crosses.</summary>
    public static bool Cast(Frame frame, Fix3 from, Fix3 step, out Entity hit) {
        bool found = frame.Physics().Raycast(Vector(from), Vector(step), out var ray, mask: Level | Crate | Barrel);
        hit = ray.Entity;
        return found;
    }

    private static Vector3 Vector(Fix3 value) => new(value.X.ToSingle(), value.Y.ToSingle(), value.Z.ToSingle());
}
