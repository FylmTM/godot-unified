using Unified;
using static Unified.Tests.Assertions;

namespace Toy;

internal static class Program {
    private static int Main(string[] args) => RunChecks(() => {
        Correction(args.Contains("--trace"));
        ComponentChecks.Run();
        QueryChecks.Run();
        OwnershipChecks.Run();
        PlayerChecks.Run();
        PresenceChecks.Run();
        ScenarioChecks.Run();
        SessionChecks.Run();
        NetworkChecks.Run();
        CarryChecks.Run();
        NetworkChecks.CommandTicks();
        ArithmeticChecks.Run();
        StateChecks.Run();
        RouteChecks.Run();
        MeshChecks.Run();
        Console.WriteLine("Toy passed. Corrected pickups, ordered events, queries, storage and frame copies agree.");
    });

    private static void Correction(bool trace) {
        using var reference = ShardRace.Start();
        using var match = ShardRace.Start();
        var clean = reference.Session;
        var live = match.Session;
        var first = live.Verified.PlayerAt(0);
        var second = live.Verified.PlayerAt(1);
        var emitted = new List<TickEvent<Collected>>();
        var retracted = new List<TickEvent<Collected>>();
        var confirmed = new List<TickEvent<Collected>>();
        var expected = new List<TickEvent<Collected>>();
        live.Events<Collected>().Emitted += emitted.Add;
        live.Events<Collected>().Retracted += retracted.Add;
        live.Events<Collected>().Confirmed += confirmed.Add;
        clean.Events<Collected>().Confirmed += expected.Add;
        if (trace) {
            live.Events<Collected>().Emitted += pickup => Print("Predicted", pickup);
            live.Events<Collected>().Retracted += pickup => Print("Retracted", pickup);
            live.Events<Collected>().Confirmed += pickup => Print("Confirmed", pickup);
        }

        void Print(string action, TickEvent<Collected> pickup) {
            int player = pickup.Value.Winner == first ? 1 : 2;
            Console.WriteLine($"{action} pickup at tick {pickup.Tick} for P{player}");
        }

        // A late dash changes a contested pickup. Movement is predicted, a dash is never repeated.
        Input[] moves = [new(0), new(1, Dash: true), new(1), new(1)];
        for (int tick = 1; tick <= moves.Length; tick++) {
            clean.Submit(tick, 0, moves[tick - 1]);
            clean.Submit(tick, 1, new Input(-1));
            Check(clean.Advance());
            if (tick != 2) {
                live.Submit(tick, 0, moves[tick - 1]);
            }
            live.Submit(tick, 1, new Input(-1));
            Check(live.Advance());
        }

        Check(live.Verified.Tick == 1 && live.Predicted.Tick == 4);
        Check(confirmed.Count == 0 && emitted is [{ Tick: 2 }] && emitted[0].Value.Winner == second);
        var contested = emitted[0].Value.Shard;
        Check(live.Verified.Read(match.Verified.Shards).Contains(contested));
        Check(!live.Predicted.Read(match.Predicted.Shards).Contains(contested));

        if (trace) {
            Console.WriteLine($"Verified through {live.Verified.Tick}, predicted through {live.Predicted.Tick}. P1's tick 2 dash arrives.");
        }
        live.Submit(2, 0, moves[1]);
        live.Reconcile();

        Check(live.ReplayedTicks == 3 && live.Verified.Tick == 4);
        Check(retracted.Count == 1 && retracted[0] == emitted[0]);
        Check(confirmed.SequenceEqual(expected) && emitted.Skip(1).SequenceEqual(expected));
        Check(confirmed is [{ Tick: 2 }, { Tick: 4 }] && confirmed.All(e => e.Value.Winner == first));
        Check(StateHash.Match(live.Verified) == StateHash.Match(clean.Verified));
        Check(StateHash.Match(live.Predicted) == StateHash.Match(clean.Verified));
        if (trace) {
            Console.WriteLine($"Replayed {live.ReplayedTicks} ticks. Both frames match the on-time game at tick {live.Verified.Tick}.");
        }
        Check(live.Verified.Read(match.Verified.Shards).Count == 0);
        var runners = live.Verified.Read(match.Verified.Runners);
        Check(runners.Count == 2);
        foreach (var id in runners) {
            ref readonly var runner = ref runners.Read(id);
            Check(runner.Points == (runner.Player == first ? 2 : 0));
        }
    }
}
