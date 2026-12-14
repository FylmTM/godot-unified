using System.Numerics;
using Unified;
using static Unified.Tests.Assertions;

namespace PhysicsTests;

internal static class CharacterChecks {
    private static readonly CharacterMotor Motor = new();
    private readonly record struct Controls(Fix2 Move, bool Jump);

    public static void Run() {
        Platform();
        Slope();
        Replay();
    }

    private static void Platform() {
        using var frame = new OwnedFrame();
        var world = frame.EnablePhysics(new Vector3(0, -10, 0));
        var player = Motor.Spawn(world, frame.Create(), Vector3.Zero);
        var platform = frame.Create();
        var block = Body.Box(new(0, -0.5f, 0), new(5, 0.5f, 5), Motion.Kinematic);
        world.Add(platform, block);
        world.SetVelocity(platform, new Vector3(2, 1, 0));
        var trigger = frame.Create();
        world.Add(trigger, block with { Position = new(0, -0.46f, 0), IsSensor = true });
        var ignored = frame.Create();
        world.Add(ignored, block with { Position = new(0, -0.44f, 0), Mask = 4 });
        Vector3 start = new(0, 3, 0), down = new(0, -4, 0);
        Check(world.Raycast(start, down, out var hit) && hit.Entity == player.Body);
        Check(world.Raycast(start, down, out hit, ignore: player.Body, includeSensors: false, category: 1) && hit.Entity == platform);
        Span<Entity> results = stackalloc Entity[1];
        Check(world.TryOverlapSphere(start, 4, results, out int count, ignore: player.Body, includeSensors: false, category: 1));
        Check(count == 1 && results[0] == platform);
        for (int tick = 0; tick < 32; tick++) {
            Motor.Move(world, ref player, Fix2.Zero, false);
            Check(player.Ground == platform);
            world.Step();
        }
        var position = world.Read(player.Body).Position;
        Check(position.X > 0.9f && position.Y > 1.35f);
        Motor.Move(world, ref player, Fix2.Zero, true);
        Check(player.Jumped && !player.Grounded && world.Read(player.Body).LinearVelocity == new Vector3(2, 6, 0));
        world.Step();
        Motor.Move(world, ref player, Fix2.Zero, true);
        Check(!player.Jumped && !player.Grounded);
        Throws<ArgumentException>(() => (Motor with { Radius = 2 }).Spawn(world, frame.Create(), default));
        Throws<ArgumentOutOfRangeException>(() => Motor.Move(world, ref player, Fix2.Zero, false, 0));
    }

    private static void Slope() {
        using var frame = new OwnedFrame();
        var world = frame.EnablePhysics(new Vector3(0, -10, 0));
        var ramp = frame.Create();
        var slope = new Quaternion(0, 0, 0.25881904f, 0.9659258f);
        world.Add(ramp, Body.Box(new(0, -0.5f, 0), new(5, 0.5f, 3), Motion.Static) with { Rotation = slope });
        var player = Motor.Spawn(world, frame.Create(), new(0, 0.14f, 0));
        var steep = Motor with { MinimumGroundNormalY = 0.95f };
        steep.Move(world, ref player, default, false);
        Check(!player.Grounded && !player.Jumped);
        for (int i = 0; i < 20; i++) {
            Motor.Move(world, ref player, new Fix2(1, 0), false);
            Check(player.Ground == ramp);
            world.Step();
        }
        Check(world.Read(player.Body).Position.Y > 1.5f);
        frame.Destroy(ramp);
        Motor.Move(world, ref player, default, true);
        Check(player.Jumped);
    }

    private static void Replay() {
        Match<CharacterState, Controls> Start(int workers) => new(
            1,
            game => {
                var world = game.Frame.EnablePhysics(new Vector3(0, -10, 0), workers);
                world.Add(game.Frame.Create(), Body.Box(new(0, -0.5f, 0), new(30, 0.5f, 30), Motion.Static));
                game.State = Motor.Spawn(world, game.Frame.Create(), new(0, 0.15f, 0));
            },
            game => {
                var world = game.Frame.Physics();
                var controls = game.Input(0);
                Motor.Move(world, ref game.State, controls.Move, controls.Jump);
                world.Step();
                if (game.State.Jumped) {
                    game.Emit(game.State.Body);
                }
            },
            predict: static _ => default
        );

        using var direct = Start(1);
        using var delayed = Start(4);
        var jumps = new List<TickEvent<Entity>>();
        var replayed = new List<TickEvent<Entity>>();
        direct.Session.Events<Entity>().Confirmed += jumps.Add;
        delayed.Session.Events<Entity>().Confirmed += replayed.Add;
        const int ticks = 150;
        static Controls Sample(int tick) => new(new Fix2(1, tick > 40 ? 1 : 0), tick is 6 or 90);
        for (int tick = 1; tick <= ticks; tick++) {
            direct.Session.Submit(tick, 0, Sample(tick));
            Check(direct.Session.Advance() && delayed.Session.Advance());
            if (tick % 6 == 0) {
                for (int old = tick - 5; old <= tick; old++) {
                    delayed.Session.Submit(old, 0, Sample(old));
                }
                delayed.Session.Reconcile();
                Check(StateHash.Match(direct.Session.Verified) == StateHash.Match(delayed.Session.Verified));
            }
        }
        Check(jumps.Count == 2 && jumps.SequenceEqual(replayed));
        Console.WriteLine($"Character {StateHash.Match(direct.Session.Verified):x16}.");
    }
}
