using Godot;

namespace Minimal;

public partial class Main {
    // Run the same host loop with scripted input using --headless -- --check.
    private void CheckRace() {
        try {
            int revoked = 0;
            int awarded = 0;
            _session.Retracted += notice => revoked += notice.Value.Slot == 1 ? 1 : 0;
            _session.Confirmed += notice => awarded += notice.Value.Slot == 0 ? 1 : 0;

            // P2 stops just short of the shard. Prediction keeps moving and gives it to P2 on tick 42.
            for (int tick = 1; tick <= 50; tick++) {
                Step(tick >= 3 ? new Controls(1, 0) : default, tick <= 40 ? new Controls(-1, 0) : default);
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
            GD.Print("Shard Race passed: late input corrected the winner, verified pickup shown once, restart clean.");
            GetTree().Quit();
        } catch (Exception error) {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
