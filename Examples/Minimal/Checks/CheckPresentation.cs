using Godot;
using Unified;

namespace Minimal;

public partial class Main {
    private void CheckMotion() {
        var frames = new ViewFrames(_session.Predicted, _session.Verified, TickSeconds, Game.TickRate);
        var motion = new ViewTrack<Entity>();
        var a = new Entity(0, 1);
        var replacement = new Entity(0, 2);
        if (motion.BlendWeight(frames, a) != 1 || !Mathf.IsEqualApprox(motion.BlendWeight(frames, a, smoothTicks: 2), 0.39346934f)) {
            throw new InvalidOperationException("The first pose must snap and the second should use the configured decay time.");
        }
        if (motion.BlendWeight(frames, replacement) != 1 || motion.BlendWeight(frames, replacement, teleport: 2) != 1) {
            throw new InvalidOperationException("A recycled entity or skipped teleport must reset decay.");
        }
        if (motion.BlendWeight(frames, replacement, teleport: 2) >= 1 || motion.BlendWeight(frames, replacement) != 1) {
            throw new InvalidOperationException("Decay must resume after teleport and reset if rollback undoes it.");
        }
    }

    private void CheckPresentation() {
        if (FirstPilot.Timeline != ViewTimeline.Predicted || SecondPilot.Timeline != ViewTimeline.Verified) {
            throw new InvalidOperationException("The scene should predict Mint and wait for Coral's inputs.");
        }

        var left = new Controls(-1, 0);
        var right = new Controls(1, 0);
        var start = FirstPilot.Position;
        Step(right, left);
        Present(TickSeconds / 2);
        float halfway = FirstPilot.Position.X;
        Present(TickSeconds / 2);
        // Two renders of a fixed target must cover the same distance as one full render.
        const float oneTickTravel = 0.1f * 0.63212055f;
        float final = FirstPilot.Position.X;
        if (halfway <= start.X || halfway >= final || !Mathf.IsEqualApprox(final, start.X + oneTickTravel)) {
            throw new InvalidOperationException("The local pilot should approach its target between simulation steps.");
        }

        for (int i = 0; i < Delay; i++) {
            Step(right, left);
        }
        Present(TickSeconds);
        // Only one tick of the second player's movement has arrived. Prediction has advanced seven.
        if (SecondPilot.Position.X is <= 4.7f or >= 4.8f) {
            throw new InvalidOperationException("The delayed pilot should follow the first verified step.");
        }
        SecondPilot.Timeline = ViewTimeline.Predicted;
        Present(0);
        if (!Mathf.IsEqualApprox(SecondPilot.Position.X, 4.1f)) {
            throw new InvalidOperationException("Switching timeline retained the previous display position.");
        }
        SecondPilot.Timeline = ViewTimeline.Verified;
        SecondPilot.SmoothTicks = 2.75f;
        CheckInspectorOverrides();
        SecondPilot.SmoothTicks = 1;
        FirstPilot.SmoothTicks = 0;
        Present(0);
        if (!Mathf.IsEqualApprox(FirstPilot.Position.X, -4.1f) || _session.Predicted.Tick != Delay + 1) {
            throw new InvalidOperationException("Direct presentation must show the current pose without advancing the session.");
        }
        FirstPilot.SmoothTicks = 1;
        StartRace();
        if (FirstPilot.Position != start) {
            throw new InvalidOperationException("Restart blended across two sessions.");
        }
    }

    // A public property can compile and still be missing from Godot's scene serialization.
    private void CheckInspectorOverrides() {
        using var packed = new PackedScene();
        if (packed.Pack(this) != Error.Ok) {
            throw new InvalidOperationException("Godot could not pack the race scene.");
        }
        var copy = packed.Instantiate<Main>();
        try {
            if (copy.SecondPilot.Timeline != SecondPilot.Timeline || copy.SecondPilot.SmoothTicks != SecondPilot.SmoothTicks) {
                throw new InvalidOperationException("The saved scene lost the pilot's presentation settings.");
            }
        } finally {
            copy.Free();
        }
    }
}
