using Godot;
using Unified;

namespace Playground;

public partial class Main {
    private void Check() {
        try {
            foreach (var scene in new[] { Scene.Stack, Scene.Gates }) {
                CheckReplay(scene);
            }
            GetTree().Quit();
        } catch (Exception error) {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void CheckReplay(Scene scene) {
        Start(scene);
        using var clean = Simulation.Create(scene);
        var expected = new List<TickEvent<Hit>>();
        var confirmed = new List<TickEvent<Hit>>();
        clean.Confirmed += expected.Add;
        _session.Confirmed += confirmed.Add;

        for (int tick = 1; tick <= 140; tick++) {
            _launch = tick is 15 or 80;
            clean.Submit(tick, 0, new Shot(_launch));
            clean.Advance();
            Step();
            Present();

            if (_session.Verified.Tick < tick) {
                int checkpoint = tick < 80 ? 14 : 79;
                if (_session.Verified.Tick != checkpoint || tick > checkpoint + Delay) {
                    throw new InvalidOperationException($"Unexpected checkpoint at tick {tick}.");
                }
                continue;
            }
            foreach (var entity in _views.Keys) {
                var pose = _session.Verified.Read<BodyState>(entity);
                if (pose != clean.Verified.Read<BodyState>(entity)) {
                    throw new InvalidOperationException($"{scene} diverged at tick {tick} on {entity}.");
                }
            }
        }
        if (_session.ReplayedTicks != 2 * Delay || _hits == 0 || !confirmed.SequenceEqual(expected)) {
            throw new InvalidOperationException($"{scene} failed to reconcile hits.");
        }
        GD.Print($"{scene} passed. {_stats.Text}");
    }
}
