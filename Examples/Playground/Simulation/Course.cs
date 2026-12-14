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

    public static Shot Bot(int tick) => new(tick is 20 or 84, tick < 195 ? 1 : 0);

    internal static void Initialize(Tick game) {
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

        var shuttle = Block(Shape.Shuttle, new(-2, 0.4f, -0.5f), Motion.Kinematic);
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
            float z = game.SlotCount == 1 ? 0 : slot == 0 ? -0.55f : 0.55f;
            var character = Motor.Spawn(physics, entity, new Vector3(-6.5f, 0, z));
            frame.Add(entity, new Runner(game.PlayerAt(slot), character));
            frame.Add(entity, new Piece(slot == 0 ? Shape.Runner : Shape.Partner));
            frame.Add(entity, physics.Read(entity));
        }
    }

    internal static void Update(Tick game) {
        var frame = game.Frame;
        var physics = frame.Physics();
        var course = frame.Singleton<Course>();
        int direction = (game.Tick - 1) / Simulation.Hz % 2 == 0 ? 1 : -1;
        physics.SetVelocity(course.Shuttle, new Vector3(0, 0, direction));
        foreach (var player in frame.Query().With<Runner>()) {
            ref var runner = ref frame.Edit<Runner>(player);
            var input = game.Input(runner.Player);
            Motor.Move(physics, ref runner.Motion, new Fix2(input.X, input.Z), input.Launch, StepTime);
        }

        physics.Step(StepTime);
        foreach (var contact in physics.Events) {
            if (contact.A != course.Finish || contact.Phase != ContactPhase.Enter || !frame.Has<Runner>(contact.B)) {
                continue;
            }
            ref var runner = ref frame.Edit<Runner>(contact.B);
            if (!runner.Finished) {
                runner.Finished = true;
                game.State.Hits++;
                ref var mark = ref frame.Edit<Piece>(course.Finish);
                mark.LastHit = frame.Tick;
                game.Emit(new Hit(contact.B));
            }
        }
    }
}
