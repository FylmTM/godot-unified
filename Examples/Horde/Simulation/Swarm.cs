using Unified;

namespace Horde;

internal readonly record struct Rules(int Count, int Ticks, int Goal);
internal readonly record struct Move(int X, int Y);
internal readonly record struct Volley(int PulseHits, int CrossHits);
internal readonly record struct Point(int X, int Y);
internal readonly record struct Drift(int X, int Y);
internal record struct Team(Point Pulse, Point Cross, int Total);

internal static partial class Swarm {
    public const int Width = 1200;
    public const int Height = 500;
    public const int TicksPerSecond = 60;
    public const int Interval = TicksPerSecond / 2;
    public const int Radius = 105;
    public const int Beam = 10;
    private const int CrossMargin = 16;
    private const int StraightStep = 6;
    private const int DiagonalStep = 4;

    [Filter]
    private ref partial struct Drone {
        public readonly Entity Entity;
        public ref Point Position;
        public ref readonly Drift Drift;
    }

    public static Session<Move, Volley> Start(Rules rules) {
        return new Session<Move, Volley>(
            2,
            frame => Initialize(frame, rules.Count),
            frame => Update(frame, rules.Ticks)
        );
    }

    private static Point Spawn(int index, int tick) {
        // A point on a repeating lattice. Replacements at different ticks start in different lanes.
        int x = (index * 743 + tick * 31) % Width;
        int y = (index * 137 + tick * 47 + index / 5 * 13) % Height;
        return new Point(x, y);
    }

    private static void Initialize(Frame frame, int count) {
        frame.Reserve(count + 1);
        frame.Add(frame.Create(), new Team(new Point(300, 250), new Point(900, 250), 0));
        for (int i = 0; i < count; i++) {
            var drone = frame.Create();
            frame.Add(drone, Spawn(drone.Index, 0));
            frame.Add(drone, new Drift(i % 7 - 3, i % 2 == 0 ? 2 : -2));
        }
    }

    private static Point Walk(Point point, Move input, int margin) {
        int speed = input.X != 0 && input.Y != 0 ? DiagonalStep : StraightStep;
        int x = Math.Clamp(point.X + Math.Sign(input.X) * speed, margin, Width - margin);
        int y = Math.Clamp(point.Y + Math.Sign(input.Y) * speed, margin, Height - margin);
        return new Point(x, y);
    }

    private static void Update(Frame<Move, Volley> frame, int duration) {
        if (frame.Tick > duration) {
            return;
        }
        ref var team = ref frame.Singleton<Team>();
        var before = team;
        team.Pulse = Walk(team.Pulse, frame.Input(0), Radius);
        team.Cross = Walk(team.Cross, frame.Input(1), CrossMargin);
        bool fire = frame.Tick % Interval == 0;
        bool pulseActive = team.Pulse != before.Pulse;
        bool crossActive = team.Cross != before.Cross;
        int pulse = 0, cross = 0;

        foreach (var drone in frame.Query<Drone>()) {
            int x = (drone.Position.X + drone.Drift.X + Width) % Width;
            int y = (drone.Position.Y + drone.Drift.Y + Height) % Height;
            drone.Position = new Point(x, y);
            if (!fire) {
                continue;
            }

            // A drone caught by both abilities scores once.
            int dx = x - team.Pulse.X;
            int dy = y - team.Pulse.Y;
            if (pulseActive && dx * dx + dy * dy <= Radius * Radius) {
                pulse++;
            } else if (crossActive && (Math.Abs(x - team.Cross.X) <= Beam || Math.Abs(y - team.Cross.Y) <= Beam)) {
                cross++;
            } else {
                continue;
            }
            drone.Position = Spawn(drone.Entity.Index, frame.Tick);
        }

        if (fire) {
            team.Total += pulse + cross;
            frame.Emit(new Volley(pulse, cross));
        }
    }
}
