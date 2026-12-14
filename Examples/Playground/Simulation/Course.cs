using System.Collections.Immutable;
using System.Numerics;
using Unified;
using Tick = Unified.GameFrame<Playground.PlaygroundState, Playground.Shot, Playground.Hit>;

namespace Playground;

public struct Runner(PlayerRef player, CharacterState motion) {
    public PlayerRef Player = player;
    public CharacterState Motion = motion;
    public bool Finished;
}

public readonly record struct Course(Entity Shuttle, Entity Finish) {
    public static readonly CharacterMotor Motor = new() { Speed = 4, JumpSpeed = 5.5f };
    private const float StepTime = 1f / Simulation.Hz;

    public static Shot Bot(int tick) {
        int phase = tick % (4 * Simulation.Hz);
        return new Shot(phase is 20 or 84, phase is > 0 and < 195 ? 1 : 0, Return: phase == 0);
    }

    internal static KinematicPath Route(StaticLevel? level) {
        ImmutableArray<Vector3> points = [new(-2, 0.4f, -0.5f), new(-2, 0.4f, 0.5f)];
        if (level != null) {
            foreach (var marker in level.Markers) {
                if (marker.Kind == "shuttle") {
                    points = marker.Get<ImmutableArray<Vector3>>("Track");
                    break;
                }
            }
        }
        var stops = points.Select(point => new Waypoint(point, Simulation.Hz)).ToArray();
        return new KinematicPath(stops, PathTravel.PingPong, smooth: true);
    }

    private static Vector3 Start(Shape shape, int players) {
        float z = players == 1 ? 0 : shape == Shape.Runner ? -0.55f : 0.55f;
        return new Vector3(-6.5f, 0, z);
    }

    internal static void Initialize(Tick game, KinematicPath route) {
        var frame = game.Frame;
        var physics = frame.Physics();
        Entity Block(Shape shape, Vector3 position, Motion motion = Motion.Static) {
            var entity = frame.Create();
            var piece = new Piece(shape);
            var body = Body.Box(position, piece.Size / 2, motion);
            physics.Add(entity, body with { IsSensor = shape == Shape.Finish });
            frame.Add(entity, piece);
            frame.Add(entity, physics.Read(entity));
            return entity;
        }

        var shuttle = Block(Shape.Shuttle, route.Sample(0), Motion.Kinematic);
        var landing = Block(Shape.Landing, new(4, 0.775f, 0));
        var finish = Block(Shape.Finish, new(5.5f, 1.6f, 0));
        var door = Block(Shape.Door, new(3.25f, 2.2f, 0), Motion.Dynamic);
        var hinge = physics.Hinge(
            landing,
            door,
            new Vector3(3.25f, 2.2f, -1.4f),
            Vector3.UnitY,
            new JointLimits(-1.5f, 1.5f),
            new JointSpring(0.5f)
        );
        frame.Add(door, hinge);
        frame.Add(shuttle, new Course(shuttle, finish));
        for (int slot = 0; slot < game.SlotCount; slot++) {
            var entity = frame.Create();
            var shape = slot == 0 ? Shape.Runner : Shape.Partner;
            var character = Motor.Spawn(physics, entity, Start(shape, game.SlotCount));
            frame.Add(entity, new Runner(game.PlayerAt(slot), character));
            frame.Add(entity, new Piece(shape));
            frame.Add(entity, physics.Read(entity));
        }
    }

    internal static void Update(Tick game, KinematicPath route) {
        var frame = game.Frame;
        var physics = frame.Physics();
        var course = frame.Singleton<Course>();
        physics.MoveTo(course.Shuttle, route.Sample(game.Tick), StepTime);
        foreach (var player in frame.Query().With<Runner>()) {
            ref var runner = ref frame.Edit<Runner>(player);
            var input = game.Input(runner.Player);
            if (input.Return) {
                var spawn = Start(frame.Read<Piece>(player).Shape, game.SlotCount);
                Motor.SetMode(physics, ref runner.Motion, CharacterMode.Active);
                Motor.Teleport(physics, ref runner.Motion, spawn);
                runner.Finished = false;
                continue;
            }
            Motor.Move(physics, ref runner.Motion, new Fix2(input.X, input.Z), input.Launch, StepTime);
        }

        physics.Step(StepTime);
        foreach (var contact in physics.Events) {
            if (contact.A != course.Finish || contact.Phase != ContactPhase.Enter || !frame.Has<Runner>(contact.B)) {
                continue;
            }
            ref var runner = ref frame.Edit<Runner>(contact.B);
            if (!runner.Finished) {
                Motor.SetMode(physics, ref runner.Motion, CharacterMode.Dormant);
                runner.Finished = true;
                game.State.Hits++;
                ref var mark = ref frame.Edit<Piece>(course.Finish);
                mark.LastHit = frame.Tick;
                game.Emit(new Hit(contact.B));
            }
        }
    }
}
