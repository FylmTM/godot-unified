using Godot;
using Unified;

namespace Playground;

public partial class Main {
    private void Check() {
        try {
            foreach (var scene in new[] { Scene.Stack, Scene.Gates }) {
                CheckReplay(scene);
            }
            CheckControls();
            GetTree().Quit();
        } catch (Exception error) {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void Press(Key key) {
        using var input = new InputEventKey { Keycode = key, Pressed = true };
        _UnhandledKeyInput(input);
    }

    private void CheckControls() {
        Press(Key.Key2);
        Press(Key.P);
        Press(Key.Space);
        _PhysicsProcess(0);
        if (_session.Predicted.Tick != 0) {
            throw new InvalidOperationException("The paused session advanced.");
        }

        Press(Key.Period);
        Press(Key.Space);
        Press(Key.Period);
        if (_session.Predicted.Tick != 2 || _session.Verified.Tick != 0 || _lateShots.Count != 2) {
            throw new InvalidOperationException("Single stepping should queue one shot per tick.");
        }
        Press(Key.L);
        Press(Key.Period);
        using var clean = Simulation.Create(Scene.Gates);
        for (int tick = 1; tick <= 3; tick++) {
            clean.Submit(tick, 0, new Shot(tick <= 2));
            clean.Advance();
        }
        if (_session.ReplayedTicks != 2 || _session.Verified.Tick != 3 || _lateShots.Count != 0) {
            throw new InvalidOperationException("Disabling delay should deliver both shots in one correction.");
        }
        CheckPoses(clean.Verified);

        Press(Key.L);
        Press(Key.Space);
        Press(Key.Period);
        Press(Key.R);
        _PhysicsProcess(0);
        if (_session.Verified.Tick != 1 || _hits != 0 || _lateShots.Count != 0 || !_delay) {
            throw new InvalidOperationException("Restart must clear pending shots and resume with the chosen delay.");
        }
        GD.Print("Playground controls passed. Pause, step, delay and restart agree.");
    }

    private void CheckPoses(ReadOnlyFrame expected) {
        var verified = _session.Verified;
        if (_views.Count != expected.Count || verified.Count != expected.Count) {
            throw new InvalidOperationException($"Missing pieces in {_scene}.");
        }
        foreach (var entity in _views.Keys) {
            if (verified.Read<BodyState>(entity) != expected.Read<BodyState>(entity) ||
                verified.Read<Piece>(entity) != expected.Read<Piece>(entity)) {
                throw new InvalidOperationException($"{_scene} diverged at tick {expected.Tick} on {entity}.");
            }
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
            CheckPoses(clean.Verified);
        }
        if (_session.ReplayedTicks != 2 * Delay || _hits == 0 || !confirmed.SequenceEqual(expected)) {
            throw new InvalidOperationException($"{scene} failed to reconcile hits.");
        }
        GD.Print($"{scene} passed. {_stats.Text}");
    }
}
