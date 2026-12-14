using Unified;
using static Unified.Tests.Assertions;

namespace PhysicsTests;

internal static class Program {
    private static int Main(string[] args) => args is ["--continue-snapshot", var file] ? SnapshotChecks.Continue(file) : RunChecks(() => {
        SessionCorrection();
        BodyChecks.Run();
        LevelChecks.Run();
        CharacterChecks.Run();
        SpatialChecks.Run();
        JointChecks.Run();
        ConstraintChecks.Run();
        MixedReplay.Run();
        NetworkReplay.Run();
        SnapshotChecks.Run();
        bool benchmark = args.Contains("--bench");
        StackReplay.Run(benchmark);
        StackReplay.Workers(benchmark);
        if (benchmark) {
            StackReplay.Workers(true, planar: true);
            StackReplay.Run(true, 64);
            StackReplay.Run(true, 128);
        }
        Console.WriteLine("Physics passed. Corrections, events, body reuse, queries and worker counts agree.");
    });

    private static Runner ReadRunner(ReadOnlyFrame frame) {
        foreach (var runner in frame.Query().With<Runner>()) {
            return frame.Read<Runner>(runner);
        }
        throw new InvalidOperationException("Missing runner.");
    }

    private static void SessionCorrection() {
        using var clean = Gates.Start();
        using var session = Gates.Start();
        var expected = new List<TickEvent<Crossed>>();
        var confirmed = new List<TickEvent<Crossed>>();
        var emitted = new List<TickEvent<Crossed>>();
        var retracted = new List<TickEvent<Crossed>>();
        clean.Events<Crossed>().Confirmed += expected.Add;
        session.Events<Crossed>().Confirmed += confirmed.Add;
        session.Events<Crossed>().Emitted += emitted.Add;
        session.Events<Crossed>().Retracted += retracted.Add;

        // Predict continued motion to the right while the player actually reverses on tick two.
        session.Submit(1, 0, new Move(1));
        for (int tick = 1; tick <= 9; tick++) {
            clean.Submit(tick, 0, new Move(tick == 1 ? 1 : -1));
            Check(clean.Advance() && session.Advance());
        }
        Check(session.Verified.Tick == 1 && session.Predicted.Tick == 9);
        Check(ReadRunner(session.Verified).Score == 0 && ReadRunner(session.Predicted).Score == 1);
        Check(emitted.Count == 1 && confirmed.Count == 0 && expected.Count == 1);
        var wrong = emitted[0];

        for (int tick = 9; tick >= 2; tick--) {
            session.Submit(tick, 0, new Move(-1));
        }
        session.Reconcile();
        Check(session.ReplayedTicks == 8 && session.Verified.Tick == 9);
        Check(retracted.SequenceEqual([wrong]) && emitted.Count == 2 && emitted[1] == expected[0]);
        Check(wrong.Value.Gate != expected[0].Value.Gate && expected.SequenceEqual(confirmed));
        Check(ReadRunner(session.Verified) == ReadRunner(clean.Verified));

        // Reuse every history slot with a second correction crossing both gates.
        for (int tick = 10; tick <= 21; tick++) {
            clean.Submit(tick, 0, new Move(1));
            Check(clean.Advance() && session.Advance());
            session.Submit(tick, 0, new Move(1));
        }
        session.Reconcile();
        Check(expected.Count == 3 && confirmed.SequenceEqual(expected));
        Check(ReadRunner(session.Verified) == ReadRunner(clean.Verified));
        session.Dispose();
        Throws<ObjectDisposedException>(() => session.Advance());
    }
}
