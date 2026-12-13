using System.Numerics;
using Unified;

namespace Playground;

internal enum Scene { Stack, Gates }
internal enum Shape { Floor, Wall, Crate, Gate, Ball }
internal readonly record struct Shot(bool Launch);
internal readonly record struct Hit(Entity Target);
internal record struct Piece(Shape Shape, Vector3 Size, int LastHit = -60);
internal readonly struct Ball;

internal static partial class Simulation {
    private static readonly Vector3 Start = new(-5.8f, 0.65f, 0);

    [Filter]
    private ref partial struct ObjectPose {
        public readonly Entity Entity;
        public ref BodyState Pose;
    }

    public static Session<Shot, Hit> Create(Scene scene) {
        return new Session<Shot, Hit>(
            1,
            frame => Initialize(frame, scene),
            Update,
            predictionWindow: 12,
            predict: static _ => default
        );
    }

    private static void Initialize(Frame frame, Scene scene) {
        var physics = frame.EnablePhysics(scene == Scene.Stack ? new Vector3(0, -10, 0) : Vector3.Zero);

        void Box(Shape shape, Vector3 position, Vector3 size) {
            var entity = frame.Create();
            var motion = shape == Shape.Crate ? Motion.Dynamic : Motion.Static;
            var box = Body.Box(position, size / 2, motion);
            physics.Add(entity, box with { IsSensor = shape == Shape.Gate });
            frame.Add(entity, new Piece(shape, size));
            frame.Add(entity, physics.Read(entity));
        }

        Box(Shape.Floor, new(0, -0.25f, 0), new(16, 0.5f, 7));
        foreach (int side in new[] { -1, 1 }) {
            Box(Shape.Wall, new(7.85f * side, 0.65f, 0), new(0.3f, 1.3f, 7));
            Box(Shape.Wall, new(0, 0.22f, 3.4f * side), new(15.4f, 0.44f, 0.2f));
        }

        if (scene == Scene.Stack) {
            for (int layer = 0; layer < 4; layer++) {
                for (int row = -1; row <= 1; row++) {
                    Box(Shape.Crate, new(1.75f, layer + 0.5f, row * 1.1f), Vector3.One);
                }
            }
        } else {
            foreach (int x in new[] { -4, 0, 4 }) {
                Box(Shape.Gate, new(x, 1.15f, 0), new(0.25f, 2.3f, 4));
            }
        }

        var ball = frame.Create();
        physics.Add(ball, Body.Sphere(Start, 0.5f) with { Density = 4, Restitution = 0.85f });
        frame.Add<Ball>(ball);
        frame.Add(ball, new Piece(Shape.Ball, Vector3.One));
        frame.Add(ball, physics.Read(ball));
    }

    private static void Update(Frame<Shot, Hit> frame) {
        var physics = frame.Physics();
        if (frame.Input(0).Launch) {
            foreach (var ball in frame.Query().With<Ball>()) {
                physics.SetPose(ball, Start, Quaternion.Identity);
                physics.SetVelocity(ball, Vector3.Zero);
                physics.ApplyImpulse(ball, new Vector3(36, 0, 0));
            }
        }
        physics.Step();
        foreach (var contact in physics.Events) {
            if (contact.Phase != ContactPhase.Enter) {
                continue;
            }
            bool ballFirst = frame.Has<Ball>(contact.A);
            if (!ballFirst && !frame.Has<Ball>(contact.B)) {
                continue;
            }
            var target = ballFirst ? contact.B : contact.A;
            ref var piece = ref frame.Edit<Piece>(target);
            if (piece.Shape is Shape.Gate or Shape.Crate) {
                piece.LastHit = frame.Tick;
                frame.Emit(new Hit(target));
            }
        }

        // Expose the pose in both predicted and verified frames, without needing a live solver in either view.
        foreach (var body in frame.Query<ObjectPose>()) {
            body.Pose = physics.Read(body.Entity);
        }
    }
}
