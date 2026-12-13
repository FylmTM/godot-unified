using System.Numerics;
using Unified;

namespace PhysicsTests;

internal readonly record struct Move(int Direction);
internal readonly record struct Crossed(Entity Gate, Entity Runner);
internal record struct Runner(Vector3 Position, int Score);

internal static class Gates {
    internal static Session<Move, Crossed> Start() => new(1, Initialize, Update);

    private static void Initialize(Frame<Move, Crossed> frame) {
        var physics = frame.EnablePhysics(Vector3.Zero);
        foreach (int side in new[] { -1, 1 }) {
            var gate = Body.Box(new Vector3(1.5f * side, 0, 0), new Vector3(0.3f, 1, 1), Motion.Static);
            physics.Add(frame.Create(), gate with { IsSensor = true });
        }
        var runner = frame.Create();
        frame.Add<Runner>(runner);
        physics.Add(runner, Body.Sphere(Vector3.Zero, 0.25f));
    }

    private static void Update(Frame<Move, Crossed> frame) {
        var physics = frame.Physics();
        foreach (var runner in frame.Query().With<Runner>()) {
            physics.SetVelocity(runner, Vector3.UnitX * (30 * frame.Input(0).Direction));
        }

        physics.Step();
        foreach (var contact in physics.Events) {
            if (contact is { IsSensor: true, Phase: ContactPhase.Enter } && frame.Has<Runner>(contact.B)) {
                frame.Edit<Runner>(contact.B).Score++;
                frame.Emit(new Crossed(contact.A, contact.B));
            }
        }

        // Views can read a pose from either session frame without needing a live solver for every saved tick.
        foreach (var runner in frame.Query().With<Runner>()) {
            frame.Edit<Runner>(runner).Position = physics.Read(runner).Position;
        }
    }
}
