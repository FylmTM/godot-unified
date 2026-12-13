using System.Diagnostics;
using Godot;
using Unified;

namespace Horde;

public partial class Main {
    private static Move Pulse(int tick) => new(tick / 55 % 2 == 0 ? 1 : -1, 0);
    private static Move Cross(int tick) => new(0, tick / 29 % 2 == 0 ? -1 : 1);

    private void Check(bool benchmark) {
        try {
            CheckReplay();
            Restart();
            if (_session.Predicted.Tick != 0 || _remote.Count != 0 || _last != default || _session.Verified.Singleton<Team>().Total != 0) {
                throw new InvalidOperationException("Restart did not clear the round.");
            }
            if (benchmark) {
                Measure("Early");
                // Give tiered compilation time to optimize the hot path, then repeat the same round.
                long start = Stopwatch.GetTimestamp();
                do {
                    if (_session.Predicted.Tick >= _rules.Ticks) {
                        Restart();
                    }
                    int tick = _session.Predicted.Tick + 1;
                    Step(Pulse(tick), Cross(tick));
                } while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 400);
                Restart();
                Measure("After 400 ms");
            }
            GetTree().Quit();
        } catch (Exception error) {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void CheckReplay() {
        if (Engine.PhysicsTicksPerSecond != Swarm.TicksPerSecond) {
            throw new InvalidOperationException("The host clock and swarm tick rate must agree.");
        }
        using var clean = Swarm.Start(_rules);
        var expected = new List<TickEvent<Volley>>();
        var actual = new List<TickEvent<Volley>>();
        clean.Confirmed += expected.Add;
        _session.Confirmed += actual.Add;
        for (int tick = 1; tick <= _rules.Ticks + Delay; tick++) {
            if (tick <= _rules.Ticks) {
                clean.Submit(tick, 0, Pulse(tick));
                clean.Submit(tick, 1, Cross(tick));
                clean.Advance();
            }
            Step(Pulse(tick), Cross(tick));
        }
        Present();
        var verified = _session.Verified;
        if (verified.Tick != _rules.Ticks || _session.Predicted.Tick != verified.Tick || _remote.Count != 0) {
            throw new InvalidOperationException(
                $"Round ended at {verified.Tick} verified, {_session.Predicted.Tick} predicted with {_remote.Count} pending inputs."
            );
        }
        var team = verified.Singleton<Team>();
        int volleys = _rules.Ticks / Swarm.Interval;
        if (actual.Count != volleys || !actual.SequenceEqual(expected) || _last != expected[^1].Value) {
            throw new InvalidOperationException("The view should receive every volley once, including the final tick.");
        }
        if (team != clean.Verified.Singleton<Team>() || _session.ReplayedTicks == 0) {
            throw new InvalidOperationException("The corrected run disagrees with uninterrupted play.");
        }
        int count = 0;
        foreach (var drone in verified.Query().With<Drift>()) {
            if (verified.Read<Point>(drone) != clean.Verified.Read<Point>(drone)) {
                throw new InvalidOperationException($"Divergent drone {drone}.");
            }
            count++;
        }
        if (count != _rules.Count || count != _crowd.InstanceCount) {
            throw new InvalidOperationException("Crowd and simulation sizes differ.");
        }
        GD.Print($"Swarm passed. {count} drones, {team.Total} hits, {actual.Count} volleys, {_session.ReplayedTicks} ticks replayed.");
    }

    private void Measure(string stage) {
        for (int tick = 1; tick <= 180; tick++) {
            Step(Pulse(tick), Cross(tick));
        }
        var samples = new double[5];
        int before = _session.ReplayedTicks;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int batch = 0; batch < samples.Length; batch++) {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 60; i++) {
                int tick = _session.Predicted.Tick + 1;
                Step(Pulse(tick), Cross(tick));
            }
            samples[batch] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / 60;
        }
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Array.Sort(samples);
        GD.Print($"{stage}. Simulation only, 5 x 60 ticks plus {_session.ReplayedTicks - before} replays. " +
            $"Median {samples[2]:F1} us/tick, {allocated} managed bytes on the calling thread.");
    }
}
