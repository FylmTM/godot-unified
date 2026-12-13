using System.Runtime.CompilerServices;
using Unified;

namespace Toy;

internal static class Program {
    private static void Main() {
        Correction();
        QueryChecks.Run();
        SessionChecks.Run();
        Console.WriteLine("Toy passed. Corrected pickups, ordered events, queries, storage and frame copies agree.");
    }

    internal static void Check(bool condition, [CallerArgumentExpression(nameof(condition))] string? expression = null) {
        if (!condition) {
            throw new InvalidOperationException($"Failed: {expression}");
        }
    }

    internal static void Throws<T>(Action action) where T : Exception {
        try {
            action();
        } catch (T) {
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Correction() {
        using var clean = ShardRace.Start();
        using var live = ShardRace.Start();
        var first = live.Verified.PlayerAt(0);
        var second = live.Verified.PlayerAt(1);
        var emitted = new List<TickEvent<Collected>>();
        var retracted = new List<TickEvent<Collected>>();
        var confirmed = new List<TickEvent<Collected>>();
        var expected = new List<TickEvent<Collected>>();
        live.Emitted += emitted.Add;
        live.Retracted += retracted.Add;
        live.Confirmed += confirmed.Add;
        clean.Confirmed += expected.Add;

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
        Check(live.Verified.Exists(contested) && !live.Predicted.Exists(contested));

        live.Submit(2, 0, moves[1]);
        live.Reconcile();

        Check(live.ReplayedTicks == 3 && live.Verified.Tick == 4);
        Check(retracted.Count == 1 && retracted[0] == emitted[0]);
        Check(confirmed.SequenceEqual(expected) && emitted.Skip(1).SequenceEqual(expected));
        Check(confirmed is [{ Tick: 2 }, { Tick: 4 }] && confirmed.All(e => e.Value.Winner == first));
        Check(live.Predicted.Count == 2 && live.Verified.Count == 2);
        foreach (var player in clean.Verified.Query().With<PlayerRef>()) {
            int points = clean.Verified.Read<PlayerRef>(player) == first ? 2 : 0;
            Check(live.Verified.Read<Score>(player).Points == points);
            Check(live.Verified.Read<Position>(player) == clean.Verified.Read<Position>(player));
            Check(live.Predicted.Read<Score>(player) == clean.Predicted.Read<Score>(player));
        }
    }
}
