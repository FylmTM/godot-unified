using System.Diagnostics;
using Godot;
using Unified;

namespace Horde;

public partial class Main {
    private static Move Pulse(int tick) => new(tick / 55 % 2 == 0 ? 1 : -1, 0);
    private static Move Cross(int tick) => new(0, tick / 29 % 2 == 0 ? -1 : 1);

    private void Check(bool benchmark) {
        CheckRound(benchmark);
        _rules = Settings.Freeze(chase: true);
        CheckPursuit(_rules.Maze!);
        Restart();
        CheckRound(benchmark);
    }

    private void CheckRound(bool benchmark) {
#if DEBUG
        var panel = _diagnostics;
        using var toggle = new InputEventKey { Keycode = Key.F1, Pressed = true };
        void Toggle() => GetWindow().EmitSignal(Window.SignalName.WindowInput, toggle);
        if (panel.Visible) {
            throw new InvalidOperationException("Diagnostics should start hidden.");
        }
        Toggle();
#endif
        CheckReplay();
#if DEBUG
        Toggle();
        Toggle();
        string report = panel.GetNode<Label>("Panel/Rows/Stats").Text;
        ulong digest = StateHash.Match(_game.Frames(0).Verified);
        if (!panel.Visible || !report.Contains($"Peak {Delay}") || !report.Contains($"{digest:x16}") ||
            !report.Contains($"Hits {_game.Verified.Total}") || !report.Contains("Confirmed")) {
            throw new InvalidOperationException($"Incomplete F1 diagnostics. {report}");
        }
#endif
        Restart();
#if DEBUG
        if (!panel.IsQueuedForDeletion() || _diagnostics.Visible) {
            throw new InvalidOperationException("Restart retained an old diagnostics panel.");
        }
#endif
        if (_game.PredictedTick != 0 || _game.Drain() || _last != default || _game.Verified.Total != 0) {
            throw new InvalidOperationException("Restart did not clear the round.");
        }
        if (!benchmark) {
            return;
        }
        Measure("Early");
        // Give tiered compilation time to optimize the hot path, then repeat the same round.
        long start = Stopwatch.GetTimestamp();
        do {
            if (_game.PredictedTick >= _rules.Ticks) {
                Restart();
            }
            int tick = _game.PredictedTick + 1;
            Step(Pulse(tick), Cross(tick));
        } while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 400);
        Restart();
        Measure("After 400 ms");
    }

    private void CheckReplay() {
        using var clean = Swarm.Start(_rules);
        var expected = new List<TickEvent<Volley>>();
        var actual = new List<TickEvent<Volley>>();
        clean.Session.Events<Volley>().Confirmed += expected.Add;
        _game.Events<Volley>().Confirmed += actual.Add;

        for (int tick = 1; tick <= _rules.Ticks + Delay; tick++) {
            Step(Pulse(tick), Cross(tick));
            if (tick <= Delay) {
                continue;
            }

            // Advance the reference only when a new input pair should have been verified.
            int confirmed = tick - Delay;
            clean.Session.Submit(confirmed, 0, Pulse(confirmed));
            clean.Session.Submit(confirmed, 1, Cross(confirmed));
            clean.Session.Advance();
            var verified = _game.Frames(0).Verified;
            if (verified.Tick != confirmed || StateHash.Match(verified) != StateHash.Match(clean.Session.Verified)) {
                throw new InvalidOperationException($"Divergent swarm after tick {confirmed}.");
            }
            if (_rules.Maze is { } maze) {
                CheckRoutes(verified, maze);
            }
        }
        Present();
        if (_game.VerifiedTick != _rules.Ticks || _game.PredictedTick != _game.VerifiedTick || _game.Drain()) {
            throw new InvalidOperationException($"Round ended at {_game.VerifiedTick} verified, {_game.PredictedTick} predicted.");
        }
        int volleys = _rules.Ticks / Swarm.Interval;
        if (actual.Count != volleys || !actual.SequenceEqual(expected) || _last != expected[^1].Value || _game.ReplayedTicks == 0) {
            throw new InvalidOperationException("The view should receive every corrected volley once, including the final tick.");
        }
        int count = _game.Frames(0).Verified.Read(_game.Verified.Drones).Count;
        if (count != _rules.Count || count != _crowd.InstanceCount) {
            throw new InvalidOperationException("Crowd and simulation sizes differ.");
        }
        string mode = _rules.Maze == null ? "Swarm" : "Chase";
        GD.Print($"{mode} passed. {count} drones, {_game.Verified.Total} hits, {actual.Count} volleys, {_game.ReplayedTicks} replayed.");
    }

    private static void CheckPursuit(Maze maze) {
        var routes = new GridRoutes(maze.Grid);
        routes.SetGoal(Maze.Cell(maze.Cross));
        var drone = maze.Pulse;
        int budget = (routes.Distance(Maze.Cell(drone)) + 1) * Maze.Tile;
        while (budget-- > 0 && drone != maze.Cross) {
            drone = Maze.Pursue(routes, drone, maze.Cross, speed: 1);
            if (!maze.Grid.IsOpen(Maze.Cell(drone))) {
                throw new InvalidOperationException("The route crossed a wall.");
            }
        }
        if (drone != maze.Cross) {
            throw new InvalidOperationException("A drone could not reach a stationary target.");
        }
    }

    private static void CheckRoutes(ReadOnlyFrame verified, Maze maze) {
        ref readonly var state = ref verified.State<SwarmState>();
        if (!maze.Grid.IsOpen(Maze.Cell(state.Pulse)) || !maze.Grid.IsOpen(Maze.Cell(state.Cross))) {
            throw new InvalidOperationException($"A pilot entered a wall on tick {verified.Tick}.");
        }
        var drones = verified.Read(state.Drones);
        foreach (var id in drones) {
            if (!maze.Grid.IsOpen(Maze.Cell(drones.Read(id).Position))) {
                throw new InvalidOperationException($"Drone {id} entered a wall on tick {verified.Tick}.");
            }
        }
    }

    private void Measure(string stage) {
        for (int tick = 1; tick <= 180; tick++) {
            Step(Pulse(tick), Cross(tick));
        }
        var samples = new double[5];
        int before = _game.ReplayedTicks;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int batch = 0; batch < samples.Length; batch++) {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 60; i++) {
                int tick = _game.PredictedTick + 1;
                Step(Pulse(tick), Cross(tick));
            }
            samples[batch] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / 60;
        }
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Array.Sort(samples);
        GD.Print($"{stage}. Simulation only, 5 x 60 ticks plus {_game.ReplayedTicks - before} replays. " +
            $"Median {samples[2]:F1} us/tick, {allocated} managed bytes on the calling thread.");
    }
}
