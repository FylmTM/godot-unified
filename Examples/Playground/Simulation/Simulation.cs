using System.Numerics;
using Unified;
using Unified.Net;
using Tick = Unified.GameFrame<Playground.PlaygroundState, Playground.Shot, Playground.Hit>;

namespace Playground;

public enum Scene { Stack, Gates, Course }
public enum Shape { Floor, Wall, Crate, Gate, Ball, Runner, Partner, Shuttle, Landing, Door, Finish }
public readonly record struct Shot(bool Launch, int X = 0, int Z = 0, bool Return = false) : IGameInput<Shot> {
    public static int Size => 1;
    public void Encode(Span<byte> destination) {
        static int Axis(int value) => value switch { -1 => 2, 0 => 0, 1 => 1, _ => throw new InvalidDataException("Invalid axis.") };
        destination[0] = (byte)((Launch ? 1 : 0) + 2 * Axis(X) + 6 * Axis(Z) + (Return ? 32 : 0));
    }

    public static Shot Decode(ReadOnlySpan<byte> source) {
        static int Axis(int value) => value == 2 ? -1 : value;
        int value = source[0] & ~32;
        if (value >= 18) {
            throw new InvalidDataException("Unknown playground controls.");
        }
        return new Shot((value & 1) != 0, Axis(value / 2 % 3), Axis(value / 6), (source[0] & 32) != 0);
    }
}
public readonly record struct Hit(Entity Target);
public record struct Piece(Shape Shape, bool SideWall = false, int LastHit = -Simulation.Hz) {
    public readonly Vector3 Size => Shape switch {
        Shape.Floor => new(16, 0.5f, 7),
        Shape.Wall when SideWall => new(15.4f, 0.44f, 0.2f),
        Shape.Wall => new(0.3f, 1.3f, 7),
        Shape.Gate => new(0.25f, 2.3f, 4),
        Shape.Shuttle => new(3.2f, 0.6f, 3.8f),
        Shape.Landing => new(6, 1.55f, 5),
        Shape.Door => new(0.15f, 1.2f, 2.8f),
        Shape.Finish => new(1, 0.15f, 4),
        _ => Vector3.One
    };
}

public struct PlaygroundState {
    public Entity Ball;
    public int Hits;
    public int Tick;
}

public static class Simulation {
    public const int Hz = 60;
    public const int OnlineTicks = 10 * Hz;
    private static readonly Vector3 Start = new(-5.8f, 0.65f, 0);
    private static readonly Vector3 LaunchImpulse = new(36, 0, 0);

    public static StaticLevel? LoadLevel(ref string[] args) {
        int index = Array.IndexOf(args, "--level");
        if (index < 0) {
            return null;
        }
        if (index + 1 >= args.Length || args.Count(arg => arg == "--level") != 1) {
            throw new ArgumentException("Supply one --level <file>.");
        }
        var level = StaticLevel.Decode(File.ReadAllBytes(args[index + 1]));
        args = [.. args[..index], .. args[(index + 2)..]];
        return level;
    }

    public static Protocol<Shot> Protocol(Scene scene, int players = 2, StaticLevel? level = null) {
        const ulong version = 0x504C415900040000;
        ulong rules = version + (ulong)scene;
        if (level != null) {
            StateHash key = default;
            key.Add(rules);
            key.Add(level.ContentHash);
            rules = key.Value;
        }
        return new Protocol<Shot>(rules, Hz, players, StateHash.Match);
    }

    public static Match<PlaygroundState, Shot, Hit> Create(Scene scene, int players = 1, StaticLevel? level = null) {
        var launcher = scene == Scene.Course ? null : level?.Marker("Launcher");
        var route = scene == Scene.Course ? Course.Route(level) : null;
        var start = launcher?.Position ?? Start;
        var impulse = launcher?.Get<Vector3>("impulse") ?? LaunchImpulse;
        return new Match<PlaygroundState, Shot, Hit>(
            players,
            frame => Initialize(frame, scene, level, start, route),
            frame => {
                frame.State.Tick = frame.Tick;
                if (route != null) {
                    Course.Update(frame, route);
                } else {
                    Update(frame, start, impulse);
                }
                MirrorPoses(frame.Frame);
            },
            predictionWindow: 12,
            predict: static _ => default
        );
    }

    private static void Initialize(Tick game, Scene scene, StaticLevel? level, Vector3 start, KinematicPath? route) {
        var frame = game.Frame;
        var physics = frame.EnablePhysics(scene == Scene.Gates ? Vector3.Zero : new Vector3(0, -10, 0));

        void Box(Piece piece, Vector3 position) {
            var entity = frame.Create();
            var motion = piece.Shape == Shape.Crate ? Motion.Dynamic : Motion.Static;
            var box = Body.Box(position, piece.Size / 2, motion);
            physics.Add(entity, box with { IsSensor = piece.Shape == Shape.Gate });
            frame.Add(entity, piece);
            frame.Add(entity, physics.Read(entity));
        }

        Box(new Piece(Shape.Floor), new(0, -0.25f, 0));
        foreach (int side in new[] { -1, 1 }) {
            Box(new Piece(Shape.Wall), new(7.85f * side, 0.65f, 0));
            Box(new Piece(Shape.Wall, SideWall: true), new(0, 0.22f, 3.4f * side));
        }

        if (route != null) {
            level?.AddTo(frame);
            Course.Initialize(game, route);
            return;
        }
        if (scene == Scene.Stack) {
            for (int layer = 0; layer < 4; layer++) {
                for (int row = -1; row <= 1; row++) {
                    Box(new Piece(Shape.Crate), new(1.75f, layer + 0.5f, row * 1.1f));
                }
            }
        } else {
            foreach (int x in new[] { -4, 0, 4 }) {
                Box(new Piece(Shape.Gate), new(x, 1.15f, 0));
            }
        }

        level?.AddTo(frame);
        var ball = frame.Create();
        physics.Add(ball, Body.Sphere(start, 0.5f) with { Density = 4, Restitution = 0.85f });
        game.State.Ball = ball;
        frame.Add(ball, new Piece(Shape.Ball));
        frame.Add(ball, physics.Read(ball));
    }

    private static void Update(Tick game, Vector3 start, Vector3 impulse) {
        var frame = game.Frame;
        var ball = game.State.Ball;
        var physics = frame.Physics();
        // Both players share the launcher. Simultaneous presses launch just once.
        for (int slot = 0; slot < game.SlotCount; slot++) {
            if (game.Input(slot).Launch) {
                physics.SetPose(ball, start, Quaternion.Identity);
                physics.SetVelocity(ball, Vector3.Zero);
                physics.ApplyImpulse(ball, impulse);
                break;
            }
        }
        physics.Step(1f / Hz);
        foreach (var contact in physics.Events) {
            if (contact.Phase != ContactPhase.Enter) {
                continue;
            }
            bool ballFirst = contact.A == ball;
            if (!ballFirst && contact.B != ball) {
                continue;
            }
            var target = ballFirst ? contact.B : contact.A;
            if (!frame.Has<Piece>(target)) {
                continue;
            }
            ref var piece = ref frame.Edit<Piece>(target);
            if (piece.Shape is Shape.Gate or Shape.Crate) {
                piece.LastHit = frame.Tick;
                game.State.Hits++;
                frame.Emit(new Hit(target));
            }
        }
    }

    // Expose the pose in both predicted and verified frames, without needing a live solver in either view.
    private static void MirrorPoses(Frame frame) {
        var physics = frame.Physics();
        foreach (var entity in frame.Query().With<BodyState>()) {
            ref var pose = ref frame.Edit<BodyState>(entity);
            pose = physics.Read(entity);
        }
    }
}
