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
        Steps();
        SlopedTread();
        SteepSlope();
        Staircase(speed: 5, ticks: 54);
        Staircase(speed: 0.5f, ticks: 360);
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

    private static void Steps() {
        var motor = Motor with { StepHeight = 0.3f };
        var floor = Body.Box(new(0, -0.5f, 0), new(30, 0.5f, 30), Motion.Static);
        var step = Body.Box(new(6, 0.15f, 0), new(4, 0.15f, 2), Motion.Static);
        var ceiling = Body.Box(new(2, 2.05f, 0), new(1, 0.05f, 2), Motion.Static);

        Vector3 Cross(CharacterMotor settings, Body obstacle, Body? roof = null) {
            using var frame = new OwnedFrame();
            var world = frame.EnablePhysics(new Vector3(0, -10, 0));
            world.Add(frame.Create(), floor);
            world.Add(frame.Create(), obstacle);
            if (roof is { } cover) {
                world.Add(frame.Create(), cover);
            }
            var player = settings.Spawn(world, frame.Create(), new(0, 0.6f, 0));
            float start = 0, peak = 0;
            for (int tick = 0; tick < 168; tick++) {
                if (tick == 64) {
                    start = world.Read(player.Body).Position.Y;
                }
                var direction = tick is >= 64 and < 104 ? new Fix2(1, 0) : default;
                settings.Move(world, ref player, direction, false);
                if (tick >= 64) {
                    peak = Math.Max(peak, world.Read(player.Body).Position.Y - start);
                }
                world.Step();
            }
            var end = world.Read(player.Body).Position;
            Check(player.Grounded);
            if (end.X < 2) {
                Check(peak < 0.05f);
            }
            return end - Vector3.UnitY * start;
        }

        var baseline = Cross(Motor, step);
        var assisted = Cross(motor, step);
        var tooHigh = Cross(motor, step with { Position = new(6, 0.18f, 0) });
        var blocked = Cross(motor, step, ceiling);
        var overhang = Cross(motor, step, ceiling with { Position = new(3, 2.05f, 0) });
        var ignored = Cross(motor, step, ceiling with { IsSensor = true });
        Check(baseline.X < 2);
        Check(assisted.X > 2.5f && assisted.Y > 0.25f);
        Check(tooHigh.X < 2 && blocked.X < 2 && overhang.X < 2);
        Check(ignored == assisted && Cross(motor, step, ceiling with { Mask = 4 }) == assisted);
        Throws<ArgumentException>(() => Cross(Motor with { StepHeight = -1 }, step));
        Throws<ArgumentException>(() => Cross(Motor with { StepHeight = float.NaN }, step));

        // A jump at the riser should take off from the floor, without adding the step height.
        using var frame = new OwnedFrame();
        var world = frame.EnablePhysics(new Vector3(0, -10, 0));
        world.Add(frame.Create(), floor);
        world.Add(frame.Create(), step);
        var player = motor.Spawn(world, frame.Create(), new(1.65f, 0, 0));
        motor.Move(world, ref player, new Fix2(1, 0), true);
        Check(player.Jumped && world.Read(player.Body).Position.Y == motor.Height / 2);
    }

    private static void SlopedTread() {
        // A 20 cm vertical riser topped by a 1:2 incline. Change only the permitted ground normal.
        using var frame = new OwnedFrame();
        var world = frame.EnablePhysics(new Vector3(0, -10, 0));
        world.Add(frame.Create(), Body.Box(new(0, -0.5f, 0), new(30, 0.5f, 30), Motion.Static));
        Vector3[] wedge = [
            new(0, 0, -1), new(0, 0, 1), new(0, 0.2f, -1), new(0, 0.2f, 1),
            new(1, 0, -1), new(1, 0, 1), new(1, 0.7f, -1), new(1, 0.7f, 1)
        ];
        world.Add(frame.Create(), Body.Convex(new(2, 0, 0), wedge, Motion.Static));
        var motor = Motor with { StepHeight = 0.3f };
        float Climb(CharacterMotor settings) {
            var player = settings.Spawn(world, frame.Create(), new(1.62f, 0, 0));
            world.SetVelocity(player.Body, Vector3.UnitX * settings.Speed);
            settings.Move(world, ref player, new Fix2(1, 0), false);
            float rise = world.Read(player.Body).Position.Y - settings.Height / 2;
            frame.Destroy(player.Body);
            return rise;
        }

        Check(Climb(motor with { MinimumGroundNormalY = 0.95f }) == 0);
        Check(Climb(motor) > 0.2f);
    }

    private static void SteepSlope() {
        using var frame = new OwnedFrame();
        var world = frame.EnablePhysics(new Vector3(0, -10, 0));
        var motor = Motor with { StepHeight = 0.3f };
        world.Add(frame.Create(), Body.Box(new(0, -0.5f, 0), new(30, 0.5f, 30), Motion.Static));
        var slope = new Quaternion(0, 0, 0.42261826f, 0.90630779f); // 50 degrees around Z
        var ramp = frame.Create();
        world.Add(ramp, Body.Box(new(0, 1, 0), new(3, 0.2f, 2), Motion.Static) with { Rotation = slope });
        var player = motor.Spawn(world, frame.Create(), new(0, 2.1f, 0));
        for (int tick = 0; tick < 192; tick++) {
            motor.Move(world, ref player, default, false);
            Check(player.Ground != ramp);
            world.Step();
        }
        Check(world.Read(player.Body).Position.X < -1 && player.Grounded);
    }

    private static void Staircase(float speed, int ticks) {
        const float width = 0.3f, rise = 0.2f;
        const int steps = 4;
        var motor = Motor with { StepHeight = 0.3f, Speed = speed };
        Match<CharacterState, Controls, Entity> Start(int workers) => new(
            1,
            game => {
                var frame = game.Frame;
                var world = frame.EnablePhysics(new Vector3(0, -10, 0), workers);
                world.Add(frame.Create(), Body.Box(new(0, -0.5f, 0), new(30, 0.5f, 30), Motion.Static));
                for (int i = 0; i < steps; i++) {
                    float edge = 1 + width * i;
                    float halfHeight = rise * (i + 1) / 2;
                    float halfWidth = i == steps - 1 ? 5 : width / 2;
                    world.Add(frame.Create(), Body.Box(new(edge + halfWidth, halfHeight, 0), new(halfWidth, halfHeight, 1), Motion.Static));
                }
                game.State = motor.Spawn(world, frame.Create(), default);
                frame.Add<BodyState>(game.State.Body);
            },
            game => {
                var world = game.Frame.Physics();
                motor.Move(world, ref game.State, game.Input(0).Move, false);
                world.Step();
                game.Frame.Edit<BodyState>(game.State.Body) = world.Read(game.State.Body);
            },
            predict: static _ => default
        );

        using var direct = Start(1);
        using var delayed = Start(4);
        ReplayInputs(direct, delayed, ticks, static _ => new Controls(new Fix2(1, 0), false), requireGround: true);
        var position = direct.Session.Verified.Read<BodyState>(direct.Verified.Body).Position;
        Check(position.X > 2.5f && MathF.Abs(position.Y - motor.Height / 2 - steps * rise) < 0.01f);
        Console.WriteLine($"Stairs {ticks} ticks {StateHash.Match(direct.Session.Verified):x16}.");
    }

    private static void Replay() {
        Match<CharacterState, Controls, Entity> Start(int workers) => new(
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
        direct.Session.Confirmed += jumps.Add;
        delayed.Session.Confirmed += replayed.Add;
        static Controls Sample(int tick) => new(new Fix2(1, tick > 40 ? 1 : 0), tick is 6 or 90);
        ReplayInputs(direct, delayed, 150, Sample);
        Check(jumps.Count == 2 && jumps.SequenceEqual(replayed));
        Console.WriteLine($"Character {StateHash.Match(direct.Session.Verified):x16}.");
    }

    private static void ReplayInputs(
        Match<CharacterState, Controls, Entity> direct,
        Match<CharacterState, Controls, Entity> delayed,
        int ticks,
        Func<int, Controls> sample,
        bool requireGround = false
    ) {
        for (int tick = 1; tick <= ticks; tick++) {
            direct.Session.Submit(tick, 0, sample(tick));
            Check(direct.Session.Advance() && delayed.Session.Advance());
            if (requireGround) {
                Check(direct.Verified.Grounded && !direct.Verified.Jumped);
            }
            if (tick % 6 == 0) {
                for (int old = tick - 5; old <= tick; old++) {
                    delayed.Session.Submit(old, 0, sample(old));
                }
                delayed.Session.Reconcile();
                Check(StateHash.Match(direct.Session.Verified) == StateHash.Match(delayed.Session.Verified));
            }
        }
    }
}
