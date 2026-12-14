using Unified;
using Tick = Unified.GameFrame<Horde.SwarmState, Horde.Move, Horde.Volley>;

namespace Horde;

internal readonly record struct Rules(int Count, int Ticks, int Goal, Maze? Maze);
internal readonly record struct Move(int X, int Y);
internal readonly record struct Volley(int PulseHits, int CrossHits);
internal readonly record struct Point(int X, int Y);
internal record struct Drone(Point Position, int Dx, int Dy);

internal struct SwarmState {
    public Point Pulse;
    public Point Cross;
    public int Total;
    public Table<Drone> Drones;
}

internal static class Swarm {
    public const int Width = 1200;
    public const int Height = 500;
    public const int TicksPerSecond = 60;
    public const int Interval = TicksPerSecond / 2;
    public const int Radius = 105;
    public const int Beam = 10;
    private const int CrossMargin = 16;
    private const int StraightStep = 6;
    private const int DiagonalStep = 4;

    public static Match<SwarmState, Move, Volley> Start(Rules rules) {
        var routes = rules.Maze == null ? null : new GridRoutes(rules.Maze.Grid);
        return new(2, frame => Initialize(frame, rules), frame => Update(frame, rules, routes));
    }

    private static Point Spawn(int lane, int tick, Maze? maze) {
        // Replacements at different ticks start in different lanes.
        int x = (lane * 743 + tick * 31) % Width;
        int y = (lane * 137 + tick * 47 + lane / 5 * 13) % Height;
        return maze?.Spawn(lane, tick, x, y) ?? new Point(x, y);
    }

    private static void Initialize(Tick frame, Rules rules) {
        ref var state = ref frame.State;
        state.Pulse = rules.Maze?.Pulse ?? new Point(300, 250);
        state.Cross = rules.Maze?.Cross ?? new Point(900, 250);
        state.Drones = frame.CreateTable<Drone>(rules.Count);
        var drones = frame.Edit(state.Drones);
        for (int i = 0; i < rules.Count; i++) {
            drones.Add(new Drone(Spawn(i + 1, 0, rules.Maze), i % 7 - 3, i % 2 == 0 ? 2 : -2));
        }
    }

    private static Point Walk(Point point, Move input, int margin, Maze? maze) {
        int speed = input.X != 0 && input.Y != 0 ? DiagonalStep : StraightStep;
        int x = Math.Clamp(point.X + Math.Sign(input.X) * speed, margin, Width - margin);
        int y = Math.Clamp(point.Y + Math.Sign(input.Y) * speed, margin, Height - margin);
        return maze?.Slide(point, x, y) ?? new Point(x, y);
    }

    private static void Update(Tick frame, Rules rules, GridRoutes? routes) {
        if (frame.Tick > rules.Ticks) {
            return;
        }
        ref var state = ref frame.State;
        var drones = frame.Edit(state.Drones);
        var before = state;
        var maze = rules.Maze;
        state.Pulse = Walk(state.Pulse, frame.Input(0), Radius, maze);
        state.Cross = Walk(state.Cross, frame.Input(1), CrossMargin, maze);
        routes?.SetGoal(Maze.Cell(state.Cross));
        bool fire = frame.Tick % Interval == 0;
        bool pulseActive = state.Pulse != before.Pulse;
        bool crossActive = state.Cross != before.Cross;
        int pulse = 0, cross = 0;

        foreach (var id in drones) {
            ref var drone = ref drones.Edit(id);
            var point = drone.Position;
            drone.Position = routes == null
                ? new Point((point.X + drone.Dx + Width) % Width, (point.Y + drone.Dy + Height) % Height)
                : Maze.Pursue(routes, point, state.Cross, 1 + id.Index % 3);
            if (!fire) {
                continue;
            }

            // A drone caught by both abilities scores once.
            int dx = drone.Position.X - state.Pulse.X;
            int dy = drone.Position.Y - state.Pulse.Y;
            if (pulseActive && dx * dx + dy * dy <= Radius * Radius) {
                pulse++;
            } else if (crossActive && InCross(drone.Position, state.Cross)) {
                cross++;
            } else {
                continue;
            }
            drone.Position = Spawn(id.Index + 1, frame.Tick, maze);
        }

        if (fire) {
            state.Total += pulse + cross;
            frame.Emit(new Volley(pulse, cross));
        }
    }

    private static bool InCross(Point point, Point cross) => Math.Abs(point.X - cross.X) <= Beam || Math.Abs(point.Y - cross.Y) <= Beam;
}
