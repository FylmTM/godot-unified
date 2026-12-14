using System.Numerics;
using Unified;
using static Unified.Tests.Assertions;

namespace PhysicsTests;

internal static class InteractionChecks {
    public static void Run() {
        Paths();
        Supports();
        BodyModes();
        ConvexProps();
        Replay();
    }

    private static void Paths() {
        Waypoint a = new(Vector3.Zero, 4, WaitTicks: 1);
        Waypoint b = new(Vector3.UnitX, 2, WaitTicks: 2);
        Waypoint c = new(Vector3.One, 3, WaitTicks: 3);
        var once = new KinematicPath([a, b, c]);
        Check(once.Duration == 9 && once.Sample(int.MaxValue) == c.Position);
        Check(once.Sample(0) == once.Sample(1) && once.Sample(3) == new Vector3(0.5f, 0, 0));
        Check(once.Sample(5) == b.Position && once.Sample(7) == b.Position);
        var loop = new KinematicPath([a, b, c], PathTravel.Loop);
        Check(loop.Duration == 15 && loop.Sample(15) == a.Position && loop.Sample(12) == c.Position);
        var ride = new KinematicPath([a, b, c], PathTravel.PingPong, smooth: true);
        Check(ride.Duration == 20 && ride.Sample(2).X == 0.15625f);
        Check(ride.Sample(12) == c.Position && ride.Sample(14) == b.Position && ride.Sample(16) == b.Position);
        Check(ride.Sample(18) == ride.Sample(3) && ride.Sample(20) == a.Position);
        Throws<ArgumentException>(() => new KinematicPath([a]));
        Throws<ArgumentException>(() => new KinematicPath([a, b with { TravelTicks = 0 }]));
        Throws<ArgumentOutOfRangeException>(() => ride.Sample(-1));
    }

    private static void Supports() {
        using var frame = new OwnedFrame();
        var world = frame.EnablePhysics(new Vector3(0, -10, 0));
        var floor = frame.Create();
        var a = frame.Create();
        var b = frame.Create();
        var sensor = frame.Create();
        world.Add(floor, Body.Box(new(0, -0.5f, 0), new(10, 0.5f, 10), Motion.Static));
        world.Add(b, Body.Sphere(new(1, 0.48f, 0), 0.5f));
        world.Add(a, Body.Sphere(new(-1, 0.48f, 0), 0.5f));
        world.Add(sensor, Body.Box(new(0, 1.25f, 0), new(2, 1, 1), Motion.Static) with { IsSensor = true });
        world.Step();
        using var saved = new OwnedFrame();
        frame.CopyTo(saved);
        ulong digest = saved.MatchDigest();
        Span<BodyContact> contacts = stackalloc BodyContact[2];
        Span<Entity> visitors = stackalloc Entity[2];
        foreach (var physics in new[] { world, saved.Physics() }) {
            contacts.Clear();
            visitors.Clear();
            Check(!physics.TryContacts(floor, contacts[..1], out int count) && count == 2 && contacts[0] == default);
            Check(physics.TryContacts(floor, contacts, out count) && count == 2);
            Check(contacts[0].Other == a && contacts[1].Other == b && contacts[0].Normal.Y < -0.99f);
            Check(physics.TryContacts(b, contacts, out count) && count == 1 && contacts[0].Other == floor);
            Check(contacts[0].Normal.Y > 0.99f && contacts[0].Impulse > 0);
            Check(!physics.TryVisitors(sensor, visitors[..1], out count) && count == 2 && visitors[0] == default);
            Check(physics.TryVisitors(sensor, visitors, out count) && count == 2 && visitors.SequenceEqual([a, b]));
        }
        Check(digest == frame.MatchDigest() && digest == saved.MatchDigest());
        Throws<InvalidOperationException>(() => world.TryVisitors(floor, [], out _));
        Throws<InvalidOperationException>(() => world.TryContacts(sensor, [], out _));

        frame.Destroy(a);
        var replacement = frame.Create();
        world.Add(replacement, Body.Sphere(new(-1, 0.5f, 0), 0.5f));
        Check(world.TryVisitors(sensor, visitors, out int live) && live == 1 && visitors[0] == b);
        world.SetEnabled(b, false);
        Check(world.TryVisitors(sensor, visitors, out live) && live == 0);
        world.Step();
        Check(world.TryVisitors(sensor, visitors, out live) && live == 1 && visitors[0] == replacement);
    }

    private static void BodyModes() {
        using var frame = new OwnedFrame();
        var world = frame.EnablePhysics(Vector3.Zero);
        var box = frame.Create();
        world.Add(box, Body.Box(Vector3.UnitY, new(0.5f)) with { Rotation = new Quaternion(0, 1, 0, 0) });
        Check(world.WorldVector(box, Vector3.UnitX) == -Vector3.UnitX);
        Check(world.LocalVector(box, -Vector3.UnitX) == Vector3.UnitX);
        Throws<ArgumentOutOfRangeException>(() => world.SetDensity(box, 0));
        Throws<ArgumentOutOfRangeException>(() => world.SetMotion(box, Motion.Static));
        Throws<InvalidOperationException>(() => world.MoveTo(box, default));
        world.SetDensity(box, 3);
        Check(world.Mass(box) == 3);
        world.SetMotion(box, Motion.Kinematic);
        var to = new Vector3(0.5f, 1, 0);
        world.MoveTo(box, to);
        world.Step();
        Check(world.Read(box).Position == to);
        world.SetMotion(box, Motion.Dynamic);
        Check(world.MotionOf(box) == Motion.Dynamic && world.Mass(box) == 3);
        var motor = new CharacterMotor();
        var character = motor.Spawn(world, frame.Create(), new(-3, 0, 0));
        motor.SetMode(world, ref character, CharacterMode.Dormant);
        Check(!world.Read(character.Body).Awake && world.MotionOf(character.Body) == Motion.Kinematic);
        Check(world.Raycast(new(-3, 2, 0), new(0, -2, 0), out var hit) && hit.Entity == character.Body);
        Throws<InvalidOperationException>(() => motor.Launch(world, ref character, Vector3.UnitY));
        motor.SetMode(world, ref character, CharacterMode.Limp);
        motor.Launch(world, ref character, Vector3.UnitY);
        motor.Move(world, ref character, new Fix2(1, 0), true);
        world.Step();
        Check(world.Read(character.Body).LinearVelocity == Vector3.UnitY);
        motor.Teleport(world, ref character, new(-4, 0, 0));
        Check(!character.Grounded && character.Teleports == 1 && world.Read(character.Body).LinearVelocity == default);
        Check(world.MotionOf(character.Body) == Motion.Dynamic && world.Read(character.Body).Position.X == -4);
    }

    private static void ConvexProps() {
        using var frame = new OwnedFrame();
        var world = frame.EnablePhysics(new Vector3(0, -10, 0), workerCount: 4);
        var floor = frame.Create();
        var prop = frame.Create();
        var obstacle = frame.Create();
        world.Add(floor, Body.Box(new(0, -0.5f, 0), new(10, 0.5f, 10), Motion.Static));
        world.Add(obstacle, Body.Sphere(new(0, 1, 2), 0.3f, Motion.Static) with { Category = 2 });
        var barrel = Body.Cylinder(new(0, 1, 0), 0.4f, 0.6f);
        world.Add(prop, barrel);
        Check(world.Mass(prop) is > 0.56f and < 0.61f);
        var probe = Body.Box(new(0, 1, 0), new Vector3(2, 0.1f, 0.1f));
        Span<Entity> results = stackalloc Entity[2];
        Check(world.TryOverlap(probe, results, out int count) && count == 1 && results[0] == prop);
        const float halfTurnRoot = 0.70710677f;
        probe = probe with { Rotation = new Quaternion(0, halfTurnRoot, 0, halfTurnRoot) };
        Check(world.TryOverlap(probe, results, out count) && count == 2 && results.SequenceEqual([prop, obstacle]));
        Check(world.TryOverlap(probe with { Mask = 2 }, results, out count) && count == 1 && results[0] == obstacle);
        Check(world.TryOverlap(barrel, results, out count) && count == 1 && results[0] == prop);
        Check(world.TryOverlap(Body.Capsule(Vector3.UnitY, 0.1f, 0.4f), results, out count) && count == 1);
        Check(world.ShapeCast(barrel, new Vector3(0, -2, 0), out var hit, ignore: prop) && hit.Entity == floor);
        Check(hit.Fraction is > 0.19f and < 0.21f);
        Check(world.ShapeCast(probe with { Position = new(-3, 1, 0) }, new(5, 0, 0), out hit, ignore: prop));
        Check(hit.Entity == obstacle && hit.Normal.X < -0.95f);
        Throws<ArgumentException>(() => world.ShapeCast(probe with { Rotation = default }, Vector3.One, out _));
        Throws<ArgumentException>(() => world.Add(frame.Create(), Body.Convex(default, [default, default, default, default])));
        Throws<ArgumentOutOfRangeException>(() => world.SetDamping(prop, -1, 0));
        world.SetDamping(prop, 0.1f, 0.2f);
        world.ApplyTorque(prop, Vector3.UnitX);
        world.ApplyAngularImpulse(prop, new(0, 0, 0.1f));
        world.Step();
        Check(world.Read(prop).AngularVelocity is { X: > 0, Z: > 0 });
        using var saved = new OwnedFrame();
        frame.CopyTo(saved);
        var restored = saved.Physics();
        for (int tick = 0; tick < 120; tick++) {
            world.Step();
            restored.Step();
            Check(frame.MatchDigest() == saved.MatchDigest());
        }
        Check(world.Read(prop).Position.Y is > 0.35f and < 0.7f);
        Console.WriteLine($"Dynamic hull {frame.MatchDigest():x16}.");
    }

    private enum Move { Idle, Park, Carry, Launch, Return }
    private readonly record struct Action(Move Value);

    private static void Replay() {
        var path = new KinematicPath([new(new(-1, 0, 0), 64), new(new(1, 0, 0), 64)], PathTravel.PingPong, smooth: true);
        var motor = new CharacterMotor();
        Match<CharacterState, Action, Entity> Start(int workers) => new(
            1,
            game => {
                var world = game.Frame.EnablePhysics(new Vector3(0, -10, 0), workers);
                var platform = game.Frame.Create();
                world.Add(platform, Body.Box(path.Sample(0), new(4, 0.25f, 2), Motion.Kinematic));
                game.Frame.Add(platform, platform);
                game.State = motor.Spawn(world, game.Frame.Create(), new(0, 0.25f, 0));
            },
            game => {
                var world = game.Frame.Physics();
                var platform = game.Frame.Singleton<Entity>();
                ref var player = ref game.State;
                world.MoveTo(platform, path.Sample(game.Tick));
                switch (game.Input(0).Value) {
                    case Move.Park:
                        motor.SetMode(world, ref player, CharacterMode.Dormant);
                        break;
                    case Move.Carry:
                        motor.SetMode(world, ref player, CharacterMode.Limp);
                        break;
                    case Move.Launch:
                        motor.SetMode(world, ref player, CharacterMode.Active);
                        motor.Launch(world, ref player, new(0, 5, 0));
                        break;
                    case Move.Return:
                        motor.Teleport(world, ref player, new(0, 0.25f, 0));
                        game.Emit(player.Body);
                        break;
                }
                motor.Move(world, ref player, default, false);
                world.Step();
            }
        );
        using var direct = Start(1);
        using var late = Start(4);
        var arrivals = new List<TickEvent<Entity>>();
        late.Session.Confirmed += arrivals.Add;
        static Action Input(int tick) => new((tick % 40) switch {
            4 => Move.Park,
            11 => Move.Carry,
            15 => Move.Launch,
            27 => Move.Return,
            _ => Move.Idle
        });
        for (int tick = 1; tick <= 240; tick++) {
            direct.Session.Submit(tick, 0, Input(tick));
            Check(direct.Session.Advance() && late.Session.Advance());
            if (tick % 8 == 0) {
                for (int old = tick - 7; old <= tick; old++) {
                    late.Session.Submit(old, 0, Input(old));
                }
                late.Session.Reconcile();
                Check(StateHash.Match(direct.Session.Verified) == StateHash.Match(late.Session.Verified));
            }
        }
        Check(arrivals.Count == 6 && late.Verified.Teleports == 6);
        Console.WriteLine($"Moving platform and character transitions {StateHash.Match(direct.Session.Verified):x16}.");
    }
}
