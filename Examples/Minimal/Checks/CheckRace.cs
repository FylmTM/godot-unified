using Godot;

namespace Minimal;

public partial class Main {
    private const double TickSeconds = 1d / Game.TickRate;

    // Run the same host loop with scripted input using --headless -- --check.
    private void CheckRace() {
        CheckMotion();
        CheckPresentation();
        int revoked = 0;
        int awarded = 0;
        var first = _session.Verified.PlayerAt(0);
        var second = _session.Verified.PlayerAt(1);
        _session.Retracted += notice => revoked += notice.Value.Winner == second ? 1 : 0;
        _session.Confirmed += notice => awarded += notice.Value.Winner == first ? 1 : 0;

        // P2 stops just short of the shard. Prediction keeps moving and gives it to P2 on tick 42.
        for (int tick = 1; tick <= 50; tick++) {
            Step(tick >= 3 ? new Controls(1, 0) : default, tick <= 40 ? new Controls(-1, 0) : default);
            Present(TickSeconds);
            if (SecondPilot.Position.X < 0.7999f) {
                throw new InvalidOperationException("The verified pilot moved past the real stop at 80 cm.");
            }
            if (tick == 42 && (_crystal.Position.Z != 0 || _pulse.Visible)) {
                throw new InvalidOperationException("The view celebrated an unverified pickup.");
            }
        }

        if (revoked != 1 || awarded != 1 || _session.ReplayedTicks == 0 || _crystal.Position.Z != -3 || !_pulse.Visible) {
            throw new InvalidOperationException("The late stop should award P1 exactly one shard.");
        }
        StartRace();
        if (_session.Predicted.Tick != 0 || _crystal.Position.Z != 0 || _pulse.Visible) {
            throw new InvalidOperationException("The restart left stale state.");
        }
        CheckFinish(0);
        StartRace();
        CheckFinish(1);
        StartRace();
        if (!_crystal.Visible || _pulse.Visible || _remote.Count != 0 || _session.Verified.Tick != 0) {
            throw new InvalidOperationException("Restart after a win left the race in progress.");
        }
        GD.Print("Shard Race passed. Timelines, smoothing, corrected pickup, both winners, final score and restart agree.");
    }

    private void CheckFinish(int slot) {
        var owner = _session.Verified.PlayerAt(slot);
        int pickups = 0;
        _session.Confirmed += notice => {
            if (notice.Value.Winner != owner) {
                throw new InvalidOperationException("The stationary runner won a shard.");
            }
            pickups++;
        };

        // Follow the visible shard until the confirmed win. Bound the run in case the route breaks.
        for (int tick = 0; tick < 1000 && _crystal.Visible; tick++) {
            var delta = _crystal.Position - _pilots[slot].Position;
            var move = new Controls(Math.Sign(delta.X), Math.Sign(delta.Z));
            Step(slot == 0 ? move : default, slot == 1 ? move : default);
            Present(TickSeconds);
        }

        int end = _session.Verified.Tick;
        Step(new Controls(1, 0), new Controls(-1, 0));
        if (_crystal.Visible || pickups != Game.Target || _session.Verified.Tick != end || _remote.Count != 0) {
            throw new InvalidOperationException($"P{slot + 1} should finish the race once and stop taking inputs.");
        }
        var verified = _session.Verified;
        foreach (var entity in verified.Query().With<Player>()) {
            var player = verified.Read<Player>(entity);
            if (player.Score != (player.Owner == owner ? Game.Target : 0)) {
                throw new InvalidOperationException("The final scoreboard disagrees with confirmed pickups.");
            }
        }
    }
}
